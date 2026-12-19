using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ClosedXML.Excel;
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

public class Phase6EndToEndQaTests
{
    private static async Task CompleteAllDocumentsAsync(TestHost host, string clientId)
    {
        var docs = (await host.Documents.GetChecklistAsync(clientId)).Value!;
        foreach (var d in docs)
        {
            var r = await host.Documents.SetCompleteAsync(clientId, d.Id, true);
            Assert.True(r.Success, r.Message);
        }
    }

    private static RegisterClientRequest SampleRegistration(string pcn, string first, string last, string sector, DateTime regDate) => new()
    {
        FirstName = first,
        MiddleName = "Reyes",
        LastName = last,
        DateOfBirth = new DateTime(1988, 6, 15),
        Sex = "Female",
        CivilStatus = "Single",
        Address = "25 McArthur Hwy, Matina Crossing, Davao City, Davao del Sur, Region XI",
        HouseNumberStreet = "25 McArthur Hwy",
        Barangay = "Matina Crossing",
        CityMunicipality = "Davao City",
        ProvinceDistrict = "Davao del Sur",
        Region = "Region XI",
        ContactNumber = "09175551234",
        Sector = sector,
        Concern = "Medical assistance",
        RegisteredDate = regDate
    };

    private static void FillSixStepValid(
        IntakeForm f,
        string interviewerName,
        bool isMedical = false,
        bool isFuneral = false,
        bool referralOnly = false,
        decimal? requestedAmount = 8000m)
    {
        f.Visit.Office = "Field Office XI";
        f.Visit.Program = "AICS";
        f.Visit.ServiceLocation = "Onsite";
        f.Visit.ModeOfVisit = "Walk-in";
        f.Information.HasPreviousDswdAssistance = f.PreviousAidEntries.Count > 0;
        f.Purpose.PurposeOfAssistance = isFuneral ? "Burial / funeral assistance" : isMedical ? "Medical assistance" : "Referral support";
        f.Purpose.IsMedicalCase = isMedical;
        f.Purpose.IsFuneralCase = isFuneral;
        f.Purpose.Diagnosis = isMedical ? "Acute pneumonia recovery" : "";
        f.Purpose.CauseOfDeath = isFuneral ? "Natural cardiac arrest" : "";
        f.Purpose.AmountNeeded = referralOnly ? null : requestedAmount;
        f.Purpose.ReferralService = referralOnly;
        if (f.SectorClass.TargetSectors.Count == 0)
            f.SectorClass.TargetSectors.Add("FHONA");
        f.Assessment.ProblemPresented = "Immediate household assistance requested.";
        f.Assessment.SocialWorkerAssessment = "Verified CBSS intake facts.";
        f.Plan.OnwardReferral = referralOnly;
        f.Plan.ReferredToOffice = referralOnly ? "SPMC Malasakit Center" : "";
        f.Plan.ReferralNotes = referralOnly ? "Medical social service endorsement." : "";
        f.Consent.ConsentAcknowledged = true;
        f.Consent.VerificationMethod = "Signature";
        f.Consent.InterviewerName = interviewerName;
    }

    [Fact]
    public async Task PriorityWalkthrough_RolesSharedSectorLogoutAndFullAdminMasking()
    {
        await using var host = await TestHost.CreateAsync();

        // 1. Two Focal accounts + one shared-sector case (client owned by Maria in Rosa's sector, vs another client outside Rosa's sector)
        string mariaSharedId;
        string outOfSectorId;
        string sharedFullName;
        string outOfSectorName;
        string rosaSector;
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            var rosa = await db.Users.SingleAsync(u => u.Email == DatabaseSeeder.RosaEmail);
            var maria = await db.Users.SingleAsync(u => u.Email == "m.villanueva@una.dswd.gov.ph");
            rosaSector = rosa.Sector!;

            var shared = await db.Clients.FirstAsync(c => c.AssignedFocalPersonId == maria.Id && c.Sector == rosaSector);
            mariaSharedId = shared.Id;
            sharedFullName = shared.FullName;

            var external = await db.Clients.FirstAsync(c => c.AssignedFocalPersonId != rosa.Id && c.Sector != rosaSector);
            outOfSectorId = external.Id;
            outOfSectorName = external.FullName;
        }

        // Log in as Rosa -> Permitted shared-sector client shows unmasked full name; out-of-sector IDOR fails everywhere
        await host.LoginRosaAsync();
        var sharedRes = await host.Clients.GetAsync(mariaSharedId);
        Assert.True(sharedRes.Success, sharedRes.Message);
        Assert.Equal(sharedFullName, sharedRes.Value!.DisplayName);

        Assert.Equal(ErrorCode.Forbidden, (await host.Clients.GetAsync(outOfSectorId)).Code);
        Assert.Equal(ErrorCode.Forbidden, (await host.Intakes.GetAsync(outOfSectorId)).Code);
        Assert.Equal(ErrorCode.Forbidden, (await host.Referrals.GetPrefillAsync(outOfSectorId)).Code);
        Assert.Equal(ErrorCode.Forbidden, (await host.Exports.ExportConsolidatedExcelAsync(new ConsolidatedQuery())).Code);
        Assert.Equal(ErrorCode.Forbidden, (await host.Dashboards.GetAdminAsync()).Code);
        Assert.Equal(ErrorCode.Forbidden, (await host.Get<PredictiveAnalyticsService>().LoadDashboardBundleAsync()).Code);

        // Set navigation/selection state then logout -> clears authenticated user and selection state
        host.Session.SelectedClientId = mariaSharedId;
        host.Session.SelectedReportPeriod = "October 2025";
        host.Session.SelectedReportId = "RP00001";
        await host.Auth.LogoutAsync();
        Assert.False(host.Session.IsAuthenticated);
        Assert.Null(host.Session.CurrentUser);
        Assert.Null(host.Session.SelectedClientId);
        Assert.Null(host.Session.SelectedReportPeriod);
        Assert.Null(host.Session.SelectedReportId);

        // Switch user to Maria -> owns her client and sees full name, cannot see out-of-sector client either
        await host.LoginFocalAsync("m.villanueva@una.dswd.gov.ph");
        var mariaGet = await host.Clients.GetAsync(mariaSharedId);
        Assert.True(mariaGet.Success);
        Assert.Equal(sharedFullName, mariaGet.Value!.DisplayName);

        await host.Auth.LogoutAsync();

        // Switch user to Administrator -> all UI lists, search, detail, intake review, audit & exports mask client names
        await host.LoginAdminAsync();
        var adminList = (await host.Clients.ListAsync(new ClientQuery { PageSize = 200 })).Value!;
        Assert.Contains(adminList.Items, x => x.Id == outOfSectorId);
        Assert.All(adminList.Items, x => Assert.Contains("•", x.DisplayName));
        Assert.DoesNotContain(adminList.Items, x => x.DisplayName.Contains(outOfSectorName, StringComparison.OrdinalIgnoreCase));

        var adminDetail = (await host.Clients.GetAsync(outOfSectorId)).Value!;
        Assert.Contains("•", adminDetail.DisplayName);
        Assert.DoesNotContain(outOfSectorName, adminDetail.DisplayName, StringComparison.OrdinalIgnoreCase);

        var adminCons = (await host.Reports.GetConsolidatedAsync(new ConsolidatedQuery())).Value!;
        var firstReportId = adminCons.Rows.Items.First().Id;
        var adminModal = (await host.Reports.GetDetailAsync(firstReportId, 1, 50)).Value!.Clients;
        Assert.All(adminModal.Items, e => Assert.Contains("•", e.ClientName));

        var adminSearchZero = (await host.Clients.ListAsync(new ClientQuery { Search = "Soledad", PageSize = 50 })).Value!;
        Assert.Empty(adminSearchZero.Items);

        var auditEntries = (await host.Audit.QueryAsync(new AuditQuery { PageSize = 50 })).Value!;
        Assert.DoesNotContain(auditEntries.Items, a => a.Description.Contains("Soledad Martinez", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task AnalyticsAndModels_MetricsHorizonsOutdatedLegacyDowngradeMalformedCsvAndNoVerifiedLabels()
    {
        // 1. Fresh DB with < 3 completed months => Forecasting reports Insufficient Data cleanly
        var emptyDbPath = Path.Combine(Path.GetTempPath(), $"una-p6-empty-{Guid.NewGuid():N}.db");
        try
        {
            var services = new ServiceCollection();
            services.AddUnaCore(emptyDbPath);
            var clock = new FakeClock { UtcNow = new DateTime(2025, 10, 15, 8, 0, 0, DateTimeKind.Utc) };
            services.AddSingleton<IClock>(clock);
            await using (var sp = services.BuildServiceProvider())
            {
                var factory = sp.GetRequiredService<IDbContextFactory<UnaDbContext>>();
                await using (var db = await factory.CreateDbContextAsync())
                {
                    await db.Database.EnsureCreatedAsync();
                    db.Users.Add(new User
                    {
                        Name = "Test Admin",
                        Email = "admin-test@una.local",
                        PasswordHash = PasswordHasher.Hash("Admin@2025"),
                        Role = UserRole.Administrator,
                        Position = "Admin",
                        IsActive = true,
                        CreatedAt = clock.UtcNow
                    });
                    await db.SaveChangesAsync();
                }

                await sp.GetRequiredService<AuthService>().LoginAsync("admin-test@una.local", "Admin@2025");
                var minBundle = (await sp.GetRequiredService<PredictiveAnalyticsService>().LoadDashboardBundleAsync()).Value!;
                Assert.Equal(ModelValidationStatuses.InsufficientData, minBundle.Forecast!.ValidationStatus);
                Assert.Single(minBundle.Recommendations);
                Assert.StartsWith("RULE-DEM-02", minBundle.Recommendations[0].TriggeredRule, StringComparison.Ordinal);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (File.Exists(emptyDbPath)) File.Delete(emptyDbPath); } catch { }
        }

        // 2. Seeded DB + pre-5b legacy "ValidatedOperational" artifact + 12+ months + all 4 metrics + 1/3/6 horizons + malformed CSVs
        await using var host = await TestHost.CreateAsync();
        await host.LoginAdminAsync();

        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            var rosa = await db.Users.SingleAsync(u => u.Email == DatabaseSeeder.RosaEmail);
            for (var m = 1; m <= 5; m++)
            {
                var reg = new DateTime(2024, m, 15);
                db.Clients.Add(new Client
                {
                    Pcn = $"0994-0000-000{m}-0002",
                    FirstName = $"Hist{m}",
                    MiddleName = "M",
                    LastName = $"Check{m}",
                    FullName = $"Hist{m} M Check{m}",
                    Age = 40,
                    Sex = "Male",
                    CivilStatus = "Married",
                    Address = "Talomo, Davao City, Davao del Sur, Region XI",
                    ContactNumber = "09171112233",
                    Sector = Lists.Sectors[0],
                    Concern = "Food assistance",
                    RegisteredDate = reg,
                    AssignedFocalPersonId = rosa.Id,
                    Status = CaseStatus.InProgress,
                    CreatedAt = reg
                });
            }

            // Inject pre-Phase-5b artifact saved with legacy ValidationStatus = "ValidatedOperational"
            var dummyPayload = JsonSerializer.Serialize(new RandomForestArtifactPayload
            {
                SchemaVersion = AnalyticsConstants.CurrentFeatureSchemaVersion,
                TargetVariable = nameof(ClassificationTarget.CasePriority),
                Seed = 42,
                NumTrees = 1,
                MaxDepth = 2,
                MinSamplesSplit = 2,
                ClassLabels = new List<string> { "Low", "High" },
                UnaSchema = new FittedFeatureSchema { AgeMedian = 35, FeatureNames = new List<string> { "Age" } },
                Trees = new List<DecisionTreeNode>
                {
                    new() { PredictedClassIndex = 0, ClassProbabilities = new[] { 0.85, 0.15 } }
                }
            });
            var checksum = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(dummyPayload)));
            db.MlModelArtifacts.Add(new MlModelArtifact
            {
                ModelKey = "rf-CasePriority-legacy",
                ModelName = "Legacy Demo Model",
                Algorithm = "RandomForestClassifier",
                TargetVariable = nameof(ClassificationTarget.CasePriority),
                FeatureSchemaVersion = AnalyticsConstants.CurrentFeatureSchemaVersion,
                ArtifactVersion = "0.9.0",
                DatasetSource = "UNA Historical CBSS Dataset",
                DatasetVersion = "legacy-demo",
                ValidationStatus = "ValidatedOperational",
                IsActive = true,
                TrainedAtUtc = host.Clock.UtcNow.AddDays(-60),
                TrainedByName = "Pre-5b Tester",
                TrainingRecordCount = 20,
                TestingRecordCount = 5,
                ArtifactChecksum = checksum,
                SerializedPayloadJson = dummyPayload
            });
            await db.SaveChangesAsync();
        }

        // Advance clock to Jan 2026 so outdated warning + gap month trigger cleanly
        host.Clock.UtcNow = new DateTime(2026, 1, 15, 9, 0, 0, DateTimeKind.Utc);
        var analytics = host.Get<PredictiveAnalyticsService>();

        // Legacy "ValidatedOperational" artifact MUST display as Demonstration Only and NEVER qualify as operationally validated
        var bundleCheck = (await analytics.LoadDashboardBundleAsync(MonthlyDemandMetric.UniqueClientsServed, 3)).Value!;
        Assert.False(bundleCheck.OperationalStatus.HasValidatedPriorityModel);
        Assert.Equal(AnalyticsConstants.InsufficientValidatedDataMessage, bundleCheck.OperationalStatus.PriorityStatusMessage);
        var legacyRow = bundleCheck.ModelRegistry.Single(m => m.ModelKey == "rf-CasePriority-legacy");
        Assert.Equal(ModelValidationStatuses.DemonstrationOnly, legacyRow.ValidationStatus);

        var inferLegacy = await analytics.InferWithSavedArtifactAsync(legacyRow.Id, new SanitizedCaseObservation { Age = 40 });
        Assert.True(inferLegacy.Success, inferLegacy.Message);
        Assert.True(inferLegacy.Value.IsDemonstration);

        // Activating legacy artifact must also normalize its status rather than exposing ValidatedOperational
        var reactivateLegacy = await analytics.ActivateArtifactAsync(legacyRow.Id);
        Assert.True(reactivateLegacy.Success, reactivateLegacy.Message);
        var afterReload = (await analytics.LoadDashboardBundleAsync()).Value!;
        Assert.Equal(ModelValidationStatuses.DemonstrationOnly, afterReload.ModelRegistry.Single(m => m.Id == legacyRow.Id).ValidationStatus);
        Assert.False(afterReload.OperationalStatus.HasValidatedPriorityModel);

        // Exercise all 4 metrics x 3 horizons cleanly
        foreach (var metric in Enum.GetValues<MonthlyDemandMetric>())
        {
            foreach (var horizon in new[] { 1, 3, 6 })
            {
                var res = await analytics.LoadDashboardBundleAsync(metric, horizon);
                Assert.True(res.Success, res.Message);
                var fc = res.Value!.Forecast!;
                Assert.Equal(ModelValidationStatuses.DemonstrationOnly, fc.ValidationStatus);
                Assert.True(fc.IsHistoricalDataOutdated);
                Assert.True(fc.MissingGapMonthsCount > 0);
                Assert.Equal(horizon, fc.Points.Count(p => p.IsForecast));
                Assert.False(string.IsNullOrWhiteSpace(fc.HistoricalCoverageRange));
            }
        }

        // Malformed CSVs (unclosed quotes, jagged column counts, missing target) handled cleanly without crashes
        var unclosedQuoteCsv = "A,B,Priority\n1,\"unclosed,High\n2,ok,Low\n";
        var unclosedRes = await analytics.RunExternalBenchmarkAsync(
            new ExternalBenchmarkRequest { DatasetTitle = "Bad1", TargetColumn = "Priority" }, unclosedQuoteCsv);
        Assert.True(unclosedRes.Success);
        Assert.False(unclosedRes.Value!.DatasetAvailable);
        Assert.Contains("Malformed", unclosedRes.Value.StatusMessage, StringComparison.OrdinalIgnoreCase);

        var jaggedCsv = "A,B,Priority\n1,High\n2,Low\n";
        var jaggedRes = await analytics.RunExternalBenchmarkAsync(
            new ExternalBenchmarkRequest { DatasetTitle = "Bad2", TargetColumn = "Priority" }, jaggedCsv);
        Assert.True(jaggedRes.Success);
        Assert.False(jaggedRes.Value!.DatasetAvailable);
        Assert.Contains("Malformed", jaggedRes.Value.StatusMessage, StringComparison.OrdinalIgnoreCase);

        // Independent Dashboard Count Reconciliation (Admin & Focal)
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            var adminDash = (await host.Dashboards.GetAdminAsync()).Value!;
            var allClients = await db.Clients.AsNoTracking().ToListAsync();
            Assert.Equal(allClients.Count, adminDash.TotalClients);
            Assert.Equal(allClients.Count(c => c.Status.IsActive()), adminDash.ActiveCases);
            Assert.Equal(allClients.Count(c => c.Status == CaseStatus.PendingDocuments), adminDash.PendingDocuments);
            Assert.Equal(allClients.Count(c => c.Status == CaseStatus.Confirmed || c.Status == CaseStatus.Closed), adminDash.CompletedCases);

            await host.LoginRosaAsync();
            var rosa = await db.Users.SingleAsync(u => u.Email == DatabaseSeeder.RosaEmail);
            var focalDash = (await host.Dashboards.GetFocalAsync()).Value!;
            var directCount = allClients.Count(c => c.AssignedFocalPersonId == rosa.Id);
            var sectorAdditional = allClients.Count(c => c.AssignedFocalPersonId != rosa.Id && c.Sector == rosa.Sector);
            Assert.Equal(directCount, focalDash.DirectlyAssignedClients);
            Assert.Equal(sectorAdditional, focalDash.AdditionalSectorClients);
            Assert.Equal(directCount + sectorAdditional, focalDash.TotalClients);
        }
    }

    [Fact]
    public async Task EndToEndSixStepIntake_PcnDuplicatesDocsIncomeCalcDoubleSubmitAndReview()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        // 1. Register self-applicant -> auto-generates leading-zero PCN; reject manual override & duplicates
        var regReq = SampleRegistration("", "Clarissa Mae", "Villareal", Lists.Sectors[0], host.Clock.Today);
        var regRes = await host.Clients.RegisterAsync(regReq);
        Assert.True(regRes.Success, regRes.Message);
        var cid = regRes.Value!;
        var expectedPcn = PcnRules.Generate(host.Clock.Today, cid);

        var dupName = SampleRegistration("", "Clarissa Mae", "Villareal", Lists.Sectors[0], host.Clock.Today);
        Assert.Equal(ErrorCode.Conflict, (await host.Clients.RegisterAsync(dupName)).Code);

        var manualPcnAttempt = SampleRegistration("", "Other", "Person", Lists.Sectors[0], host.Clock.Today);
        manualPcnAttempt.Pcn = "0007-1122-3344-5566";
        Assert.Equal(ErrorCode.Validation, (await host.Clients.RegisterAsync(manualPcnAttempt)).Code);

        // 2. Document checklist complete -> uncheck one -> ReadyForIntake displays PendingDocuments & blocks submit -> restore
        await CompleteAllDocumentsAsync(host, cid);
        var docs = (await host.Documents.GetChecklistAsync(cid)).Value!;
        Assert.Equal(5, docs.Count);
        await host.Documents.SetCompleteAsync(cid, docs[0].Id, false);
        var detailUnchecked = (await host.Clients.GetAsync(cid)).Value!;
        Assert.Equal(CaseStatus.PendingDocuments, detailUnchecked.EffectiveStatus);
        Assert.False(host.Get<IntakeOfficeConfig>().HasConfirmedSectorDocuments(Lists.Sectors[0]));

        var draft = (await host.Intakes.GetAsync(cid)).Value!;
        Assert.Equal(expectedPcn, draft.Information.Pcn);
        Assert.StartsWith("INT-", draft.IntakeCode);
        Assert.Equal("", draft.Visit.QueueNumber);
        Assert.True(draft.Beneficiary.SameAsClient);

        // Wages 42,000 + Transfers 6,000 = 48,000; request 8,000 distinct from 5,000 entry; partial & empty family rows on SaveDraft
        var wagesRow = draft.SixMonthIncomes.First(s => s.Category.Contains("Salaries", StringComparison.OrdinalIgnoreCase) || s.Order == 1);
        var transferRow = draft.SixMonthIncomes.First(s => s.Category.Contains("Transfer", StringComparison.OrdinalIgnoreCase) || s.Category.Contains("Remittance", StringComparison.OrdinalIgnoreCase) || s.Order == 5);
        wagesRow.IsSelected = true; wagesRow.Amount = 42000m;
        transferRow.IsSelected = true; transferRow.Amount = 6000m;

        draft.FamilyMembers.Add(new FamilyMember { Name = "Mateo Villareal", Relationship = "", Age = 14 }); // incomplete draft row
        draft.FamilyMembers.Add(new FamilyMember { Name = "", Relationship = "", Occupation = "" }); // completely empty row
        draft.AssistanceEntries.Add(new AssistanceEntry { SortOrder = 0, Purpose = "Hospital medicine", Amount = 5000m, FundSource = "AICS" });
        FillSixStepValid(draft, "Rosa Mae Santos", isMedical: true, requestedAmount: 8000m);

        var saveDraft = await host.Intakes.SaveVisitAsync(draft, submitForReview: false);
        Assert.True(saveDraft.Success, saveDraft.Message);
        Assert.Equal(48000m, IntakeCalculations.SixMonthTotal(saveDraft.Value!.SixMonthIncomes));
        Assert.Single(saveDraft.Value.FamilyMembers); // partial preserved on draft, completely empty cleaned!

        // Blocked submission while 4/5 documents completed
        var blockedDocSubmit = await host.Intakes.SaveVisitAsync(saveDraft.Value, submitForReview: true);
        Assert.False(blockedDocSubmit.Success);

        // Restore 5th document & fix incomplete family row & blank vs zero check -> submit twice rapidly -> exactly ONE submission succeeds!
        await host.Documents.SetCompleteAsync(cid, docs[0].Id, true);
        saveDraft.Value.FamilyMembers[0].Relationship = "Son";
        saveDraft.Value.Information.MonthlyIncome = 0m;
        saveDraft.Value.Budget.SavingsAmount = null;

        // Clear diagnosis first to verify Medical requires diagnosis
        saveDraft.Value.Purpose.Diagnosis = "";
        Assert.False((await host.Intakes.SaveVisitAsync(saveDraft.Value, submitForReview: true)).Success);
        saveDraft.Value.Purpose.Diagnosis = "Acute dengue fever";

        // Rapid concurrent double submit
        var cloneSubmit = (await host.Intakes.GetVisitAsync(saveDraft.Value.Id)).Value!;
        cloneSubmit.FamilyMembers[0].Relationship = "Son";
        cloneSubmit.Information.MonthlyIncome = 0m;
        cloneSubmit.Budget.SavingsAmount = null;
        cloneSubmit.Purpose.Diagnosis = "Acute dengue fever";

        var t1 = host.Intakes.SaveVisitAsync(saveDraft.Value, submitForReview: true);
        var t2 = host.Intakes.SaveVisitAsync(cloneSubmit, submitForReview: true);
        var both = await Task.WhenAll(t1, t2);
        Assert.Single(both, r => r.Success);
        Assert.Single(both, r => !r.Success);

        var submitted = both.Single(r => r.Success).Value!;
        Assert.Equal(48000m, IntakeCalculations.SixMonthTotal(submitted.SixMonthIncomes));
        Assert.Equal(8000m, submitted.Purpose.AmountNeeded);
        Assert.Equal(5000m, submitted.AssistanceEntries.Single().Amount);
        Assert.Equal(0m, submitted.Information.MonthlyIncome);
        Assert.Null(submitted.Budget.SavingsAmount);
        Assert.Null(submitted.ReviewedAt);
        // Case remains ReadyForIntake with no disbursement created on submission
        var postSubClient = (await host.Clients.GetAsync(cid)).Value!;
        Assert.Equal(CaseStatus.ReadyForIntake, postSubClient.Status);

        // Focal self-review blocked + Admin self-review blocked if EncodedByUserId matches reviewer Id
        Assert.Equal(ErrorCode.Forbidden, (await host.Intakes.SignOffReviewAsync(submitted.Id, "SELF")).Code);

        await host.LoginAdminAsync();
        string adminId = host.Session.CurrentUser!.Id;
        string originalEncoderId;
        await using (var dbSelf = await host.DbFactory.CreateDbContextAsync())
        {
            var row = await dbSelf.IntakeForms.FirstAsync(i => i.Id == submitted.Id);
            originalEncoderId = row.EncodedByUserId ?? "";
            row.EncodedByUserId = adminId;
            await dbSelf.SaveChangesAsync();
        }
        var adminSelfReview = await host.Intakes.SignOffReviewAsync(submitted.Id, "SELF-ADMIN");
        Assert.False(adminSelfReview.Success);
        Assert.Equal(ErrorCode.Forbidden, adminSelfReview.Code);
        await using (var dbRestore = await host.DbFactory.CreateDbContextAsync())
        {
            var row = await dbRestore.IntakeForms.FirstAsync(i => i.Id == submitted.Id);
            row.EncodedByUserId = originalEncoderId;
            await dbRestore.SaveChangesAsync();
        }

        // Admin sign-off succeeds, masks client & family names, submitted record remains read-only
        var adminView = (await host.Intakes.GetVisitAsync(submitted.Id)).Value!;
        Assert.Contains("•", adminView.FamilyMembers[0].Name);
        var signed = await host.Intakes.SignOffReviewAsync(submitted.Id, "GIS-SIGNED-001");
        Assert.True(signed.Success, signed.Message);
        Assert.Equal(IntakeWorkflowStatus.Reviewed, signed.Value!.Status);
        Assert.NotNull(signed.Value.ReviewedAt);

        await host.LoginRosaAsync();
        var editReviewed = await host.Intakes.SaveVisitAsync(submitted, submitForReview: true);
        Assert.False(editReviewed.Success);
        Assert.Equal(ErrorCode.InvalidState, editReviewed.Code);

        // 3. Unknown DOB + reported age + Representative + Separate Beneficiary + Funeral & Referral-only validation
        var unkDobReg = SampleRegistration("0008-1122-3344-9900", "Simeon", "Palma", Lists.Sectors[0], host.Clock.Today);
        unkDobReg.DateOfBirth = null;
        unkDobReg.BirthdateUnknown = true;
        unkDobReg.Age = 72;
        unkDobReg.Representative = new RepresentativeInfo
        {
            FirstName = "Nadia",
            LastName = "Palma",
            ContactNumber = "09176667788",
            Relationship = "Daughter"
        };
        var repCid = (await host.Clients.RegisterAsync(unkDobReg)).Value!;
        await CompleteAllDocumentsAsync(host, repCid);
        var repIntake = (await host.Intakes.GetAsync(repCid)).Value!;
        Assert.False(repIntake.Beneficiary.SameAsClient);
        Assert.True(repIntake.Beneficiary.BirthdateUnknown);
        Assert.Equal(72, repIntake.Beneficiary.ReportedAge);
        Assert.Contains("Nadia", repIntake.Information.FirstName);
        Assert.Equal("Simeon", repIntake.Beneficiary.FirstName);

        // Complete representative's visit-specific demographics cleanly
        repIntake.Information.FirstName = "Nadia";
        repIntake.Information.LastName = "Palma";
        repIntake.Information.Sex = "Female";
        repIntake.Information.CivilStatus = "Single";
        repIntake.Information.DateOfBirth = new DateTime(1992, 3, 10);
        repIntake.Information.CompleteAddress = "10 Mabini St, Poblacion, Davao City, Davao del Sur, Region XI";
        repIntake.Beneficiary.RelationshipToRepresentative = "Father";
        Assert.Equal("Nadia Palma", IntakeService.ConfirmedSignerPrintedName(repIntake.Information));

        // Funeral validation requires CauseOfDeath; Referral-only requires no AmountNeeded
        FillSixStepValid(repIntake, "Rosa Mae Santos", isFuneral: true);
        repIntake.Purpose.CauseOfDeath = "";
        Assert.False((await host.Intakes.SaveVisitAsync(repIntake, submitForReview: true)).Success);

        FillSixStepValid(repIntake, "Rosa Mae Santos", isFuneral: false, referralOnly: true);
        var repSubmit = await host.Intakes.SaveVisitAsync(repIntake, submitForReview: true);
        Assert.True(repSubmit.Success, repSubmit.Message);
    }

    [Fact]
    public async Task ReturningVisits_ChronologicalReferrals_ClosedProtection_AndDirectAssistanceDisabled()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        var cid = (await host.Clients.RegisterAsync(
            SampleRegistration("0012-9988-7766-5544", "Leandro", "Bautista", Lists.Sectors[0], host.Clock.Today))).Value!;
        await CompleteAllDocumentsAsync(host, cid);

        var v1 = (await host.Intakes.GetAsync(cid)).Value!;
        FillSixStepValid(v1, "Rosa Mae Santos", referralOnly: true);
        v1 = (await host.Intakes.SaveVisitAsync(v1, submitForReview: true)).Value!;

        // Step 6 OnwardReferral prefills Create Referral with ZERO formal referrals before submission
        var beforeFormal = (await host.Clients.GetAsync(cid)).Value!;
        Assert.Empty(beforeFormal.Referrals);
        var prefill1 = (await host.Referrals.GetPrefillAsync(cid, v1.Id)).Value!;
        Assert.Equal("SPMC Malasakit Center", prefill1.ReceivingOffice);
        Assert.Equal(v1.IntakeCode, prefill1.EligibleVisits.Single().IntakeCode);

        // Direct in-house advance without referral must fail while AllowDirectAssistanceWithoutReferral is false
        Assert.False(host.Get<IntakeOfficeConfig>().AllowDirectAssistanceWithoutReferral);
        Assert.Equal(ErrorCode.InvalidState, (await host.Cases.AdvanceAsync(cid, CaseStatus.InProgress)).Code);

        // Rapid double referral creation on Visit 1 -> strictly ONE referral saved
        var r1a = host.Referrals.CreateForVisitAsync(cid, prefill1.ReceivingOffice, host.Clock.Today, prefill1.Notes, v1.Id);
        var r1b = host.Referrals.CreateForVisitAsync(cid, prefill1.ReceivingOffice, host.Clock.Today, prefill1.Notes, v1.Id);
        var rBoth = await Task.WhenAll(r1a, r1b);
        Assert.Single(rBoth, r => r.Success);
        Assert.Single(rBoth, r => !r.Success);

        await host.Cases.AdvanceAsync(cid, CaseStatus.InProgress);

        // Visit 2
        host.Clock.UtcNow = host.Clock.UtcNow.AddDays(1);
        var v2 = (await host.Intakes.StartNewVisitForReturningClientAsync(cid)).Value!;
        Assert.NotEqual(v1.IntakeCode, v2.IntakeCode);
        FillSixStepValid(v2, "Rosa Mae Santos", referralOnly: true);
        v2.Plan.ReferredToOffice = "CSWDO Davao";
        v2 = (await host.Intakes.SaveVisitAsync(v2, submitForReview: true)).Value!;
        var ref2 = await host.Referrals.CreateForVisitAsync(cid, "CSWDO Davao", host.Clock.Today, "Follow-up visit 2 referral", v2.Id);
        Assert.True(ref2.Success, ref2.Message);

        // Visit 3: 2 chronological referrals & 0 prior aid entries when no aid received; Visit 1 untouched
        host.Clock.UtcNow = host.Clock.UtcNow.AddDays(1);
        var v3 = (await host.Intakes.StartNewVisitForReturningClientAsync(cid)).Value!;
        Assert.Equal(2, v3.HistoricalReferrals.Count);
        Assert.True(v3.HistoricalReferrals[0].ReferralDate <= v3.HistoricalReferrals[1].ReferralDate);
        Assert.Empty(v3.PreviousAidEntries);

        var v1Reload = (await host.Intakes.GetVisitAsync(v1.Id)).Value!;
        Assert.Equal("SPMC Malasakit Center", v1Reload.Plan.ReferredToOffice);

        // Confirm & Close -> closed case blocks notes, referral, returning visit
        await host.Cases.AdvanceAsync(cid, CaseStatus.Confirmed);
        await host.Cases.CloseAsync(cid);
        Assert.Equal(ErrorCode.InvalidState, (await host.Clients.UpdateCaseNotesAsync(cid, "Mutate")).Code);
        Assert.Equal(ErrorCode.InvalidState, (await host.Intakes.StartNewVisitForReturningClientAsync(cid)).Code);
        Assert.Equal(ErrorCode.InvalidState, (await host.Referrals.CreateForVisitAsync(cid, "Late Office", host.Clock.Today, "Late")).Code);
    }

    [Fact]
    public async Task ReportingReconciliation_SharedClientDraftRefreshSnapshotOverlap_AndRealExports()
    {
        await using var host = await TestHost.CreateAsync();

        // Controlled client owned by Maria in Rosa's sector, closed in October 2025 with 2 submitted visits
        string sharedClientId;
        string longRemark = new string('X', 260) + " EndOfRemarkMarker";
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            var maria = await db.Users.SingleAsync(u => u.Email == "m.villanueva@una.dswd.gov.ph");
            var rosa = await db.Users.SingleAsync(u => u.Email == DatabaseSeeder.RosaEmail);
            await host.LoginFocalAsync(maria.Email);

            var reg = SampleRegistration("0015-2233-4455-6677", "Danica", "Escobar", rosa.Sector!, host.Clock.Today);
            sharedClientId = (await host.Clients.RegisterAsync(reg)).Value!;
            await CompleteAllDocumentsAsync(host, sharedClientId);

            var v1 = (await host.Intakes.GetAsync(sharedClientId)).Value!;
            FillSixStepValid(v1, maria.Name);
            await host.Intakes.SaveVisitAsync(v1, submitForReview: true);

            var v2 = (await host.Intakes.StartNewVisitForReturningClientAsync(sharedClientId)).Value!;
            FillSixStepValid(v2, maria.Name);
            await host.Intakes.SaveVisitAsync(v2, submitForReview: true);

            await host.Referrals.CreateForVisitAsync(sharedClientId, "SPMC Malasakit Center", host.Clock.Today, "Ref", v1.Id);
            await host.Cases.AdvanceAsync(sharedClientId, CaseStatus.InProgress);
            await host.Clients.UpdateServiceHoursAsync(sharedClientId, 2.0);
            await host.Cases.AdvanceAsync(sharedClientId, CaseStatus.Confirmed);
        }

        // Draft saved at Confirmed / 2.0h with long manual remark
        await host.Reports.SaveClientRemarksAsync("October 2025", sharedClientId, longRemark);
        await host.Reports.SaveDraftAsync("October 2025", "Overall October remarks preserved.");

        // Update case to 6.5h and Closed -> draft refreshes live fields and preserves manual remarks
        await host.Clients.UpdateServiceHoursAsync(sharedClientId, 6.5);
        await host.Cases.CloseAsync(sharedClientId);

        var octView = (await host.Reports.GetReportAsync("October 2025")).Value!;
        var octEntry = octView.Entries.Single(e => e.ClientId == sharedClientId);
        Assert.Equal(6.5, octEntry.ServiceHours);
        Assert.Equal(CaseStatus.Closed, octEntry.Status);
        Assert.Equal(longRemark, octEntry.Remarks);

        // Verify Rosa does NOT claim ownership of Maria's client in Rosa's report
        await host.LoginRosaAsync();
        var rosaOct = (await host.Reports.GetReportAsync("October 2025")).Value!;
        Assert.DoesNotContain(rosaOct.Entries, e => e.ClientId == sharedClientId);

        // Submit and Admin-approve Maria's October 2025 report -> approved snapshot becomes immutable
        await host.LoginFocalAsync("m.villanueva@una.dswd.gov.ph");
        var subMaria = await host.Reports.SubmitAsync("October 2025", "Submitted October 2025 final.");
        Assert.True(subMaria.Success, subMaria.Message);

        // Focal exports preserve long remarks without truncation and MM/dd/yyyy date format
        var fXl = (await host.Exports.ExportFocalReportExcelAsync("October 2025")).Value!;
        var fPdf = (await host.Exports.ExportFocalReportPdfAsync("October 2025")).Value!;
        using (var wb = new XLWorkbook(new MemoryStream(fXl.Content)))
        {
            var ws = wb.Worksheet("Clients Served");
            var row = Enumerable.Range(2, ws.LastRowUsed()!.RowNumber() - 1)
                .First(r => ws.Cell(r, 1).GetString() == "Danica Reyes Escobar" || ws.Cell(r, 1).GetString().Contains("Danica"));
            Assert.StartsWith("0011-", ws.Cell(row, 2).GetString());
            Assert.Equal("MM/dd/yyyy", ws.Cell(row, 6).Style.DateFormat.Format.ToLowerInvariant().Replace("mm", "MM"));
            Assert.Equal(longRemark, ws.Cell(row, 8).GetString());
        }
        using (var pdf = PdfDocument.Open(fPdf.Content))
        {
            var fullPdf = string.Join("\n", pdf.GetPages().Select(p => p.Text));
            Assert.Contains("EndOfRemarkMarker", fullPdf);
            Assert.Contains("Danica", fullPdf);
        }

        // Admin approves report and verifies consolidated uniqueness (1 unique client) + export masking
        await host.LoginAdminAsync();
        var consOct = (await host.Reports.GetConsolidatedAsync(new ConsolidatedQuery { Period = "October 2025" })).Value!;
        var mariaReport = consOct.Rows.Items.Single(r => r.FocalPersonName.Contains("Villanueva"));
        Assert.True((await host.Reports.ApproveAsync(mariaReport.Id)).Success);

        // Mutating remarks / hours after Admin approval cannot alter snapshot
        await host.LoginFocalAsync("m.villanueva@una.dswd.gov.ph");
        Assert.False((await host.Reports.SaveDraftAsync("October 2025", "Overwrite attempt")).Success);

        await host.LoginAdminAsync();
        var adminXl = (await host.Exports.ExportConsolidatedExcelAsync(new ConsolidatedQuery { Period = "October 2025" })).Value!;
        var adminPdf = (await host.Exports.ExportConsolidatedPdfAsync(new ConsolidatedQuery { Period = "October 2025" })).Value!;
        using (var awb = new XLWorkbook(new MemoryStream(adminXl.Content)))
        {
            var allText = string.Join("\n", awb.Worksheets.SelectMany(ws => ws.CellsUsed().Select(c => c.GetString())));
            Assert.DoesNotContain("Danica", allText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Escobar", allText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("•", allText);
            Assert.Contains("EndOfRemarkMarker", allText);
        }
        using (var apdf = PdfDocument.Open(adminPdf.Content))
        {
            var allPdf = string.Join("\n", apdf.GetPages().Select(p => p.Text));
            Assert.DoesNotContain("Danica", allPdf, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Escobar", allPdf, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("•", allPdf);
        }
    }

    [Fact]
    public async Task PaginationBoundaries_FailedTransactionRollback_AndAuditIntegrity()
    {
        // 1. Pagination 0, 1, 12, 13, 25 rows + beyond page 1 + combined filters + clamp
        foreach (var count in new[] { 0, 1, 12, 13, 25 })
        {
            var items = Enumerable.Range(1, count).ToList();
            var p1 = Paging.Page(items, 1, Paging.ManagementPageSize);
            Assert.Equal(Math.Min(count, 12), p1.Items.Count);
            var expectedPages = Math.Max(1, (int)Math.Ceiling(count / 12.0));
            Assert.Equal(expectedPages, p1.Info.TotalPages);
            var last = Paging.Page(items, expectedPages + 5, Paging.ManagementPageSize);
            Assert.Equal(expectedPages, last.Info.Page);
        }

        await using var host = await TestHost.CreateAsync();
        await host.LoginAdminAsync();

        // Beyond page 1 & combined filtering
        var page2 = (await host.Clients.ListAsync(new ClientQuery { Page = 2, PageSize = Paging.ManagementPageSize })).Value!;
        Assert.Equal(2, page2.Info.Page);
        Assert.Equal(12, page2.Items.Count);
        var combined = (await host.Clients.ListAsync(new ClientQuery
        {
            Sector = Lists.Sectors[0],
            Status = CaseStatus.InProgress,
            Page = 1,
            PageSize = Paging.ManagementPageSize
        })).Value!;
        Assert.All(combined.Items, c =>
        {
            Assert.Equal(Lists.Sectors[0], c.Sector);
            Assert.Equal(CaseStatus.InProgress, c.Status);
        });

        // 2. Failed/interrupted SQLite write rolls back completely (zero partial rows left behind)
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            var countBefore = await db.Clients.CountAsync();
            await using var tx = await db.Database.BeginTransactionAsync();
            db.Clients.Add(new Client
            {
                Pcn = "0099-0000-0000-9999",
                FirstName = "Rollback",
                LastName = "Target",
                FullName = "Rollback Target",
                Age = 30,
                Sex = "Male",
                CivilStatus = "Single",
                Address = "Davao City",
                ContactNumber = "09170001122",
                Sector = Lists.Sectors[0],
                Concern = "Medical",
                RegisteredDate = host.Clock.Today,
                AssignedFocalPersonId = "U999999", // invalid FK triggers constraint rollback on commit/SaveChanges
                CreatedAt = host.Clock.UtcNow
            });
            await Assert.ThrowsAnyAsync<Exception>(() => db.SaveChangesAsync());
            await tx.RollbackAsync();

            await using var verifyDb = await host.DbFactory.CreateDbContextAsync();
            Assert.Equal(countBefore, await verifyDb.Clients.CountAsync());

            // SQLite integrity check clean & PII-free audit descriptions verified
            await verifyDb.Database.OpenConnectionAsync();
            await using var cmd = verifyDb.Database.GetDbConnection().CreateCommand();
            cmd.CommandText = "PRAGMA integrity_check;";
            Assert.Equal("ok", Convert.ToString(await cmd.ExecuteScalarAsync()));
            cmd.CommandText = "PRAGMA foreign_key_check;";
            Assert.Null(await cmd.ExecuteScalarAsync());

            var rawAuditLeaks = await verifyDb.AuditEntries.AsNoTracking()
                .Where(a => a.Description.Contains("Soledad Martinez"))
                .CountAsync();
            Assert.Equal(0, rawAuditLeaks);
        }
    }
}
