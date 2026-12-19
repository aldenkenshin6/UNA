using ClosedXML.Excel;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UglyToad.PdfPig;
using UNAFinal.Core;
using UNAFinal.Core.Common;
using UNAFinal.Core.Data;
using UNAFinal.Core.Domain;
using UNAFinal.Core.Services;

namespace UNAFinal.Tests;

/// <summary>
/// Regression tests verifying standardized client identification (PCN), visit numbering (IntakeCode),
/// database-level uniqueness &amp; legacy anomaly detection, Queue Number removal with historical preservation,
/// normalized PCN search, privacy boundaries, and report/export consistency.
/// </summary>
public class ClientAndVisitIdentificationTests
{
    private static async Task CompleteDocsAsync(TestHost host, string clientId)
    {
        var docs = (await host.Documents.GetChecklistAsync(clientId)).Value!;
        foreach (var d in docs)
            Assert.True((await host.Documents.SetCompleteAsync(clientId, d.Id, true)).Success);
    }

    [Fact]
    public async Task Pcn_AutoGeneratesUniqueLeadingZeroes_EnforcesDatabaseUniqueConstraint_AndReportsLegacyAnomalies()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        var reg1 = await host.Clients.RegisterAsync(new RegisterClientRequest
        {
            FirstName = "Beatriz",
            LastName = "PcnFirst",
            DateOfBirth = new DateTime(1988, 3, 12),
            Sex = "Female",
            CivilStatus = "Single",
            Address = "Matina, Davao City, Davao del Sur, Region XI",
            ContactNumber = "09171110001",
            Sector = Lists.Sectors[0],
            Concern = "Medical assistance",
            RegisteredDate = host.Clock.Today
        });
        Assert.True(reg1.Success, reg1.Message);

        var reg2 = await host.Clients.RegisterAsync(new RegisterClientRequest
        {
            FirstName = "Carlo",
            LastName = "PcnSecond",
            DateOfBirth = new DateTime(1987, 4, 15),
            Sex = "Male",
            CivilStatus = "Married",
            Address = "Toril, Davao City, Davao del Sur, Region XI",
            ContactNumber = "09171110002",
            Sector = Lists.Sectors[0],
            Concern = "Food assistance",
            RegisteredDate = host.Clock.Today
        });
        Assert.True(reg2.Success, reg2.Message);

        var c1 = (await host.Clients.GetAsync(reg1.Value!)).Value!;
        var c2 = (await host.Clients.GetAsync(reg2.Value!)).Value!;
        Assert.StartsWith("0011-", c1.Pcn);
        Assert.StartsWith("0011-", c2.Pcn);
        Assert.NotEqual(c1.Pcn, c2.Pcn);
        Assert.StartsWith("INT-", c1.Visits[0].IntakeCode);

        // Database-level unique partial index rejects raw SQL / EF duplicate non-empty PCNs
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            db.Clients.Add(new Client
            {
                Pcn = c1.Pcn,
                FirstName = "Other",
                LastName = "Person",
                FullName = "Other Person",
                Age = 40,
                Sex = "Male",
                CivilStatus = "Single",
                Address = "Davao City",
                ContactNumber = "09170000009",
                Sector = Lists.Sectors[0],
                Concern = "Food assistance",
                RegisteredDate = host.Clock.Today,
                AssignedFocalPersonId = host.Session.CurrentUser!.Id,
                Status = CaseStatus.PendingDocuments,
                CreatedAt = host.Clock.UtcNow
            });
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            db.ChangeTracker.Clear();
        }

        // Legacy DB upgrade detects & reports missing AND duplicate PCNs cleanly without deleting records or auto-regenerating PCNs
        var legacyDbPath = Path.Combine(Path.GetTempPath(), $"una-pcn-legacy-{Guid.NewGuid():N}.db");
        try
        {
            var services = new ServiceCollection();
            services.AddUnaCore(legacyDbPath);
            await using var provider = services.BuildServiceProvider();
            var factory = provider.GetRequiredService<IDbContextFactory<UnaDbContext>>();
            await using var legacyDb = await factory.CreateDbContextAsync();
            await legacyDb.Database.EnsureCreatedAsync();

            // Simulate pre-migration legacy database without unique PCN index containing 1 missing PCN and 2 duplicate PCNs
            await legacyDb.Database.ExecuteSqlRawAsync("DROP INDEX IF EXISTS \"IX_Clients_Pcn\";");
            var u1 = new User
            {
                Name = "Rosa Mae Santos",
                Email = DatabaseSeeder.RosaEmail,
                PasswordHash = "h",
                Role = UserRole.FocalPerson,
                Position = "SWO II",
                Sector = Lists.Sectors[0],
                IsActive = true,
                CreatedAt = new DateTime(2025, 1, 1)
            };
            legacyDb.Users.Add(u1);
            await legacyDb.SaveChangesAsync();
            legacyDb.Clients.AddRange(
                new Client { Pcn = "", FirstName = "NoPcn", LastName = "One", FullName = "NoPcn One", Age = 41, Sex = "Female", CivilStatus = "Single", Address = "Davao City", ContactNumber = "09170000011", Sector = Lists.Sectors[0], Concern = "Food assistance", RegisteredDate = new DateTime(2025, 8, 1), AssignedFocalPersonId = u1.Id, Status = CaseStatus.PendingDocuments, CreatedAt = new DateTime(2025, 8, 1) },
                new Client { Pcn = "0011-20250801-0002", FirstName = "DupPcn", LastName = "Two", FullName = "DupPcn Two", Age = 42, Sex = "Male", CivilStatus = "Single", Address = "Davao City", ContactNumber = "09170000012", Sector = Lists.Sectors[0], Concern = "Food assistance", RegisteredDate = new DateTime(2025, 8, 1), AssignedFocalPersonId = u1.Id, Status = CaseStatus.PendingDocuments, CreatedAt = new DateTime(2025, 8, 1) },
                new Client { Pcn = "0011-20250801-0002", FirstName = "DupPcn", LastName = "Three", FullName = "DupPcn Three", Age = 43, Sex = "Female", CivilStatus = "Single", Address = "Davao City", ContactNumber = "09170000013", Sector = Lists.Sectors[0], Concern = "Food assistance", RegisteredDate = new DateTime(2025, 8, 1), AssignedFocalPersonId = u1.Id, Status = CaseStatus.PendingDocuments, CreatedAt = new DateTime(2025, 8, 1) });
            await legacyDb.SaveChangesAsync();
            legacyDb.ChangeTracker.Clear();

            var report = await DatabaseIntegrityMigrator.EnsureSchemaAndIntegrityAsync(legacyDb);
            Assert.Equal(1, report.MissingPcnCount);
            Assert.False(report.UniquePcnConstraintApplied);
            Assert.Contains(report.PcnWarnings, w => w.Contains("missing Program Client Number", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(report.PcnWarnings, w => w.Contains("duplicate PCN '0011-20250801-0002'", StringComparison.OrdinalIgnoreCase));

            // Critically: all 3 legacy client records preserved and missing PCN NOT auto-regenerated
            Assert.Equal(3, await legacyDb.Clients.CountAsync());
            Assert.Equal("", await legacyDb.Clients.Where(c => c.Id == "C00001").Select(c => c.Pcn).SingleAsync());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (File.Exists(legacyDbPath)) File.Delete(legacyDbPath); } catch { }
        }
    }

    [Fact]
    public async Task ReturningClient_RetainsOnePcnAcrossMultipleIntakesAndDraftResume_PreservesHistoricalQueue_AndOmitsNewQueue()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        var cid = (await host.Clients.RegisterAsync(new RegisterClientRequest
        {
            FirstName = "Esperanza",
            LastName = "MultiVisit",
            DateOfBirth = new DateTime(1984, 6, 20),
            Sex = "Female",
            CivilStatus = "Married",
            Address = "Buhangin, Davao City, Davao del Sur, Region XI",
            ContactNumber = "09175559090",
            Sector = Lists.Sectors[0],
            Concern = "Medical assistance",
            RegisteredDate = host.Clock.Today
        })).Value!;
        await CompleteDocsAsync(host, cid);

        var initialDetail = (await host.Clients.GetAsync(cid)).Value!;
        var permanentPcn = initialDetail.Pcn;
        Assert.StartsWith("0011-", permanentPcn);
        var v1 = (await host.Intakes.GetAsync(cid)).Value!;
        var v1Code = v1.IntakeCode;
        Assert.StartsWith("INT-", v1Code);
        Assert.Equal("", v1.Visit.QueueNumber);

        // Save Draft then resume same draft -> keeps identical PCN and IntakeCode (no duplicate IDs created)
        v1.Information.Occupation = "Laundry worker";
        var draftSave = await host.Intakes.SaveVisitAsync(v1, submitForReview: false);
        Assert.True(draftSave.Success, draftSave.Message);
        Assert.Equal(permanentPcn, draftSave.Value!.Visit.Pcn);
        Assert.Equal(v1Code, draftSave.Value.IntakeCode);

        var draftResumed = (await host.Intakes.GetVisitAsync(v1.Id)).Value!;
        Assert.Equal(permanentPcn, draftResumed.Visit.Pcn);
        Assert.Equal(v1Code, draftResumed.IntakeCode);
        Assert.Equal("Laundry worker", draftResumed.Information.Occupation);

        // Submit Visit 1
        draftResumed.Information.HasPreviousDswdAssistance = false;
        draftResumed.Purpose.Diagnosis = "Hypertension management";
        draftResumed.SectorClass.TargetSectors = new List<string> { "FHONA" };
        draftResumed.Assessment.ProblemPresented = "Visit 1 maintenance medicine need.";
        draftResumed.Assessment.SocialWorkerAssessment = "Assessed eligible.";
        draftResumed.AssistanceEntries.Add(new AssistanceEntry { SortOrder = 0, Purpose = "Medicine", Amount = 3000m, FundSource = "CBSS GRANTS" });
        draftResumed.Consent.PrintedName = "Esperanza MultiVisit";
        draftResumed.Consent.ConsentAcknowledged = true;
        draftResumed.Consent.VerificationMethod = "Signature";
        draftResumed.Consent.InterviewerName = "Rosa Mae Santos";
        Assert.True((await host.Intakes.SaveVisitAsync(draftResumed, submitForReview: true)).Success);
        Assert.Single((await host.Clients.GetAsync(cid)).Value!.Visits);

        // Start Visit 2 & Visit 3 -> each gets new INT- code, zero new PCN, zero new QueueNumber
        var v2 = (await host.Intakes.StartNewVisitForReturningClientAsync(cid)).Value!;
        Assert.NotEqual(v1.Id, v2.Id);
        Assert.NotEqual(v1Code, v2.IntakeCode);
        Assert.StartsWith("INT-", v2.IntakeCode);
        Assert.Equal(permanentPcn, v2.Visit.Pcn);
        Assert.Equal("", v2.Visit.QueueNumber);

        v2.Purpose.Diagnosis = "Follow-up labs";
        v2.Assessment.ProblemPresented = "Visit 2 laboratory need.";
        v2.Assessment.SocialWorkerAssessment = "Follow-up verified.";
        v2.Consent.PrintedName = "Esperanza MultiVisit";
        v2.Consent.ConsentAcknowledged = true;
        v2.Consent.VerificationMethod = "Signature";
        v2.Consent.InterviewerName = "Rosa Mae Santos";
        Assert.True((await host.Intakes.SaveVisitAsync(v2, submitForReview: true)).Success);

        var v3 = (await host.Intakes.StartNewVisitForReturningClientAsync(cid)).Value!;
        Assert.NotEqual(v1Code, v3.IntakeCode);
        Assert.NotEqual(v2.IntakeCode, v3.IntakeCode);
        Assert.Equal(permanentPcn, v3.Visit.Pcn);
        Assert.Equal("", v3.Visit.QueueNumber);

        // Verify legacy historical QueueNumber in existing JSON row stays intact & readable without generation or validation errors
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            var legacyIntake = await db.IntakeForms.FirstAsync(i => i.Id == v1.Id);
            legacyIntake.Visit.QueueNumber = "Q-042";
            await db.SaveChangesAsync();
        }
        var reloadedLegacy = (await host.Intakes.GetVisitAsync(v1.Id)).Value!;
        Assert.Equal("Q-042", reloadedLegacy.Visit.QueueNumber);
    }

    [Fact]
    public async Task SearchReportsAndExports_UsePcnConsistentlyWhereAuthorized_WhileRespectingAdminPrivacy()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        var cid = (await host.Clients.RegisterAsync(new RegisterClientRequest
        {
            FirstName = "Felipa",
            LastName = "ReportSearchPcn",
            DateOfBirth = new DateTime(1979, 8, 22),
            Sex = "Female",
            CivilStatus = "Widowed",
            Address = "Agdao, Davao City, Davao del Sur, Region XI",
            ContactNumber = "09178881234",
            Sector = Lists.Sectors[0],
            Concern = "Medical assistance",
            RegisteredDate = host.Clock.Today
        })).Value!;
        await CompleteDocsAsync(host, cid);

        var intake = (await host.Intakes.GetAsync(cid)).Value!;
        var pcn = intake.Visit.Pcn;
        var hyphenlessPcn = pcn.Replace("-", "", StringComparison.Ordinal);

        // Focal search matches leading-zero PCN across CaseMonitoring, Returning Search, and Focal Dashboard
        var cmByPcn = (await host.Clients.ListAsync(new ClientQuery { Search = hyphenlessPcn })).Value!;
        var cmItem = Assert.Single(cmByPcn.Items);
        Assert.Equal(pcn, cmItem.Pcn);

        var statsByPcn = (await host.Clients.GetSummaryStatsAsync(new ClientQuery { Search = hyphenlessPcn })).Value!;
        Assert.Equal(1, statsByPcn.TotalClients);

        var retByPcn = (await host.Intakes.SearchReturningClientsAsync(hyphenlessPcn)).Value!;
        Assert.Single(retByPcn, m => m.ClientId == cid && m.Pcn == pcn);

        var focalDash = (await host.Dashboards.GetFocalAsync()).Value!;
        Assert.Contains(focalDash.UpcomingFollowUps, f => f.ClientId == cid && f.Pcn == pcn);

        // Complete case so it enters Focal Accomplishment Report + Exports
        intake.Information.HasPreviousDswdAssistance = false;
        intake.Purpose.Diagnosis = "Post-op care";
        intake.SectorClass.TargetSectors = new List<string> { "FHONA" };
        intake.Assessment.ProblemPresented = "Post-op needs.";
        intake.Assessment.SocialWorkerAssessment = "Approved for support.";
        intake.AssistanceEntries.Add(new AssistanceEntry { SortOrder = 0, Purpose = "Medication", Amount = 4000m, FundSource = "CBSS GRANTS" });
        intake.Consent.PrintedName = "Felipa ReportSearchPcn";
        intake.Consent.ConsentAcknowledged = true;
        intake.Consent.VerificationMethod = "Signature";
        intake.Consent.InterviewerName = "Rosa Mae Santos";
        Assert.True((await host.Intakes.SaveVisitAsync(intake, submitForReview: true)).Success);
        Assert.True((await host.Referrals.CreateForVisitAsync(cid, "SPMC Malasakit Center", host.Clock.Today, "Endorsed", intake.Id)).Success);
        Assert.True((await host.Cases.AdvanceAsync(cid, CaseStatus.InProgress)).Success);
        Assert.True((await host.Clients.UpdateServiceHoursAsync(cid, 2.5)).Success);
        Assert.True((await host.Cases.AdvanceAsync(cid, CaseStatus.Confirmed)).Success);
        Assert.True((await host.Cases.CloseAsync(cid)).Success);

        var period = host.Clock.Today.ToString("MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture);
        var focalView = (await host.Reports.GetReportAsync(period)).Value!;
        var repEntry = Assert.Single(focalView.Entries, e => e.ClientId == cid);
        Assert.Equal(pcn, repEntry.Pcn);

        // ReportFilter finds client by hyphenless normalized PCN
        var filteredReport = ReportFilter.Apply(focalView.Entries, new ReportClientFilter { Search = hyphenlessPcn });
        Assert.Equal(1, filteredReport.FilteredCount);

        // Focal Excel & PDF exports include authorized PCN (with leading zeroes preserved)
        Assert.True((await host.Reports.SaveClientRemarksAsync(period, cid, "Completed aid")).Success);
        Assert.True((await host.Reports.SubmitAsync(period, "Verified submission")).Success);
        var fXlsx = (await host.Exports.ExportFocalReportExcelAsync(period)).Value!;
        var fPdf = (await host.Exports.ExportFocalReportPdfAsync(period)).Value!;

        using (var ms = new MemoryStream(fXlsx.Content))
        using (var wb = new XLWorkbook(ms))
        {
            var sheet = wb.Worksheet("Clients Served");
            Assert.Equal("PCN", sheet.Cell(1, 2).GetString());
            Assert.Equal(pcn, sheet.Cell(2, 2).GetString());
        }
        using (var doc = PdfDocument.Open(fPdf.Content))
        {
            var pdfText = string.Join("\n", doc.GetPages().Select(p => p.Text));
            Assert.Contains(pcn, pdfText);
        }

        // Administrator views & consolidated exports mask names and NEVER expose unmasked PCN
        await host.LoginAdminAsync();
        var adminListByRawPcn = (await host.Clients.ListAsync(new ClientQuery { Search = pcn })).Value!;
        Assert.DoesNotContain(adminListByRawPcn.Items, i => i.Id == cid);
        var adminAll = (await host.Clients.ListAsync(new ClientQuery { PageSize = 500 })).Value!;
        Assert.All(adminAll.Items, item => Assert.Equal("", item.Pcn));

        var consPdf = (await host.Exports.ExportConsolidatedPdfAsync(new ConsolidatedQuery { Period = period })).Value!;
        using (var cdoc = PdfDocument.Open(consPdf.Content))
        {
            var cText = string.Join("\n", cdoc.GetPages().Select(p => p.Text));
            Assert.DoesNotContain(pcn, cText);
        }
    }
}
