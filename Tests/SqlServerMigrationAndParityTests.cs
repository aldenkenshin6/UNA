using System.Diagnostics;
using ClosedXML.Excel;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UglyToad.PdfPig;
using UNAFinal.Core;
using UNAFinal.Core.Analytics;
using UNAFinal.Core.Common;
using UNAFinal.Core.Data;
using UNAFinal.Core.Domain;
using UNAFinal.Core.Services;

namespace UNAFinal.Tests;

public class SqlServerMigrationAndParityTests
{
    [Fact]
    public void ConnectionResolver_DefaultsToSqlServerUnaDb_AndSanitizesCredentials()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"una-cfg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            static string? NoEnv(string _) => null;

            var prod = UnaConnectionResolver.Resolve(tmpDir, tmpDir, "UnaDatabase", NoEnv);
            var demo = UnaConnectionResolver.Resolve(tmpDir, tmpDir, "UnaDemoDatabase", NoEnv);
            var test = UnaConnectionResolver.Resolve(tmpDir, tmpDir, "UnaTestDatabase", NoEnv);

            Assert.Equal(UnaDatabaseProvider.SqlServer, prod.Provider);
            Assert.Contains("Database=UNA_DB", prod.ConnectionString, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Database=UNA_Demo_DB", demo.ConnectionString, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Database=UNA_Test_DB", test.ConnectionString, StringComparison.OrdinalIgnoreCase);

            var secretConn = "Server=db.example.local;Database=UNA_DB;User Id=una_app;Password=SuperSecretPassword!;Encrypt=True;";
            var sanitized = UnaConnectionResolver.SanitizeConnectionString(secretConn);
            Assert.DoesNotContain("SuperSecretPassword!", sanitized);
            Assert.Contains("********", sanitized);

            var masked = UnaConnectionResolver.MaskSafeTarget(new UnaDatabaseSettings
            {
                Provider = UnaDatabaseProvider.SqlServer,
                ConnectionString = secretConn
            });
            Assert.DoesNotContain("SuperSecretPassword!", masked);
            Assert.Contains("DB=UNA_DB", masked);
        }
        finally
        {
            try { Directory.Delete(tmpDir, true); } catch { }
        }
    }

    [Fact]
    public void ConnectionResolver_SupportsSqliteRollbackOverride_ViaAppSettingsLocal()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"una-rb-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            File.WriteAllText(Path.Combine(tmpDir, "appsettings.Local.json"), """
                {
                  "Database": { "Provider": "Sqlite" },
                  "ConnectionStrings": {
                    "UnaDatabase": "Server=.\\SQLEXPRESS;Database=UNA_DB;Trusted_Connection=True;"
                  }
                }
                """);

            var resolved = UnaConnectionResolver.Resolve(tmpDir, tmpDir, "UnaDatabase", _ => null);
            Assert.Equal(UnaDatabaseProvider.Sqlite, resolved.Provider);
            Assert.Contains("una_cbss.db", resolved.ConnectionString, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { Directory.Delete(tmpDir, true); } catch { }
        }
    }

    [Fact]
    public void SqlServerModel_ConfiguresRestrictDeleteOnAllForeignKeys_AndExpectedColumnTypes()
    {
        var opts = new DbContextOptionsBuilder<UnaDbContext>()
            .UseSqlServer(UnaConnectionResolver.DefaultTestSqlServerTemplate)
            .Options;

        using var db = new UnaDbContext(opts);
        Assert.True(db.Database.IsSqlServer());

        var fks = db.Model.GetEntityTypes().SelectMany(e => e.GetForeignKeys()).ToList();
        Assert.NotEmpty(fks);
        Assert.All(fks, fk => Assert.Equal(DeleteBehavior.Restrict, fk.DeleteBehavior));

        var familyIncomeCol = db.Model.FindEntityType(typeof(FamilyMember))!.FindProperty(nameof(FamilyMember.Income))!;
        Assert.Equal(18, familyIncomeCol.GetPrecision());
        Assert.Equal(2, familyIncomeCol.GetScale());

        var dobCol = db.Model.FindEntityType(typeof(Client))!.FindProperty(nameof(Client.DateOfBirth))!;
        Assert.Equal("date", dobCol.GetColumnType());
    }

    [Fact]
    [Trait("Category", "SqlServer")]
    public async Task SqlServer_Initialize_MigrateAsync_And_Authentication_Work()
    {
        await using var host = await TestHost.CreateSqlServerAsync();

        await using var db = await host.DbFactory.CreateDbContextAsync();
        Assert.True(db.Database.IsSqlServer());
        var applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
        Assert.Contains(applied, m => m.Contains("InitialSqlServer", StringComparison.Ordinal));

        var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();
        Assert.Empty(pending);

        // Second initialization must remain idempotent with zero duplicate seeding
        var usersBefore = await db.Users.CountAsync();
        var clientsBefore = await db.Clients.CountAsync();
        await DatabaseSeeder.InitializeAsync(host.DbFactory);
        Assert.Equal(usersBefore, await db.Users.CountAsync());
        Assert.Equal(clientsBefore, await db.Clients.CountAsync());

        // Role authentication + invalid rejection without credential leaks
        var bad = await host.Auth.LoginAsync(DatabaseSeeder.AdminEmail, "WrongPassword!");
        Assert.False(bad.Success);

        await host.LoginAdminAsync();
        Assert.Equal(UserRole.Administrator, host.Session.CurrentUser?.Role);
        await host.Auth.LogoutAsync();
        Assert.False(host.Session.IsAuthenticated);

        await host.LoginRosaAsync();
        Assert.Equal(UserRole.FocalPerson, host.Session.CurrentUser?.Role);
        Assert.Equal(DatabaseSeeder.RosaEmail, host.Session.CurrentUser?.Email);

        // Audit trail must never store SQL passwords or raw connection strings
        var audits = await db.AuditEntries.AsNoTracking().Select(a => a.Description).ToListAsync();
        Assert.NotEmpty(audits);
        Assert.All(audits, d => Assert.DoesNotContain("Password=", d, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    [Trait("Category", "SqlServer")]
    public async Task SqlServer_UserManagement_UniqueConstraints_And_Audit_Work()
    {
        await using var host = await TestHost.CreateSqlServerAsync();
        await host.LoginAdminAsync();

        var created = await host.UserManagement.CreateAsync(new CreateFocalPersonRequest
        {
            FirstName = "Gabriel",
            MiddleName = "Santos",
            LastName = "Molina",
            Username = "g.molina",
            Email = "g.molina@una.dswd.gov.ph",
            ContactNumber = "09181234567",
            Position = "Social Welfare Officer I",
            Sector = "SC",
            IsActive = true
        });
        Assert.True(created.Success, created.Message);
        Assert.True(created.Value!.Account.RequiresPasswordChange);

        var dupUser = await host.UserManagement.CreateAsync(new CreateFocalPersonRequest
        {
            FirstName = "Duplicate",
            LastName = "Test",
            Username = "G.MOLINA",
            Email = "other.unique@una.dswd.gov.ph",
            ContactNumber = "09189998888",
            Sector = "PWD",
            IsActive = true
        });
        Assert.False(dupUser.Success);

        // Database-level SQL Server unique constraint verification (2601 / 2627 via IsUniqueViolation)
        await using var db = await host.DbFactory.CreateDbContextAsync();
        db.Users.Add(new User
        {
            StaffId = created.Value.Account.StaffId,
            Username = "unique.staff.dup",
            FirstName = "Raw",
            LastName = "Dup",
            Name = "Raw Dup",
            Email = "raw.dup@una.dswd.gov.ph",
            ContactNumber = "09170001111",
            PasswordHash = "hash",
            Role = UserRole.FocalPerson,
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        });
        var sqlEx = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.True(DatabaseExceptionHelper.IsUniqueViolation(sqlEx));
    }

    [Fact]
    [Trait("Category", "SqlServer")]
    public async Task SqlServer_FullLifecycle_Registration_Intake_Referrals_Closure_Reports_Exports_Analytics_Work()
    {
        await using var host = await TestHost.CreateSqlServerAsync();
        await host.LoginRosaAsync();

        var reg = await host.Clients.RegisterAsync(new RegisterClientRequest
        {
            FirstName = "Lourdes",
            MiddleName = "Castro",
            LastName = "Villanueva",
            DateOfBirth = new DateTime(1982, 8, 12),
            Sex = "Female",
            CivilStatus = "Married",
            Address = "45 Bonifacio St, Poblacion, Davao City, Davao del Sur, Region XI",
            HouseNumberStreet = "45 Bonifacio St",
            Barangay = "Poblacion",
            CityMunicipality = "Davao City",
            ProvinceDistrict = "Davao del Sur",
            Region = "Region XI",
            ContactNumber = "09175551234",
            Sector = Lists.Sectors[0],
            Concern = "Medical assistance",
            RegisteredDate = new DateTime(2025, 10, 5)
        });
        Assert.True(reg.Success, reg.Message);
        var clientId = reg.Value!;

        var loaded = (await host.Clients.GetAsync(clientId)).Value!;
        Assert.False(string.IsNullOrWhiteSpace(loaded.Pcn));
        foreach (var doc in loaded.Documents)
        {
            var docRes = await host.Documents.SetCompleteAsync(clientId, doc.Id, true);
            Assert.True(docRes.Success, docRes.Message);
        }

        var draft = (await host.Intakes.GetAsync(clientId)).Value!;
        draft.Visit.Office = "Field Office XI";
        draft.Visit.Program = "AICS";
        draft.Visit.ServiceLocation = "Onsite";
        draft.Visit.ModeOfVisit = "Walk-in";
        draft.Information.HasPreviousDswdAssistance = false;
        draft.Beneficiary.SameAsClient = true;
        draft.Purpose.PurposeOfAssistance = "Prescription medication and labs";
        draft.Purpose.AmountNeeded = 6500m;
        draft.Purpose.IsMedicalCase = true;
        draft.Purpose.Diagnosis = "Acute bronchitis";
        draft.Purpose.OutrightCash = true;
        draft.SectorClass.TargetSectors = ["FHONA"];
        draft.SixMonthIncomes[0].IsSelected = true;
        draft.SixMonthIncomes[0].Amount = 18000m;
        draft.FamilyMembers =
        [
            new FamilyMember { Name = "Mario Villanueva", Relationship = "Spouse", Age = 44, Occupation = "Driver", Income = 9500.50m }
        ];
        draft.Assessment.ProblemPresented = "Client unable to fund prescription medication.";
        draft.Assessment.SocialWorkerAssessment = "Qualified for CBSS assessment.";
        draft.Plan.OnwardReferral = true;
        draft.Plan.ReferredToOffice = "Southern Philippines Medical Center";
        draft.Plan.ReferralNotes = "Coordinate outpatient pharmacy voucher.";
        draft.AssistanceEntries =
        [
            new AssistanceEntry { SortOrder = 0, Purpose = "Medicine assistance", Amount = 5000m, FundSource = "CBSS GRANTS" }
        ];
        draft.Consent.ConsentAcknowledged = true;
        draft.Consent.VerificationMethod = "Signature";
        draft.Consent.InterviewerName = "Rosa Mae Santos";
        draft.Consent.InterviewerSignatureConfirmed = true;

        var saveDraft = await host.Intakes.SaveVisitAsync(draft, submitForReview: false);
        Assert.True(saveDraft.Success, saveDraft.Message);

        var submitRes = await host.Intakes.SaveVisitAsync(saveDraft.Value!, submitForReview: true);
        Assert.True(submitRes.Success, submitRes.Message);
        Assert.Equal(IntakeWorkflowStatus.SubmittedForReview, submitRes.Value!.Status);

        // Create referral linked cleanly to IntakeFormId (transitions ReadyForIntake -> Referred)
        var refRes = await host.Referrals.CreateAsync(
            clientId,
            "Southern Philippines Medical Center",
            new DateTime(2025, 10, 5),
            "Outpatient voucher coordination",
            submitRes.Value.Id);
        Assert.True(refRes.Success, refRes.Message);

        // Switch to Admin and confirm privacy masking holds under SQL Server
        await host.LoginAdminAsync();
        var maskedClient = (await host.Clients.GetAsync(clientId)).Value!;
        Assert.DoesNotContain("Lourdes", maskedClient.DisplayName, StringComparison.OrdinalIgnoreCase);
        Assert.Contains('•', maskedClient.DisplayName);
        var adminDashboard = await host.Dashboards.GetAdminAsync();
        Assert.True(adminDashboard.Success, adminDashboard.Message);
        Assert.True(adminDashboard.Value!.TotalClients >= 1);

        var reviewRes = await host.Intakes.SignOffReviewAsync(submitRes.Value.Id, "FOXI-REV-2025-001");
        Assert.True(reviewRes.Success, reviewRes.Message);

        // Switch back to Focal for progress, service hours, confirmation, closure, report & export
        await host.LoginRosaAsync();
        Assert.True((await host.Cases.AdvanceAsync(clientId, CaseStatus.InProgress)).Success);
        Assert.True((await host.Clients.AddCommunicationAsync(clientId, new DateTime(2025, 10, 5), CommunicationType.Call, "Follow-up call")).Success);
        Assert.True((await host.Clients.UpdateServiceHoursAsync(clientId, 4.5)).Success);
        Assert.True((await host.Cases.AdvanceAsync(clientId, CaseStatus.Confirmed)).Success);
        Assert.True((await host.Cases.CloseAsync(clientId)).Success);

        var remarksRes = await host.Reports.SaveClientRemarksAsync("October 2025", clientId, "Completed medical assistance and referral.");
        Assert.True(remarksRes.Success, remarksRes.Message);
        var reportSave = await host.Reports.SaveDraftAsync("October 2025", "Completed October CBSS services.");
        Assert.True(reportSave.Success, reportSave.Message);
        var reportSubmit = await host.Reports.SubmitAsync("October 2025", "Completed October CBSS services.");
        Assert.True(reportSubmit.Success, reportSubmit.Message);

        var xlsx = await host.Exports.ExportFocalReportExcelAsync("October 2025");
        var pdf = await host.Exports.ExportFocalReportPdfAsync("October 2025");
        Assert.True(xlsx.Success && xlsx.Value!.Content.Length > 0);
        Assert.True(pdf.Success && pdf.Value!.Content.Length > 0);

        using (var ms = new MemoryStream(xlsx.Value.Content))
        using (var wb = new XLWorkbook(ms))
        {
            Assert.Equal("UNA Accomplishment Report", wb.Worksheet("Report Summary").Cell("A1").GetString());
        }
        using (var doc = PdfDocument.Open(pdf.Value.Content))
        {
            Assert.Contains("UNA Accomplishment Report", string.Join("\n", doc.GetPages().Select(p => p.Text)));
        }

        await host.LoginAdminAsync();
        var analytics = host.Get<PredictiveAnalyticsService>();
        var bundleRes = await analytics.LoadDashboardBundleAsync(MonthlyDemandMetric.UniqueClientsServed, 3);
        Assert.True(bundleRes.Success, bundleRes.Message);
        Assert.True(bundleRes.Value!.Readiness.TotalClients > 0);
        Assert.True(bundleRes.Value.Readiness.TotalIntakeVisits > 0);
    }

    [Fact]
    [Trait("Category", "SqlServer")]
    public async Task SqlServer_ConcurrentClientRegistrations_DoNotCollide()
    {
        await using var host = await TestHost.CreateSqlServerAsync();

        var tasks = Enumerable.Range(1, 5).Select(async idx =>
        {
            using var scope = host.Services.CreateScope();
            var auth = scope.ServiceProvider.GetRequiredService<AuthService>();
            var clients = scope.ServiceProvider.GetRequiredService<ClientService>();
            var login = await auth.LoginAsync(DatabaseSeeder.RosaEmail, DatabaseSeeder.FocalPassword);
            Assert.True(login.Success, login.Message);

            return await clients.RegisterAsync(new RegisterClientRequest
            {
                FirstName = $"Concurrent{idx}",
                LastName = $"Tester{idx}",
                DateOfBirth = new DateTime(1990, idx, 10),
                Sex = "Male",
                CivilStatus = "Single",
                Address = $"{idx} Mabini St, Davao City",
                ContactNumber = $"0917000000{idx}",
                Sector = Lists.Sectors[0],
                Concern = "Medical assistance",
                RegisteredDate = new DateTime(2025, 10, 5)
            });
        });

        var results = await Task.WhenAll(tasks);
        Assert.All(results, r => Assert.True(r.Success, r.Message));
        Assert.Equal(5, results.Select(r => r.Value).Distinct().Count());
    }

    [Fact]
    [Trait("Category", "SqlServer")]
    public async Task SqlServer_MigrateFromSqliteDatabase_PreservesIdsTotalsAndBlocksDuplicateImport()
    {
        await using var sqliteHost = await TestHost.CreateAsync();
        await sqliteHost.LoginRosaAsync();

        var reg = await sqliteHost.Clients.RegisterAsync(new RegisterClientRequest
        {
            FirstName = "Parity",
            LastName = "Check",
            DateOfBirth = new DateTime(1988, 3, 15),
            Sex = "Female",
            CivilStatus = "Single",
            Address = "10 J.P. Laurel Ave, Davao City",
            ContactNumber = "09178887777",
            Sector = Lists.Sectors[0],
            Concern = "Educational assistance",
            RegisteredDate = new DateTime(2025, 10, 5)
        });
        Assert.True(reg.Success, reg.Message);

        var draft = (await sqliteHost.Intakes.GetAsync(reg.Value!)).Value!;
        draft.FamilyMembers.Add(new FamilyMember
        {
            Name = "Elena Check",
            Relationship = "Sister",
            Age = 24,
            Occupation = "Clerk",
            Income = 12345.67m
        });
        draft.IncomeSources.Add(new IncomeSource
        {
            Source = "Remittance",
            Amount = 6789.10m
        });
        Assert.True((await sqliteHost.Intakes.SaveVisitAsync(draft, submitForReview: false)).Success);

        var sqlitePath = sqliteHost.DbPath!;
        using (var c = new SqliteConnection($"Data Source={sqlitePath}"))
            SqliteConnection.ClearPool(c);

        // Provision empty SQL Server database (initialize: false so schema only)
        await using var sqlHost = await TestHost.CreateSqlServerAsync(initialize: false);
        var migratorDll = FindMigratorDllPath();

        var firstRun = await RunMigratorAsync(migratorDll, $"--source \"{sqlitePath}\" --target \"{sqlHost.SqlServerConnectionString}\"");
        Assert.True(firstRun.ExitCode == 0, $"Migrator failed ({firstRun.ExitCode}): {firstRun.Output}");
        Assert.Contains("ALL CHECKS PASSED", firstRun.Output);

        // Second run must abort with exit code 2 (idempotent duplicate protection)
        var secondRun = await RunMigratorAsync(migratorDll, $"--source \"{sqlitePath}\" --target \"{sqlHost.SqlServerConnectionString}\"");
        Assert.Equal(2, secondRun.ExitCode);
        Assert.Contains("ABORTED (Idempotent Guard)", secondRun.Output);

        // Verify parity against SQLite row counts and that IDENTITY_INSERT seeded IDENT_CURRENT cleanly
        await using var sqlDb = await sqlHost.DbFactory.CreateDbContextAsync();
        await using var sqliteOpts = new UnaDbContext(new DbContextOptionsBuilder<UnaDbContext>().UseSqlite($"Data Source={sqlitePath}").Options);

        Assert.Equal(await sqliteOpts.Clients.CountAsync(), await sqlDb.Clients.CountAsync());
        Assert.Equal(await sqliteOpts.IntakeForms.CountAsync(), await sqlDb.IntakeForms.CountAsync());
        Assert.Equal(await sqliteOpts.FamilyMembers.SumAsync(f => f.Income ?? 0m), await sqlDb.FamilyMembers.SumAsync(f => f.Income ?? 0m));
        Assert.Equal(await sqliteOpts.IncomeSources.SumAsync(i => i.Amount ?? 0m), await sqlDb.IncomeSources.SumAsync(i => i.Amount ?? 0m));

        var maxClientNumBefore = (await sqlDb.Clients.Select(c => c.Id).ToListAsync())
            .Select(id => PrefixedIdRules.ExtractTrailingDigitsOrDefault(id))
            .DefaultIfEmpty(0)
            .Max();
        await sqlHost.LoginRosaAsync();
        var postMigClient = await sqlHost.Clients.RegisterAsync(new RegisterClientRequest
        {
            FirstName = "PostMigration",
            LastName = "IdentityTest",
            DateOfBirth = new DateTime(1992, 6, 20),
            Sex = "Male",
            CivilStatus = "Single",
            Address = "99 Quirino Ave, Davao City",
            ContactNumber = "09176665544",
            Sector = Lists.Sectors[0],
            Concern = "Medical assistance",
            RegisteredDate = new DateTime(2025, 10, 5)
        });
        Assert.True(postMigClient.Success, postMigClient.Message);
        Assert.Equal(PrefixedIdRules.Format("C", maxClientNumBefore + 1), postMigClient.Value!);
    }

    private static string FindMigratorDllPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "Tools", "UnaDbMigrator", "bin", "Debug", "net10.0", "UnaDbMigrator.dll");
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new FileNotFoundException("UnaDbMigrator.dll not found. Ensure Tools\\UnaDbMigrator is built.");
    }

    private static async Task<(int ExitCode, string Output)> RunMigratorAsync(string dllPath, string arguments)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments = $"exec \"{dllPath}\" {arguments}",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start dotnet exec.");
        var stdout = await proc.StandardOutput.ReadToEndAsync();
        var stderr = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        return (proc.ExitCode, stdout + Environment.NewLine + stderr);
    }
}
