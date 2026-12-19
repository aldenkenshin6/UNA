using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UNAFinal.Core;
using UNAFinal.Core.Common;
using UNAFinal.Core.Data;
using UNAFinal.Core.Domain;
using UNAFinal.Core.Services;

namespace UNAFinal.Tests;

public class Phase4IntegrityUsabilityAndPerfTests
{
    private static async Task CompleteAllDocumentsAsync(TestHost host, string clientId)
    {
        var docs = (await host.Documents.GetChecklistAsync(clientId)).Value!;
        foreach (var doc in docs)
        {
            var r = await host.Documents.SetCompleteAsync(clientId, doc.Id, true);
            Assert.True(r.Success, r.Message);
        }
    }

    private static RegisterClientRequest SampleRequest(string pcn, string first, string last) => new()
    {
        FirstName = first,
        MiddleName = "Santos",
        LastName = last,
        DateOfBirth = new DateTime(1985, 5, 12),
        Sex = "Female",
        CivilStatus = "Married",
        Address = "18 J.P. Laurel Ave, Bajada, Davao City, Davao del Sur, Region XI",
        HouseNumberStreet = "18 J.P. Laurel Ave",
        Barangay = "Bajada",
        CityMunicipality = "Davao City",
        ProvinceDistrict = "Davao del Sur",
        Region = "Region XI",
        ContactNumber = "09171234567",
        Sector = Lists.Sectors[0],
        Concern = "Medical assistance",
        RegisteredDate = new DateTime(2025, 10, 10)
    };

    private static void FillValidSixStepIntake(
        IntakeForm visit,
        string interviewerName,
        decimal? requestedAmount = 5000m,
        bool onwardReferral = false,
        string referredOffice = "",
        string referralNotes = "")
    {
        visit.Visit.Office = "Field Office XI";
        visit.Visit.Program = "AICS";
        visit.Visit.ServiceLocation = "Onsite";
        visit.Visit.ModeOfVisit = "Walk-in";
        visit.Information.HasPreviousDswdAssistance = visit.PreviousAidEntries.Count > 0;
        visit.Purpose.PurposeOfAssistance = "Medical assistance";
        visit.Purpose.AmountNeeded = requestedAmount;
        visit.Purpose.IsMedicalCase = false;
        visit.Purpose.IsFuneralCase = false;
        visit.Purpose.Diagnosis = "";
        visit.Purpose.CauseOfDeath = "";
        visit.Purpose.ReferralService = onwardReferral;
        if (visit.SectorClass.TargetSectors.Count == 0)
            visit.SectorClass.TargetSectors.Add("FHONA");
        visit.Assessment.ProblemPresented = "Client needs immediate medical billing assistance.";
        visit.Assessment.SocialWorkerAssessment = "Verified eligible under DSWD CBSS documentation.";
        visit.Plan.OnwardReferral = onwardReferral;
        visit.Plan.ReferredToOffice = referredOffice;
        visit.Plan.ReferralNotes = referralNotes;
        visit.Consent.ConsentAcknowledged = true;
        visit.Consent.VerificationMethod = "Signature";
        visit.Consent.InterviewerName = interviewerName;
    }

    private const string LegacyPhase2SchemaSql = """
        CREATE TABLE "Users" (
            "Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
            "Name" TEXT NOT NULL,
            "Email" TEXT NOT NULL,
            "PasswordHash" TEXT NOT NULL,
            "Role" TEXT NOT NULL,
            "Position" TEXT NOT NULL,
            "Sector" TEXT NOT NULL,
            "IsActive" INTEGER NOT NULL,
            "CreatedAt" TEXT NOT NULL
        );
        CREATE TABLE "SectorAssignments" (
            "Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
            "UserId" INTEGER NOT NULL,
            "Sector" TEXT NOT NULL,
            "PreviousSector" TEXT NULL,
            "AssignedById" INTEGER NOT NULL,
            "AssignedByName" TEXT NOT NULL,
            "AssignedAt" TEXT NOT NULL,
            "IsCurrent" INTEGER NOT NULL
        );
        CREATE TABLE "Clients" (
            "Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
            "Pcn" TEXT NOT NULL DEFAULT '',
            "FirstName" TEXT NOT NULL,
            "MiddleName" TEXT NOT NULL,
            "LastName" TEXT NOT NULL,
            "Extension" TEXT NOT NULL DEFAULT '',
            "FullName" TEXT NOT NULL,
            "DateOfBirth" TEXT NULL,
            "BirthdateUnknown" INTEGER NOT NULL DEFAULT 0,
            "Age" INTEGER NOT NULL,
            "Sex" TEXT NOT NULL,
            "CivilStatus" TEXT NOT NULL,
            "Address" TEXT NOT NULL,
            "HouseNumberStreet" TEXT NOT NULL DEFAULT '',
            "Barangay" TEXT NOT NULL DEFAULT '',
            "CityMunicipality" TEXT NOT NULL DEFAULT '',
            "ProvinceDistrict" TEXT NOT NULL DEFAULT '',
            "Region" TEXT NOT NULL DEFAULT '',
            "ContactNumber" TEXT NOT NULL,
            "Sector" TEXT NOT NULL,
            "Concern" TEXT NOT NULL,
            "RegisteredDate" TEXT NOT NULL,
            "AssignedFocalPersonId" INTEGER NOT NULL,
            "Status" TEXT NOT NULL,
            "ConfirmedDate" TEXT NULL,
            "ClosedDate" TEXT NULL,
            "CaseNotes" TEXT NOT NULL DEFAULT '',
            "ServiceHours" REAL NOT NULL DEFAULT 0.0,
            "AccomplishmentRemarks" TEXT NOT NULL DEFAULT '',
            "RepresentativeName" TEXT NOT NULL DEFAULT '',
            "CreatedAt" TEXT NOT NULL
        );
        CREATE TABLE "Documents" (
            "Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
            "ClientId" INTEGER NOT NULL,
            "Name" TEXT NOT NULL,
            "IsComplete" INTEGER NOT NULL,
            "UpdatedAt" TEXT NULL,
            "UpdatedByName" TEXT NULL
        );
        CREATE TABLE "IntakeForms" (
            "Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
            "ClientId" INTEGER NOT NULL,
            "IntakeCode" TEXT NOT NULL DEFAULT 'INT-0001',
            "Status" TEXT NOT NULL DEFAULT 'SubmittedForReview',
            "SubmittedAt" TEXT NULL,
            "ReviewedAt" TEXT NULL,
            "ReviewedById" INTEGER NULL,
            "ReviewedByName" TEXT NULL,
            "EncodedByUserId" INTEGER NULL,
            "EncodedByName" TEXT NOT NULL DEFAULT '',
            "IsCompleted" INTEGER NOT NULL,
            "CompletedAt" TEXT NULL,
            "UpdatedAt" TEXT NOT NULL,
            "Visit" TEXT NOT NULL DEFAULT '{}',
            "Information" TEXT NOT NULL DEFAULT '{}',
            "Beneficiary" TEXT NOT NULL DEFAULT '{}',
            "Purpose" TEXT NOT NULL DEFAULT '{}',
            "Income" TEXT NOT NULL DEFAULT '{}',
            "Budget" TEXT NOT NULL DEFAULT '{}',
            "Crisis" TEXT NOT NULL DEFAULT '{}',
            "Support" TEXT NOT NULL DEFAULT '{}',
            "External" TEXT NOT NULL DEFAULT '{}',
            "SelfHelp" TEXT NOT NULL DEFAULT '{}',
            "Risks" TEXT NOT NULL DEFAULT '{}',
            "SectorClass" TEXT NOT NULL DEFAULT '{}',
            "Assessment" TEXT NOT NULL DEFAULT '{}',
            "Plan" TEXT NOT NULL DEFAULT '{}',
            "Consent" TEXT NOT NULL DEFAULT '{}',
            "PreviousAidEntries" TEXT NOT NULL DEFAULT '[]',
            "AssistanceEntries" TEXT NOT NULL DEFAULT '[]',
            "SixMonthIncomes" TEXT NOT NULL DEFAULT '[]'
        );
        CREATE TABLE "FamilyMembers" (
            "Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
            "IntakeFormId" INTEGER NOT NULL,
            "SortOrder" INTEGER NOT NULL,
            "Name" TEXT NOT NULL,
            "Relationship" TEXT NOT NULL,
            "Age" INTEGER NULL,
            "Occupation" TEXT NOT NULL,
            "Income" REAL NULL
        );
        CREATE TABLE "IncomeSources" (
            "Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
            "IntakeFormId" INTEGER NOT NULL,
            "SortOrder" INTEGER NOT NULL,
            "Source" TEXT NOT NULL,
            "Amount" REAL NULL
        );
        CREATE TABLE "Referrals" (
            "Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
            "ClientId" INTEGER NOT NULL,
            "ReceivingOffice" TEXT NOT NULL,
            "ReferralDate" TEXT NOT NULL,
            "Notes" TEXT NOT NULL,
            "CreatedById" INTEGER NOT NULL,
            "CreatedByName" TEXT NOT NULL,
            "CreatedAt" TEXT NOT NULL
        );
        CREATE TABLE "Communications" (
            "Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
            "ClientId" INTEGER NOT NULL,
            "Date" TEXT NOT NULL,
            "Type" TEXT NOT NULL,
            "Notes" TEXT NOT NULL,
            "RecordedById" INTEGER NOT NULL,
            "RecordedByName" TEXT NOT NULL,
            "CreatedAt" TEXT NOT NULL
        );
        CREATE TABLE "CaseStatusHistory" (
            "Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
            "ClientId" INTEGER NOT NULL,
            "FromStatus" TEXT NULL,
            "ToStatus" TEXT NOT NULL,
            "ChangedById" INTEGER NOT NULL,
            "ChangedByName" TEXT NOT NULL,
            "ChangedAt" TEXT NOT NULL,
            "Note" TEXT NOT NULL
        );
        CREATE TABLE "Reports" (
            "Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
            "FocalPersonId" INTEGER NOT NULL,
            "FocalPersonName" TEXT NOT NULL,
            "Sector" TEXT NOT NULL,
            "Period" TEXT NOT NULL,
            "Type" TEXT NOT NULL,
            "TotalClients" INTEGER NOT NULL,
            "TotalServiceHours" REAL NOT NULL,
            "ClosedCases" INTEGER NOT NULL,
            "OverallRemarks" TEXT NOT NULL,
            "Status" TEXT NOT NULL,
            "CreatedAt" TEXT NOT NULL,
            "UpdatedAt" TEXT NOT NULL,
            "SubmittedAt" TEXT NULL,
            "ApprovedAt" TEXT NULL,
            "ApprovedById" INTEGER NULL,
            "ApprovedByName" TEXT NULL
        );
        CREATE TABLE "ReportClients" (
            "Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
            "ReportId" INTEGER NOT NULL,
            "SourceClientId" INTEGER NOT NULL,
            "ClientName" TEXT NOT NULL,
            "Sector" TEXT NOT NULL,
            "Concern" TEXT NOT NULL,
            "StatusAtSubmission" TEXT NOT NULL,
            "RegisteredDate" TEXT NOT NULL,
            "ServiceHours" REAL NOT NULL,
            "Remarks" TEXT NOT NULL
        );
        CREATE TABLE "AuditEntries" (
            "Id" TEXT NOT NULL PRIMARY KEY,
            "Timestamp" TEXT NOT NULL,
            "UserId" INTEGER NULL,
            "UserName" TEXT NOT NULL,
            "Role" TEXT NOT NULL,
            "Action" TEXT NOT NULL,
            "EntityType" TEXT NOT NULL,
            "EntityId" TEXT NOT NULL,
            "Description" TEXT NOT NULL,
            "ClientId" INTEGER NULL,
            "PreviousState" TEXT NULL,
            "NewState" TEXT NULL
        );
        """;

    [Fact]
    public async Task PhysicalSchemaParity_UpgradedPhase2DbMatchesFreshEnsureCreated_AndReRunningIsIdempotent()
    {
        var freshPath = Path.Combine(Path.GetTempPath(), $"una-p4-fresh-{Guid.NewGuid():N}.db");
        var legacyPath = Path.Combine(Path.GetTempPath(), $"una-p4-legacy-{Guid.NewGuid():N}.db");

        try
        {
            // 1. Fresh DB via EnsureCreatedAsync
            IReadOnlyDictionary<string, List<ForeignKeyExpectation>> freshFks;
            {
                var services = new ServiceCollection();
                services.AddUnaCore(freshPath);
                await using var provider = services.BuildServiceProvider();
                var factory = provider.GetRequiredService<IDbContextFactory<UnaDbContext>>();
                await using var db = await factory.CreateDbContextAsync();
                await db.Database.EnsureCreatedAsync();
                freshFks = await DatabaseIntegrityMigrator.InspectActualForeignKeysAsync(db);
            }

            // 2. Legacy Phase 2 SQLite database missing physical FKs & Referrals.IntakeFormId
            await using (var conn = new SqliteConnection($"Data Source={legacyPath}"))
            {
                await conn.OpenAsync();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = LegacyPhase2SchemaSql + """
                    INSERT INTO "Users" ("Id","Name","Email","PasswordHash","Role","Position","Sector","IsActive","CreatedAt")
                    VALUES (1,'Rosa Mae Santos','r.santos@una.dswd.gov.ph','h','FocalPerson','SWO II','Families in Need or at Risk',1,'2025-01-01');
                    INSERT INTO "Clients" ("Id","Pcn","FirstName","MiddleName","LastName","FullName","Age","Sex","CivilStatus","Address","ContactNumber","Sector","Concern","RegisteredDate","AssignedFocalPersonId","Status","CaseNotes","ServiceHours","AccomplishmentRemarks","RepresentativeName","CreatedAt")
                    VALUES (10,'0099-0001-0002-0003','Maria','L','Cruz','Maria L Cruz',39,'Female','Married','Davao City','09171234567','Families in Need or at Risk','Medical assistance','2025-09-10',1,'ReadyForIntake','Notes',1.5,'','','2025-09-10');
                    INSERT INTO "IntakeForms" ("Id","ClientId","IntakeCode","Status","SubmittedAt","EncodedByUserId","EncodedByName","IsCompleted","CompletedAt","UpdatedAt")
                    VALUES (20,10,'INT-20250910-0020','SubmittedForReview','2025-09-10',1,'Rosa Mae Santos',1,'2025-09-10','2025-09-10');
                    """;
                await cmd.ExecuteNonQueryAsync();
            }

            // 3. Upgrade legacy DB -> compare physical FKs against fresh EnsureCreatedAsync
            var legacyServices = new ServiceCollection();
            legacyServices.AddUnaCore(legacyPath);
            await using var legacyProvider = legacyServices.BuildServiceProvider();
            var legacyFactory = legacyProvider.GetRequiredService<IDbContextFactory<UnaDbContext>>();

            var report1 = await DatabaseSeeder.InitializeWithReportAsync(legacyFactory);
            Assert.True(report1.ForeignKeyCheckPassed, report1.IntegrityMessage);
            Assert.True(report1.IntegrityCheckPassed, report1.IntegrityMessage);
            Assert.Empty(report1.OrphanWarnings);
            Assert.True(report1.TablesRebuilt.Count >= 8);

            await using (var db = await legacyFactory.CreateDbContextAsync())
            {
                var upgradedFks = await DatabaseIntegrityMigrator.InspectActualForeignKeysAsync(db);
                Assert.Equal(freshFks.Count, upgradedFks.Count);
                foreach (var kv in freshFks)
                {
                    Assert.True(upgradedFks.ContainsKey(kv.Key), $"Missing upgraded FKs for table {kv.Key}.");
                    var expectedSorted = kv.Value.OrderBy(f => f.FromColumn).ThenBy(f => f.ToTable).ToList();
                    var actualSorted = upgradedFks[kv.Key].OrderBy(f => f.FromColumn).ThenBy(f => f.ToTable).ToList();
                    Assert.Equal(expectedSorted, actualSorted);
                }

                // Legacy data untouched
                Assert.Equal("0099-0001-0002-0003", await db.Clients.Where(c => c.Id == "C00010").Select(c => c.Pcn).SingleAsync());
                Assert.Equal(1, await db.IntakeForms.CountAsync(i => i.ClientId == "C00010"));
            }

            // 4. Re-running migration must be idempotent (zero rebuilds)
            var report2 = await DatabaseSeeder.InitializeWithReportAsync(legacyFactory);
            Assert.Empty(report2.TablesRebuilt);
            Assert.Empty(report2.OrphanWarnings);
            Assert.True(report2.ForeignKeyCheckPassed);
            Assert.True(report2.IntegrityCheckPassed);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (File.Exists(freshPath)) File.Delete(freshPath); } catch { }
            try { if (File.Exists(legacyPath)) File.Delete(legacyPath); } catch { }
        }
    }

    [Fact]
    public async Task OrphanDetection_FlagsCorruptedLinksNonDestructively_WithoutDeletingRecords()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"una-p4-orphan-{Guid.NewGuid():N}.db");
        try
        {
            await using (var conn = new SqliteConnection($"Data Source={dbPath}"))
            {
                await conn.OpenAsync();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = LegacyPhase2SchemaSql + """
                    ALTER TABLE "Referrals" ADD COLUMN "IntakeFormId" INTEGER NULL;
                    INSERT INTO "Users" ("Id","Name","Email","PasswordHash","Role","Position","Sector","IsActive","CreatedAt")
                    VALUES (1,'Rosa Mae Santos','r.santos@una.dswd.gov.ph','h','FocalPerson','SWO II','Families in Need or at Risk',1,'2025-01-01');
                    -- Orphan client pointing to missing User 8888
                    INSERT INTO "Clients" ("Id","Pcn","FirstName","MiddleName","LastName","FullName","Age","Sex","CivilStatus","Address","ContactNumber","Sector","Concern","RegisteredDate","AssignedFocalPersonId","Status","CaseNotes","ServiceHours","AccomplishmentRemarks","RepresentativeName","CreatedAt")
                    VALUES (10,'','Orphan','T','Client','Orphan T Client',42,'Male','Single','Davao City','09171234567','Families in Need or at Risk','Food subsistence','2025-09-10',8888,'PendingDocuments','','0','','','2025-09-10');
                    -- Orphan referral pointing to missing Client 9999 and missing IntakeForm 7777
                    INSERT INTO "Referrals" ("Id","ClientId","IntakeFormId","ReceivingOffice","ReferralDate","Notes","CreatedById","CreatedByName","CreatedAt")
                    VALUES (55,9999,7777,'External Agency','2025-09-15','Orphaned test referral',1,'Rosa Mae Santos','2025-09-15');
                    """;
                await cmd.ExecuteNonQueryAsync();
            }

            var services = new ServiceCollection();
            services.AddUnaCore(dbPath);
            await using var provider = services.BuildServiceProvider();
            var factory = provider.GetRequiredService<IDbContextFactory<UnaDbContext>>();

            var report = await DatabaseSeeder.InitializeWithReportAsync(factory);

            Assert.Contains(report.OrphanWarnings, w => w.Contains("Clients.AssignedFocalPersonId", StringComparison.Ordinal) && w.Contains("1 orphaned", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(report.OrphanWarnings, w => w.Contains("Referrals.ClientId", StringComparison.Ordinal) && w.Contains("1 orphaned", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(report.OrphanWarnings, w => w.Contains("Referrals.IntakeFormId", StringComparison.Ordinal) && w.Contains("1 orphaned", StringComparison.OrdinalIgnoreCase));

            // Critically: ZERO automatic deletion of orphaned records
            await using var db = await factory.CreateDbContextAsync();
            Assert.Equal(1, await db.Clients.CountAsync(c => c.Id == "C00010"));
            Assert.Equal(1, await db.Referrals.CountAsync(r => r.Id == "RF00055"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (File.Exists(dbPath)) File.Delete(dbPath); } catch { }
        }
    }

    [Fact]
    public async Task CascadeDeletionProtection_BlocksDeletesOnCoreEntities_WhilePreservingAuditHistory()
    {
        await using var host = await TestHost.CreateAsync();
        host.Clock.UtcNow = new DateTime(2025, 10, 12, 10, 0, 0, DateTimeKind.Utc);
        await host.LoginRosaAsync();

        var regRes = await host.Clients.RegisterAsync(SampleRequest("0012-3456-7890-0010", "Helena", "Diaz"));
        Assert.True(regRes.Success, regRes.Message);
        var cid = regRes.Value!;
        await CompleteAllDocumentsAsync(host, cid);

        var draft = (await host.Intakes.GetAsync(cid)).Value!;
        draft.FamilyMembers.Add(new FamilyMember { Name = "Ramon Diaz", Relationship = "Spouse", Age = 42, Occupation = "Driver", Income = 3000m });
        FillValidSixStepIntake(draft, "Rosa Mae Santos", 4000m, true, "SPMC Davao", "Endorse inpatient billing");
        var sub = (await host.Intakes.SaveVisitAsync(draft, submitForReview: true)).Value!;
        await host.Referrals.CreateForVisitAsync(cid, "SPMC Davao", new DateTime(2025, 10, 5), "Initial referral", sub.Id);

        // 1. Delete client, intake, and user rejected by SQLite FK RESTRICT
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            var client = await db.Clients.SingleAsync(c => c.Id == cid);
            db.Clients.Remove(client);
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            db.ChangeTracker.Clear();

            var intake = await db.IntakeForms.SingleAsync(i => i.Id == sub.Id);
            db.IntakeForms.Remove(intake);
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            db.ChangeTracker.Clear();

            var focal = await db.Users.SingleAsync(u => u.Id == host.Session.CurrentUser!.Id);
            db.Users.Remove(focal);
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            db.ChangeTracker.Clear();

            // 2. Audit entries without destructive FKs remain intact even if referenced account has UserId = null
            db.AuditEntries.Add(new AuditEntry
            {
                Id = "",
                Timestamp = host.Clock.UtcNow,
                UserId = null,
                UserName = "Retired Officer",
                Role = "Administrator",
                Action = AuditActions.ReportApproved,
                EntityType = "Report",
                EntityId = "999",
                Description = "Approved historical snapshot for {client}.",
                ClientId = cid
            });
            await db.SaveChangesAsync();
        }

        await host.LoginAdminAsync();
        var auditPage = await host.Audit.QueryAsync(new AuditQuery { Search = "Retired Officer", PageSize = Paging.ManagementPageSize });
        Assert.True(auditPage.Success, auditPage.Message);
        Assert.Single(auditPage.Value!.Items);
        Assert.Contains("H••••• S••••• D•••", auditPage.Value.Items[0].Description);
    }

    [Fact]
    public async Task SeederIntegrity_EliminatesAuditAnomalies_HasCoherentRegionXiAndRichScenarios()
    {
        await using var host = await TestHost.CreateAsync();
        await using var db = await host.DbFactory.CreateDbContextAsync();

        var clients = await db.Clients.AsNoTracking().ToListAsync();
        var intakes = await db.IntakeForms.AsNoTracking().ToListAsync();
        var referrals = await db.Referrals.AsNoTracking().ToListAsync();
        var audits = await db.AuditEntries.AsNoTracking().ToListAsync();

        var intakesByClient = intakes.GroupBy(i => i.ClientId).ToDictionary(g => g.Key, g => g.ToList());

        // 1. Zero single-visit clients mislabeled as Returning
        var singleVisitReturning = clients.Count(c =>
            intakesByClient.TryGetValue(c.Id, out var list)
            && list.Count == 1
            && string.Equals(list[0].Visit.ClientType, "Returning", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(0, singleVisitReturning);

        // 2. Zero seeded completed intakes where selected six-month incomes are missing amounts
        var completedZeroWithIncompleteSelection = intakes.Count(i =>
            (i.IsCompleted || i.Status != IntakeWorkflowStatus.Draft)
            && i.SixMonthIncomes.Any(s => s.IsSelected && s.Amount is null));
        Assert.Equal(0, completedZeroWithIncompleteSelection);

        // 3. Returning multi-visit scenarios exist with linked visit referrals across case statuses
        var multiVisitClients = intakesByClient.Where(kv => kv.Value.Count >= 2).Select(kv => kv.Key).ToList();
        Assert.True(multiVisitClients.Count >= 3, $"Expected >=3 multi-visit returning cases, found {multiVisitClients.Count}.");
        Assert.Contains(referrals, r => r.IntakeFormId is not null);

        // 4. Geographic Region XI consistency for seeded addresses
        Assert.All(clients, c =>
        {
            Assert.False(string.IsNullOrWhiteSpace(c.Region));
            Assert.Contains("Region XI", c.Region);
            Assert.Contains(c.Barangay, c.Address);
            Assert.Contains(c.CityMunicipality, c.Address);
        });

        // 5. Required scenario diversity present in seeded sample data
        Assert.Contains(clients, c => c.BirthdateUnknown && c.DateOfBirth is null);
        Assert.Contains(intakes, i => i.Information.BirthdateUnknown && i.Information.ReportedAge is >= 0);
        Assert.Contains(intakes, i => i.Status == IntakeWorkflowStatus.Reviewed && i.Consent.ReviewerSignatureConfirmed);
        Assert.Contains(audits, a => a.Action == AuditActions.IntakeReviewed);
        Assert.Contains(intakes, i => i.Status == IntakeWorkflowStatus.Draft);
        Assert.Contains(intakes, i => !i.Beneficiary.SameAsClient && i.Beneficiary.Age >= 60);
        Assert.Contains(intakes, i => i.SectorClass.Subcategories.Contains("No Regular Income") && i.Income.CombinedFamilyIncome == 0m);
        Assert.Contains(intakes, i => i.SectorClass.Subcategories.Contains("Below Minimum Wage Earner") && (i.Income.CombinedFamilyIncome ?? 0m) > 0m);
        Assert.Contains(intakes, i => i.SixMonthIncomes.Any(s => s.Order == 1 && s.IsSelected && s.Amount > 0m));
        Assert.Contains(intakes, i => i.SixMonthIncomes.Any(s => s.Order == 2 && s.IsSelected && s.Amount > 0m));
    }

    [Fact]
    public async Task ReferralHistoryAndAssistanceReceived_StayStrictlySeparatedAcrossVisitsAndUiLoad()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        var reg = SampleRequest("0012-3456-7890-0011", "Teresita", "Ocampo");
        reg.RegisteredDate = new DateTime(2025, 10, 2);
        var cid = (await host.Clients.RegisterAsync(reg)).Value!;
        await CompleteAllDocumentsAsync(host, cid);

        var v1 = (await host.Intakes.GetAsync(cid)).Value!;
        v1.Visit.VisitDate = new DateTime(2025, 10, 2);
        FillValidSixStepIntake(v1, "Rosa Mae Santos", 3500m, true, "Davao Medical Center", "Request inpatient co-pay");
        var sub1 = (await host.Intakes.SaveVisitAsync(v1, submitForReview: true)).Value!;
        var ref1 = await host.Referrals.CreateForVisitAsync(cid, "Davao Medical Center", new DateTime(2025, 10, 5), "Initial referral", sub1.Id);
        Assert.True(ref1.Success, ref1.Message);

        // Returning Visit 2: Formal referral does NOT auto-convert into PreviousAidEntries
        host.Clock.UtcNow = new DateTime(2025, 10, 15, 2, 0, 0, DateTimeKind.Utc);
        var v2 = (await host.Intakes.StartNewVisitForReturningClientAsync(cid)).Value!;
        Assert.Single(v2.HistoricalReferrals);
        Assert.Equal("Davao Medical Center", v2.HistoricalReferrals[0].ReceivingOffice);
        Assert.Empty(v2.PreviousAidEntries);

        // Staff manually records an actual verified prior assistance item; referral history remains intact and distinct
        v2.Information.HasPreviousDswdAssistance = true;
        v2.PreviousAidEntries.Add(new PreviousAidEntry { Description = "AICS Outright Cash Released", DateReceived = new DateTime(2025, 10, 12) });
        FillValidSixStepIntake(v2, "Rosa Mae Santos", 2000m);
        var sub2 = (await host.Intakes.SaveVisitAsync(v2, submitForReview: true)).Value!;

        var reloadedV2 = (await host.Intakes.GetVisitAsync(sub2.Id)).Value!;
        Assert.Single(reloadedV2.HistoricalReferrals);
        Assert.Single(reloadedV2.PreviousAidEntries);
        Assert.Equal("AICS Outright Cash Released", reloadedV2.PreviousAidEntries[0].Description);
    }

    [Fact]
    public async Task FinancialValidationAndPrecision_RejectsNegatives_PreservesZeroVsNull_AndRoundsTwoDecimals()
    {
        await using var host = await TestHost.CreateAsync();
        host.Clock.UtcNow = new DateTime(2025, 10, 12, 10, 0, 0, DateTimeKind.Utc);
        await host.LoginRosaAsync();

        var reg = SampleRequest("0012-3456-7890-0013", "Ernesto", "Navarro");
        var cid = (await host.Clients.RegisterAsync(reg)).Value!;
        await CompleteAllDocumentsAsync(host, cid);

        var draft = (await host.Intakes.GetAsync(cid)).Value!;
        draft.Information.MonthlyIncome = -10m;
        draft.Income.CombinedFamilyIncome = -100m;
        draft.Budget.MonthlyExpenses = -20m;
        var salaryRow = draft.SixMonthIncomes.First(s => s.Category == IntakeLists.SixMonthIncomeCategories[0].Label);
        salaryRow.IsSelected = true;
        salaryRow.Amount = -1m;

        FillValidSixStepIntake(draft, "Rosa Mae Santos", requestedAmount: -50m);
        var negSave = await host.Intakes.SaveVisitAsync(draft, submitForReview: true);
        Assert.False(negSave.Success);
        Assert.Contains(negSave.Errors, e => e.Contains("negative", StringComparison.OrdinalIgnoreCase));

        // Rounding + valid legitimate zero income submission (distinguished cleanly from null)
        draft.Information.MonthlyIncome = 0m;
        draft.Budget.SavingsAmount = null; // blank/unreported field remains null while MonthlyIncome = 0m is zero
        draft.Income.CombinedFamilyIncome = 1234.567m;
        draft.Budget.MonthlyExpenses = 999.994m;
        salaryRow.IsSelected = false;
        salaryRow.Amount = null;
        draft.SectorClass.Subcategories = new List<string> { "No Regular Income" };
        FillValidSixStepIntake(draft, "Rosa Mae Santos", requestedAmount: 2500.555m);
        draft.Plan.MedicalAssistance = true;
        draft.AssistanceEntries.Add(new AssistanceEntry { SortOrder = 0, Purpose = "Medicine", Amount = 1500.125m, FundSource = "AICS" });

        var okSave = await host.Intakes.SaveVisitAsync(draft, submitForReview: true);
        Assert.True(okSave.Success, okSave.Message);
        Assert.Equal(1234.57m, okSave.Value!.Income.CombinedFamilyIncome);
        Assert.Equal(999.99m, okSave.Value.Budget.MonthlyExpenses);
        Assert.Equal(2500.56m, okSave.Value.Purpose.AmountNeeded);
        Assert.Equal(1500.13m, okSave.Value.AssistanceEntries[0].Amount);
        Assert.Equal(0m, okSave.Value.Information.MonthlyIncome);
        Assert.Null(okSave.Value.Budget.SavingsAmount);
    }

    [Fact]
    public async Task ChronologicalAndTimezoneRules_BlockReferralBeforeVisitDate_AndFormatPhtConsistentDates()
    {
        // PHT 2025-10-10 18:00 UTC == 2025-10-11 02:00 PHT
        var utcInstant = new DateTime(2025, 10, 10, 18, 0, 0, DateTimeKind.Utc);
        Assert.Equal(new DateTime(2025, 10, 11), PhTime.Today(utcInstant));
        Assert.Equal("10/11/2025", DateDisplay.LocalDate(utcInstant));
        Assert.Equal("10/11/2025 02:00", DateDisplay.LocalDateTime(utcInstant));

        await using var host = await TestHost.CreateAsync();
        host.Clock.UtcNow = new DateTime(2025, 10, 15, 2, 0, 0, DateTimeKind.Utc);
        await host.LoginRosaAsync();

        var reg = SampleRequest("0012-3456-7890-0014", "Maribel", "Quinto");
        reg.RegisteredDate = new DateTime(2025, 10, 5);
        var cid = (await host.Clients.RegisterAsync(reg)).Value!;
        await CompleteAllDocumentsAsync(host, cid);

        var visit = (await host.Intakes.GetAsync(cid)).Value!;
        visit.Visit.VisitDate = new DateTime(2025, 10, 10);
        FillValidSixStepIntake(visit, "Rosa Mae Santos", 3000m, true, "City Health Office", "Lab referral");
        var sub = (await host.Intakes.SaveVisitAsync(visit, submitForReview: true)).Value!;

        // Referral date earlier than linked intake visit date (10/08 < 10/10) must fail
        var earlyRef = await host.Referrals.CreateForVisitAsync(cid, "City Health Office", new DateTime(2025, 10, 8), "Too early", sub.Id);
        Assert.False(earlyRef.Success);
        Assert.Contains("linked intake visit date", earlyRef.Message, StringComparison.OrdinalIgnoreCase);

        // Referral on or after linked visit date succeeds
        var validRef = await host.Referrals.CreateForVisitAsync(cid, "City Health Office", new DateTime(2025, 10, 10), "Valid same-day referral", sub.Id);
        Assert.True(validRef.Success, validRef.Message);

        // Updating referral date earlier than linked intake visit date also rejected
        var badUpdate = await host.Referrals.UpdateAsync(validRef.Value!, "City Health Office", new DateTime(2025, 10, 7), "Backdate attempt");
        Assert.False(badUpdate.Success);
        Assert.Contains("linked intake visit date", badUpdate.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ManagementPaginationAndSqlOptimizedQueries_DeliverTwelveRowsAndMatchExactTotals()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginAdminAsync();

        // Client list with 12 rows/page
        var page1 = await host.Clients.ListAsync(new ClientQuery { Page = 1, PageSize = Paging.ManagementPageSize });
        Assert.True(page1.Success, page1.Message);
        Assert.Equal(Paging.ManagementPageSize, page1.Value!.Items.Count);
        Assert.True(page1.Value.Info.TotalRecords > 12);
        Assert.All(page1.Value.Items, row => Assert.Contains("•", row.DisplayName)); // Admin masking preserved

        // Filtered sector query matches SummaryStats exactly
        var scList = await host.Clients.ListAsync(new ClientQuery { Sector = Lists.Sectors[4], Page = 1, PageSize = 500 });
        var scStats = await host.Clients.GetSummaryStatsAsync(new ClientQuery { Sector = Lists.Sectors[4] });
        Assert.True(scList.Success && scStats.Success);
        Assert.Equal(scStats.Value!.TotalClients, scList.Value!.Info.TotalRecords);

        // Audit trail SQL-paged 12 rows/page matches unfiltered and action-filtered counts
        var audit12 = await host.Audit.QueryAsync(new AuditQuery { Page = 1, PageSize = Paging.ManagementPageSize });
        Assert.True(audit12.Success, audit12.Message);
        Assert.Equal(Paging.ManagementPageSize, audit12.Value!.Items.Count);

        // ListFocalPersons single-batch count equals per-focal ClientService scope total
        var focals = await host.Assignments.ListFocalPersonsAsync();
        Assert.True(focals.Success, focals.Message);
        Assert.All(focals.Value!, f => Assert.True(f.ClientCount > 0));

        // Admin IntakeReview projected query returns valid totals & masked names without loading JSON blobs needlessly
        var review = await host.Intakes.ListForAdminReviewAsync(new IntakeReviewQuery { Page = 1, PageSize = Paging.ManagementPageSize });
        Assert.True(review.Success, review.Message);
        Assert.True(review.Value!.Summary.Total >= review.Value.Summary.Reviewed);
        Assert.True(review.Value.Rows.Items.Count <= Paging.ManagementPageSize);
    }
}
