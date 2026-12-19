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

/// <summary>
/// Phase 7 end-to-end demonstration rehearsal covering restart/resume draft persistence,
/// Section 3 workflows, auto-generated immutable PCN & IntakeCode, masked review, referrals,
/// shared-sector reporting &amp; exports, and non-operational ML boundaries.
/// </summary>
public class Phase7RehearsalAndReadinessTests
{
    private sealed class ReopenableHost : IAsyncDisposable
    {
        private readonly string _dbPath;
        private readonly string _mlDir;
        private readonly FakeClock _clock;
        private ServiceProvider _provider;

        public ReopenableHost(string dbPath, string mlDir, FakeClock clock)
        {
            _dbPath = dbPath;
            _mlDir = mlDir;
            _clock = clock;
            _provider = BuildProvider();
        }

        private ServiceProvider BuildProvider()
        {
            var services = new ServiceCollection();
            services.AddUnaCore(_dbPath, _mlDir);
            services.AddSingleton<IClock>(_clock);
            return services.BuildServiceProvider();
        }

        public async Task InitializeAndSeedAsync()
        {
            await DatabaseSeeder.InitializeAsync(_provider.GetRequiredService<IDbContextFactory<UnaDbContext>>());
        }

        public async Task SimulateAppRestartAsync()
        {
            await _provider.DisposeAsync();
            SqliteConnection.ClearAllPools();
            _provider = BuildProvider();
        }

        public T Get<T>() where T : notnull => _provider.GetRequiredService<T>();
        public AuthService Auth => Get<AuthService>();
        public ISessionContext Session => Get<ISessionContext>();
        public ClientService Clients => Get<ClientService>();
        public DocumentService Documents => Get<DocumentService>();
        public IntakeService Intakes => Get<IntakeService>();
        public ReferralService Referrals => Get<ReferralService>();
        public CaseService Cases => Get<CaseService>();
        public ReportService Reports => Get<ReportService>();
        public ExportService Exports => Get<ExportService>();
        public DashboardService Dashboards => Get<DashboardService>();
        public PredictiveAnalyticsService Analytics => Get<PredictiveAnalyticsService>();
        public AuditService Audit => Get<AuditService>();
        public IDbContextFactory<UnaDbContext> Factory => Get<IDbContextFactory<UnaDbContext>>();

        public async ValueTask DisposeAsync()
        {
            await _provider.DisposeAsync();
            SqliteConnection.ClearAllPools();
            try { if (File.Exists(_dbPath)) File.Delete(_dbPath); } catch { }
            try { if (Directory.Exists(_mlDir)) Directory.Delete(_mlDir, recursive: true); } catch { }
        }
    }

    private static async Task CompleteChecklistAsync(ReopenableHost host, string clientId)
    {
        var docs = (await host.Documents.GetChecklistAsync(clientId)).Value!;
        foreach (var d in docs)
        {
            var res = await host.Documents.SetCompleteAsync(clientId, d.Id, true);
            Assert.True(res.Success, res.Message);
        }
    }

    [Fact]
    public async Task Phase7_FullDemonstrationRehearsal_RestartResumeWorkflowExportsAndAnalyticsIsolation()
    {
        var runRoot = Path.Combine(Path.GetTempPath(), $"una-p7-rehearsal-{Guid.NewGuid():N}");
        Directory.CreateDirectory(runRoot);
        var dbPath = Path.Combine(runRoot, "demo-rehearsal.db");
        var mlDir = Path.Combine(runRoot, "ml-artifacts");
        var clock = new FakeClock { UtcNow = new DateTime(2025, 10, 5, 9, 0, 0, DateTimeKind.Utc) };

        await using var host = new ReopenableHost(dbPath, mlDir, clock);
        await host.InitializeAndSeedAsync();

        try
        {
            // 1. Focal Person registers fictional self-applicant -> leading-zero PCN & IntakeCode auto-generated & immutable
            Assert.True((await host.Auth.LoginAsync(DatabaseSeeder.RosaEmail, DatabaseSeeder.FocalPassword)).Success);
            var selfReg = new RegisterClientRequest
            {
                FirstName = "Amara",
                MiddleName = "Castro",
                LastName = "Magsaysay",
                DateOfBirth = new DateTime(1991, 4, 18),
                Sex = "Female",
                CivilStatus = "Single",
                HouseNumberStreet = "12 Roxas Ave",
                Barangay = "Poblacion",
                CityMunicipality = "Davao City",
                ProvinceDistrict = "Davao del Sur",
                Region = "Region XI",
                ContactNumber = "09171239876",
                Sector = Lists.Sectors[0],
                Concern = "Medical assistance",
                RegisteredDate = clock.Today
            };
            var regRes = await host.Clients.RegisterAsync(selfReg);
            Assert.True(regRes.Success, regRes.Message);
            var selfClientId = regRes.Value!;
            var expectedPcn = PcnRules.Generate(clock.Today, selfClientId);
            Assert.StartsWith("0011-", expectedPcn);

            // Attempt re-registering same identity or manually overriding PCN -> blocked
            var manualOverride = new RegisterClientRequest
            {
                Pcn = expectedPcn.Replace("-", " ", StringComparison.Ordinal),
                FirstName = "Other",
                LastName = "Applicant",
                Age = 35,
                Sex = "Female",
                CivilStatus = "Single",
                Address = "Davao City",
                ContactNumber = "09179990001",
                Sector = Lists.Sectors[0],
                Concern = "Food assistance",
                RegisteredDate = clock.Today
            };
            Assert.Equal(ErrorCode.Validation, (await host.Clients.RegisterAsync(manualOverride)).Code);
            Assert.Single((await host.Intakes.SearchReturningClientsAsync(expectedPcn.Replace("-", "", StringComparison.Ordinal))).Value!);

            // Checklist remove + restore
            await CompleteChecklistAsync(host, selfClientId);
            var docs = (await host.Documents.GetChecklistAsync(selfClientId)).Value!;
            await host.Documents.SetCompleteAsync(selfClientId, docs[0].Id, false);
            Assert.Equal(CaseStatus.PendingDocuments, (await host.Clients.GetAsync(selfClientId)).Value!.EffectiveStatus);
            await host.Documents.SetCompleteAsync(selfClientId, docs[0].Id, true);
            Assert.Equal(CaseStatus.ReadyForIntake, (await host.Clients.GetAsync(selfClientId)).Value!.EffectiveStatus);

            // 2. Open Intake -> auto-populated, SameAsClient=true; add partial family row & Save Draft
            var draft1 = (await host.Intakes.GetAsync(selfClientId)).Value!;
            Assert.True(draft1.Beneficiary.SameAsClient);
            Assert.Equal(expectedPcn, draft1.Information.Pcn);
            Assert.StartsWith("INT-", draft1.IntakeCode);
            Assert.Equal("", draft1.Visit.QueueNumber);
            var assignedIntakeCode = draft1.IntakeCode;

            draft1.FamilyMembers.Add(new FamilyMember { Name = "Noel Magsaysay", Relationship = "", Age = 10 });
            Assert.True((await host.Intakes.SaveVisitAsync(draft1, submitForReview: false)).Success);

            // Close app completely & reopen the exact same SQLite folder -> resume draft
            await host.SimulateAppRestartAsync();
            Assert.Null(host.Session.CurrentUser);
            Assert.True((await host.Auth.LoginAsync(DatabaseSeeder.RosaEmail, DatabaseSeeder.FocalPassword)).Success);

            var resumed = (await host.Intakes.GetVisitAsync(draft1.Id)).Value!;
            Assert.Single(resumed.FamilyMembers);
            Assert.Equal("Noel Magsaysay", resumed.FamilyMembers[0].Name);
            Assert.Equal(expectedPcn, resumed.Information.Pcn);
            Assert.Equal(assignedIntakeCode, resumed.IntakeCode);

            // Complete remaining steps: PHP 42,000 wages + PHP 6,000 transfers = PHP 48,000; 8,000 request vs 5,000 entry; double submit -> 1 submission, no payout
            resumed.FamilyMembers[0].Relationship = "Son";
            resumed.Visit.Office = "Field Office XI";
            resumed.Visit.Program = "AICS";
            resumed.Visit.ServiceLocation = "Onsite";
            resumed.Visit.ModeOfVisit = "Walk-in";
            resumed.Information.HasPreviousDswdAssistance = false;
            resumed.Purpose.PurposeOfAssistance = "Medical assistance";
            resumed.Purpose.IsMedicalCase = true;
            resumed.Purpose.Diagnosis = "Post-surgical recovery";
            resumed.Purpose.AmountNeeded = 8000m;
            resumed.SixMonthIncomes[0].IsSelected = true;
            resumed.SixMonthIncomes[0].Amount = 42000m;
            resumed.SixMonthIncomes[4].IsSelected = true;
            resumed.SixMonthIncomes[4].Amount = 6000m;
            resumed.AssistanceEntries.Add(new AssistanceEntry { SortOrder = 0, Purpose = "Medicine support", Amount = 5000m, FundSource = "AICS" });
            resumed.Assessment.ProblemPresented = "Needs post-op medication.";
            resumed.Assessment.SocialWorkerAssessment = "Assessed eligible pending review.";
            resumed.Plan.OnwardReferral = true;
            resumed.Plan.ReferredToOffice = "SPMC Malasakit Center";
            resumed.Plan.ReferralNotes = "Endorsed for inpatient billing assistance.";
            resumed.Consent.ConsentAcknowledged = true;
            resumed.Consent.VerificationMethod = "Signature";
            resumed.Consent.InterviewerName = "Rosa Mae Santos";

            var copyForDoubleClick = (await host.Intakes.GetVisitAsync(resumed.Id)).Value!;
            copyForDoubleClick.FamilyMembers[0].Relationship = "Son";
            copyForDoubleClick.Information.HasPreviousDswdAssistance = false;
            copyForDoubleClick.Purpose.PurposeOfAssistance = "Medical assistance";
            copyForDoubleClick.Purpose.IsMedicalCase = true;
            copyForDoubleClick.Purpose.Diagnosis = "Post-surgical recovery";
            copyForDoubleClick.Purpose.AmountNeeded = 8000m;
            copyForDoubleClick.SixMonthIncomes[0].IsSelected = true; copyForDoubleClick.SixMonthIncomes[0].Amount = 42000m;
            copyForDoubleClick.SixMonthIncomes[4].IsSelected = true; copyForDoubleClick.SixMonthIncomes[4].Amount = 6000m;
            copyForDoubleClick.AssistanceEntries.Add(new AssistanceEntry { SortOrder = 0, Purpose = "Medicine support", Amount = 5000m, FundSource = "AICS" });
            copyForDoubleClick.Assessment.ProblemPresented = "Needs post-op medication.";
            copyForDoubleClick.Assessment.SocialWorkerAssessment = "Assessed eligible pending review.";
            copyForDoubleClick.Plan.OnwardReferral = true;
            copyForDoubleClick.Plan.ReferredToOffice = "SPMC Malasakit Center";
            copyForDoubleClick.Plan.ReferralNotes = "Endorsed for inpatient billing assistance.";
            copyForDoubleClick.Consent.ConsentAcknowledged = true;
            copyForDoubleClick.Consent.VerificationMethod = "Signature";
            copyForDoubleClick.Consent.InterviewerName = "Rosa Mae Santos";

            var submitPair = await Task.WhenAll(
                host.Intakes.SaveVisitAsync(resumed, submitForReview: true),
                host.Intakes.SaveVisitAsync(copyForDoubleClick, submitForReview: true));
            Assert.Single(submitPair, r => r.Success);
            Assert.Single(submitPair, r => !r.Success);

            var submitted = submitPair.Single(r => r.Success).Value!;
            Assert.Equal(48000m, IntakeCalculations.SixMonthTotal(submitted.SixMonthIncomes));
            Assert.Equal(8000m, submitted.Purpose.AmountNeeded);
            Assert.Equal(5000m, submitted.AssistanceEntries.Single().Amount);
            Assert.Null(submitted.ReviewedAt);
            Assert.Equal(CaseStatus.ReadyForIntake, (await host.Clients.GetAsync(selfClientId)).Value!.Status);

            // Second case with Representative + Separate Beneficiary preserves distinct identities cleanly
            var repCaseId = (await host.Clients.RegisterAsync(new RegisterClientRequest
            {
                FirstName = "Emilio",
                LastName = "Ramos",
                BirthdateUnknown = true,
                Age = 78,
                Sex = "Male",
                CivilStatus = "Widowed",
                Address = "10 Bonifacio St, Talomo, Davao City, Davao del Sur, Region XI",
                ContactNumber = "09174445511",
                Sector = Lists.Sectors[0],
                Concern = "Medical assistance",
                RegisteredDate = clock.Today,
                Representative = new RepresentativeInfo { FirstName = "Helena", LastName = "Ramos", Relationship = "Daughter", ContactNumber = "09174445512" }
            })).Value!;
            await CompleteChecklistAsync(host, repCaseId);
            var repIntake = (await host.Intakes.GetAsync(repCaseId)).Value!;
            Assert.False(repIntake.Beneficiary.SameAsClient);
            Assert.Contains("Helena", repIntake.Information.FirstName);
            Assert.Equal("Emilio", repIntake.Beneficiary.FirstName);

            // Focal self-review blocked; Admin masked review succeeds; back to Focal prefilled referral -> 1 referral; Visit 2 separates referrals from prior aid
            Assert.Equal(ErrorCode.Forbidden, (await host.Intakes.SignOffReviewAsync(submitted.Id, "SELF")).Code);
            await host.Auth.LogoutAsync();
            Assert.True((await host.Auth.LoginAsync(DatabaseSeeder.AdminEmail, DatabaseSeeder.AdminPassword)).Success);
            var adminQueue = (await host.Intakes.ListForAdminReviewAsync(new IntakeReviewQuery { Search = submitted.IntakeCode })).Value!;
            var adminRow = Assert.Single(adminQueue.Rows.Items);
            Assert.Contains("•", adminRow.MaskedClientName);
            Assert.True((await host.Intakes.SignOffReviewAsync(submitted.Id, "P7-DEMO-REV")).Success);

            await host.Auth.LogoutAsync();
            Assert.True((await host.Auth.LoginAsync(DatabaseSeeder.RosaEmail, DatabaseSeeder.FocalPassword)).Success);
            var prefill = (await host.Referrals.GetPrefillAsync(selfClientId, submitted.Id)).Value!;
            Assert.Equal("SPMC Malasakit Center", prefill.ReceivingOffice);
            Assert.Equal(submitted.Id, prefill.SelectedIntakeFormId);
            var createdRef = await host.Referrals.CreateForVisitAsync(selfClientId, prefill.ReceivingOffice, clock.Today, prefill.Notes, submitted.Id);
            Assert.True(createdRef.Success, createdRef.Message);

            await host.Cases.AdvanceAsync(selfClientId, CaseStatus.InProgress);
            var visit2 = (await host.Intakes.StartNewVisitForReturningClientAsync(selfClientId)).Value!;
            var histRef = Assert.Single(visit2.HistoricalReferrals);
            Assert.Equal("SPMC Malasakit Center", histRef.ReceivingOffice);
            var priorAid = Assert.Single(visit2.PreviousAidEntries);
            Assert.Contains("Medicine support", priorAid.Description);
            Assert.DoesNotContain("SPMC", priorAid.Description, StringComparison.OrdinalIgnoreCase);

            // Referral-only client (zero AssistanceEntries) shows formal referral cleanly with zero prior aid rows
            var refOnlyCid = (await host.Clients.RegisterAsync(new RegisterClientRequest
            {
                FirstName = "Dolores",
                LastName = "Gomez",
                DateOfBirth = new DateTime(1976, 3, 9),
                Sex = "Female",
                CivilStatus = "Widowed",
                Address = "San Pedro, Davao City, Davao del Sur, Region XI",
                ContactNumber = "09172228899",
                Sector = Lists.Sectors[0],
                Concern = "Medical assistance",
                RegisteredDate = clock.Today
            })).Value!;
            await CompleteChecklistAsync(host, refOnlyCid);
            var rv1 = (await host.Intakes.GetAsync(refOnlyCid)).Value!;
            rv1.Information.HasPreviousDswdAssistance = false;
            rv1.Purpose.PurposeOfAssistance = "Social service referral only";
            rv1.Purpose.IsMedicalCase = false;
            rv1.Purpose.Diagnosis = "";
            rv1.Purpose.ReferralService = true;
            rv1.Assessment.ProblemPresented = "Referral needed.";
            rv1.Assessment.SocialWorkerAssessment = "Verified.";
            rv1.Plan.OnwardReferral = true;
            rv1.Plan.ReferredToOffice = "CSWDO Davao";
            rv1.Plan.ReferralNotes = "Referral endorsement";
            rv1.Consent.ConsentAcknowledged = true;
            rv1.Consent.VerificationMethod = "Signature";
            rv1.Consent.InterviewerName = "Rosa Mae Santos";
            var rv1Save = await host.Intakes.SaveVisitAsync(rv1, submitForReview: true);
            Assert.True(rv1Save.Success, rv1Save.Message);
            var rv1Ref = await host.Referrals.CreateForVisitAsync(refOnlyCid, "CSWDO Davao", clock.Today, "Referral endorsement", rv1.Id);
            Assert.True(rv1Ref.Success, rv1Ref.Message);
            Assert.True((await host.Cases.AdvanceAsync(refOnlyCid, CaseStatus.InProgress)).Success);
            var rv2 = (await host.Intakes.StartNewVisitForReturningClientAsync(refOnlyCid)).Value!;
            Assert.Single(rv2.HistoricalReferrals);
            Assert.Empty(rv2.PreviousAidEntries);

            // Advance selfClientId to Closed and confirm closed record remains read-only
            await host.Cases.AdvanceAsync(selfClientId, CaseStatus.Confirmed);
            await host.Cases.CloseAsync(selfClientId);
            Assert.Equal(ErrorCode.InvalidState, (await host.Clients.UpdateCaseNotesAsync(selfClientId, "Tamper")).Code);
            Assert.Equal(ErrorCode.InvalidState, (await host.Intakes.StartNewVisitForReturningClientAsync(selfClientId)).Code);

            // Shared-sector client (owned by Maria in Rosa's sector), 2 eligible visits in Oct 2025 -> 1 unique client, 2 visits, separated monthly/quarterly exports
            await host.Auth.LogoutAsync();
            Assert.True((await host.Auth.LoginAsync("m.villanueva@una.dswd.gov.ph", DatabaseSeeder.FocalPassword)).Success);
            var sharedId = (await host.Clients.RegisterAsync(new RegisterClientRequest
            {
                FirstName = "Caridad",
                LastName = "Dizon",
                DateOfBirth = new DateTime(1982, 7, 1),
                Sex = "Female",
                CivilStatus = "Married",
                Address = "Agdao, Davao City, Davao del Sur, Region XI",
                ContactNumber = "09178889900",
                Sector = Lists.Sectors[0],
                Concern = "Food assistance",
                RegisteredDate = clock.Today
            })).Value!;
            await CompleteChecklistAsync(host, sharedId);
            for (var v = 0; v < 2; v++)
            {
                var vi = v == 0
                    ? (await host.Intakes.GetAsync(sharedId)).Value!
                    : (await host.Intakes.StartNewVisitForReturningClientAsync(sharedId)).Value!;
                vi.Information.HasPreviousDswdAssistance = false;
                vi.Purpose.PurposeOfAssistance = "Food assistance";
                vi.Assessment.ProblemPresented = $"Visit {v + 1} food crisis.";
                vi.Assessment.SocialWorkerAssessment = $"Visit {v + 1} verified.";
                vi.Consent.ConsentAcknowledged = true;
                vi.Consent.VerificationMethod = "Signature";
                vi.Consent.InterviewerName = "Maria Lourdes Villanueva";
                Assert.True((await host.Intakes.SaveVisitAsync(vi, submitForReview: true)).Success);
                if (v == 0)
                {
                    await host.Referrals.CreateForVisitAsync(sharedId, "CSWDO Davao", clock.Today, "Food aid", vi.Id);
                    await host.Cases.AdvanceAsync(sharedId, CaseStatus.InProgress);
                }
            }
            await host.Clients.UpdateServiceHoursAsync(sharedId, 4.5);
            await host.Cases.AdvanceAsync(sharedId, CaseStatus.Confirmed);
            await host.Cases.CloseAsync(sharedId);
            await host.Reports.SaveClientRemarksAsync("October 2025", sharedId, "Delivered both visit interventions.");
            Assert.True((await host.Reports.SubmitAsync("October 2025", "October shared-sector verified submission.")).Success);

            await host.Auth.LogoutAsync();
            Assert.True((await host.Auth.LoginAsync(DatabaseSeeder.AdminEmail, DatabaseSeeder.AdminPassword)).Success);
            var consOct = (await host.Reports.GetConsolidatedAsync(new ConsolidatedQuery { Period = "October 2025" })).Value!;
            Assert.Equal(1, consOct.Totals.TotalClients);
            Assert.Equal(2, consOct.Totals.TotalVisits);

            var consDefault = (await host.Reports.GetConsolidatedAsync(new ConsolidatedQuery())).Value!;
            Assert.True(consDefault.Totals.HasMonthlyAndQuarterlyOverlap);

            // Decision Support stays Demonstration Only, Priority unavailable, zero mutations, Audit summary matches DB
            await using var checkDb = await host.Factory.CreateDbContextAsync();
            var clientStatusesBefore = await checkDb.Clients.AsNoTracking().Select(c => new { c.Id, c.Status, c.AssignedFocalPersonId }).ToListAsync();
            var bundle = (await host.Analytics.LoadDashboardBundleAsync(MonthlyDemandMetric.UniqueClientsServed, 3)).Value!;
            Assert.False(bundle.OperationalStatus.HasValidatedPriorityModel);
            Assert.Equal(ModelValidationStatuses.DemonstrationOnly, bundle.Forecast!.ValidationStatus);
            Assert.All(bundle.Recommendations, r => Assert.Contains("Advisory", r.SuggestedOperationalAction, StringComparison.OrdinalIgnoreCase));
            var clientStatusesAfter = await checkDb.Clients.AsNoTracking().Select(c => new { c.Id, c.Status, c.AssignedFocalPersonId }).ToListAsync();
            Assert.Equal(clientStatusesBefore, clientStatusesAfter);

            var auditStats = (await host.Audit.GetSummaryStatsAsync()).Value!;
            Assert.Equal(await checkDb.AuditEntries.CountAsync(), auditStats.TotalEvents);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(runRoot)) Directory.Delete(runRoot, recursive: true); } catch { }
        }
    }
}
