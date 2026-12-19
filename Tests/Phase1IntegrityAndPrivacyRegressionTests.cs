using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using UglyToad.PdfPig;
using UNAFinal.Core.Common;
using UNAFinal.Core.Data;
using UNAFinal.Core.Domain;
using UNAFinal.Core.Services;

namespace UNAFinal.Tests;

public class Phase1IntegrityAndPrivacyRegressionTests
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

    private static void PopulateValidSixStep(IntakeForm d, string interviewer, bool medical = false)
    {
        d.Visit.Office = "Field Office XI";
        d.Visit.Program = "AICS";
        d.Visit.ServiceLocation = "Onsite";
        d.Visit.ModeOfVisit = "Walk-in";
        d.Information.HasPreviousDswdAssistance = false;
        d.Purpose.PurposeOfAssistance = medical ? "Medical assistance" : "Food assistance";
        d.Purpose.IsMedicalCase = medical;
        d.Purpose.Diagnosis = medical ? "Prescribed maintenance medicines" : "";
        if (d.SectorClass.TargetSectors.Count == 0)
            d.SectorClass.TargetSectors.Add("FHONA");
        d.Assessment.ProblemPresented = "Immediate household assistance needed.";
        d.Assessment.SocialWorkerAssessment = "Assessed for CBSS support.";
        d.Consent.ConsentAcknowledged = true;
        d.Consent.VerificationMethod = "Signature";
        d.Consent.InterviewerName = interviewer;
    }

    [Fact]
    public async Task DraftReport_RefreshesLiveClientUpdates_PreservesRemarks_AndKeepsSubmittedApprovedImmutable()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        var cid = (await host.Clients.RegisterAsync(new RegisterClientRequest
        {
            FirstName = "Gabriel",
            LastName = "Alcantara",
            DateOfBirth = new DateTime(1982, 3, 15),
            Sex = "Male",
            CivilStatus = "Married",
            Address = "Matina Crossing, Davao City, Davao del Sur, Region XI",
            ContactNumber = "09171112233",
            Sector = Lists.Sectors[0],
            Concern = "Medical assistance",
            RegisteredDate = new DateTime(2025, 10, 1)
        })).Value!;

        await CompleteAllDocumentsAsync(host, cid);
        var intake = (await host.Intakes.GetAsync(cid)).Value!;
        PopulateValidSixStep(intake, "Rosa Mae Santos", medical: true);
        Assert.True((await host.Intakes.SaveVisitAsync(intake, submitForReview: true)).Success);
        Assert.True((await host.Referrals.CreateAsync(cid, "SPMC Malasakit Center", new DateTime(2025, 10, 2), "Ref")).Success);
        Assert.True((await host.Cases.AdvanceAsync(cid, CaseStatus.InProgress)).Success);
        Assert.True((await host.Clients.UpdateServiceHoursAsync(cid, 2.0)).Success);
        Assert.True((await host.Cases.AdvanceAsync(cid, CaseStatus.Confirmed)).Success);

        // Save Draft while Confirmed with 2.0 hours and manually enter remarks
        Assert.True((await host.Reports.SaveClientRemarksAsync("October 2025", cid, "Hospital billing endorsed.")).Success);
        var draftId = (await host.Reports.SaveDraftAsync("October 2025", "October draft remarks.")).Value!;

        // Later add 4.5 more hours (total 6.5) and close the case
        Assert.True((await host.Clients.UpdateServiceHoursAsync(cid, 6.5)).Success);
        Assert.True((await host.Cases.CloseAsync(cid)).Success);

        // Opening the Draft MUST reflect refreshed status (Closed), 6.5 hours, ClosedCases = 1, and preserve remarks
        var reopened = (await host.Reports.GetReportAsync("October 2025")).Value!;
        Assert.Equal(ReportStatus.Draft, reopened.Status);
        Assert.Equal("October draft remarks.", reopened.OverallRemarks);
        Assert.Equal(1, reopened.ClosedCases);
        Assert.Equal(6.5, reopened.TotalServiceHours);
        var entry = Assert.Single(reopened.Entries);
        Assert.Equal(CaseStatus.Closed, entry.Status);
        Assert.Equal(6.5, entry.ServiceHours);
        Assert.Equal("Hospital billing endorsed.", entry.Remarks);

        // Submitting freezes refreshed snapshot; subsequent DB changes must not alter submitted or approved snapshots
        var submit = await host.Reports.SubmitAsync("October 2025", "October draft remarks.");
        Assert.True(submit.Success, submit.Message);
        Assert.Equal(draftId, submit.Value);

        await host.Auth.LogoutAsync();
        await host.LoginAdminAsync();
        Assert.True((await host.Reports.ApproveAsync(draftId)).Success);

        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            var live = await db.Clients.FirstAsync(c => c.Id == cid);
            live.ServiceHours = 999;
            live.Concern = "Food assistance";
            await db.SaveChangesAsync();
        }

        await host.Auth.LogoutAsync();
        await host.LoginRosaAsync();
        var afterApprove = (await host.Reports.GetReportAsync("October 2025")).Value!;
        Assert.Equal(ReportStatus.Approved, afterApprove.Status);
        Assert.Equal(6.5, afterApprove.TotalServiceHours);
        Assert.Equal("Medical assistance", afterApprove.Entries[0].Concern);
    }

    [Fact]
    public async Task SharedSectorClients_DoNotDoubleCount_AndMonthlyQuarterlyTotalsRemainSeparatedAcrossUiAndExports()
    {
        await using var host = await TestHost.CreateAsync();

        string sharedClientId;
        string mariaId;
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            var rosa = await db.Users.SingleAsync(u => u.Email == DatabaseSeeder.RosaEmail);
            var maria = await db.Users.SingleAsync(u => u.Email == "m.villanueva@una.dswd.gov.ph");
            mariaId = maria.Id;
            sharedClientId = (await db.Clients.FirstAsync(c => c.AssignedFocalPersonId == maria.Id && c.Sector == rosa.Sector)).Id;
        }

        // Maria closes her assigned client with 4.0 service hours + 2 legitimate visits and 2 assistance transactions
        await host.LoginFocalAsync("m.villanueva@una.dswd.gov.ph");
        await CompleteAllDocumentsAsync(host, sharedClientId);
        var v1 = (await host.Intakes.GetAsync(sharedClientId)).Value!;
        if (!v1.IsCompleted)
        {
            PopulateValidSixStep(v1, "Maria Lourdes Villanueva", medical: v1.Purpose.IsMedicalCase);
            v1.AssistanceEntries.Add(new AssistanceEntry { SortOrder = 0, Purpose = "Medical bill", Amount = 3000m, FundSource = "CBSS GRANTS" });
            Assert.True((await host.Intakes.SaveVisitAsync(v1, submitForReview: true)).Success);
        }

        var v2 = (await host.Intakes.StartNewVisitForReturningClientAsync(sharedClientId)).Value!;
        PopulateValidSixStep(v2, "Maria Lourdes Villanueva", medical: v2.Purpose.IsMedicalCase);
        v2.AssistanceEntries.Add(new AssistanceEntry { SortOrder = 0, Purpose = "Follow-up assistance", Amount = 2000m, FundSource = "CBSS GRANTS" });
        Assert.True((await host.Intakes.SaveVisitAsync(v2, submitForReview: true)).Success);

        var st = (await host.Clients.GetAsync(sharedClientId)).Value!.Status;
        if (st == CaseStatus.ReadyForIntake)
        {
            Assert.True((await host.Referrals.CreateAsync(sharedClientId, "CSWDO Davao", host.Clock.Today, "Endorsed")).Success);
            st = CaseStatus.Referred;
        }
        if (st == CaseStatus.Referred)
            Assert.True((await host.Cases.AdvanceAsync(sharedClientId, CaseStatus.InProgress)).Success);
        Assert.True((await host.Clients.UpdateServiceHoursAsync(sharedClientId, 4.0)).Success);
        Assert.True((await host.Cases.AdvanceAsync(sharedClientId, CaseStatus.Confirmed)).Success);
        Assert.True((await host.Cases.CloseAsync(sharedClientId)).Success);

        // Maria's October 2025 & Q4 2025 reports both include sharedClientId
        Assert.True((await host.Reports.SaveClientRemarksAsync("October 2025", sharedClientId, "Closed cleanly by assigned focal.")).Success);
        Assert.True((await host.Reports.SubmitAsync("October 2025", "Maria Oct 2025")).Success);
        Assert.True((await host.Reports.SubmitAsync("Q4 2025", "Maria Q4 2025")).Success);

        // Rosa can view sharedClientId in her caseload, yet her Accomplishment Report must NOT double-count Maria's assigned client
        await host.Auth.LogoutAsync();
        await host.LoginRosaAsync();
        var rosaCaseload = (await host.Clients.ListAsync(new ClientQuery { PageSize = 200 })).Value!;
        Assert.Contains(rosaCaseload.Items, c => c.Id == sharedClientId);

        var rosaOct = (await host.Reports.GetReportAsync("October 2025")).Value!;
        Assert.DoesNotContain(rosaOct.Entries, e => e.ClientId == sharedClientId);

        // Admin consolidated query: Monthly + Quarterly must remain separated & deduplicated across UI, Exports, and DecisionSupport
        await host.Auth.LogoutAsync();
        await host.LoginAdminAsync();

        var mariaCons = (await host.Reports.GetConsolidatedAsync(new ConsolidatedQuery { FocalPersonId = mariaId })).Value!;
        Assert.True(mariaCons.Totals.HasMonthlyAndQuarterlyOverlap);
        Assert.Equal(mariaCons.Totals.Monthly.UniqueClients, mariaCons.Totals.TotalClients); // Monthly already covers Q4 client -> NOT summed twice!

        var q4Only = (await host.Reports.GetConsolidatedAsync(new ConsolidatedQuery { Period = "Q4 2025" })).Value!;
        Assert.Equal(1, q4Only.Totals.TotalClients);
        Assert.Equal(4.0, q4Only.Totals.TotalServiceHours);
        Assert.Equal(2, q4Only.Totals.TotalVisits); // 2 preserved intake visits on 1 unique client
        Assert.Equal(2, q4Only.Totals.TotalAssistanceTransactions); // 2 transactions without inflating UniqueClients

        // Compare default consolidated ("All Periods", "All Types") -> Monthly + Quarterly MUST NOT add together
        var allCons = (await host.Reports.GetConsolidatedAsync(new ConsolidatedQuery())).Value!;
        var ds = (await host.Dashboards.GetDecisionSupportAsync()).Value!;
        Assert.Equal(allCons.Totals.TotalClients, ds.ReportSummary.TotalClients);
        Assert.Equal(allCons.Totals.TotalServiceHours, ds.ReportSummary.TotalServiceHours);
        Assert.Equal(allCons.Totals.Monthly.UniqueClients, ds.ReportSummary.Monthly.UniqueClients);
        Assert.Equal(allCons.Totals.Quarterly.UniqueClients, ds.ReportSummary.Quarterly.UniqueClients);
        Assert.Equal(allCons.Totals.ApprovedMetrics.UniqueClients, ds.ReportSummary.ApprovedMetrics.UniqueClients);
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            var distinctReportedIds = await db.ReportClients.Select(c => c.SourceClientId).Distinct().CountAsync();
            Assert.Equal(distinctReportedIds, allCons.Totals.TotalClients);
        }

        // Excel & PDF consolidated exports reflect the identical deduplicated counts
        var xl = await host.Exports.ExportConsolidatedExcelAsync(new ConsolidatedQuery());
        var pdf = await host.Exports.ExportConsolidatedPdfAsync(new ConsolidatedQuery());
        Assert.True(xl.Success, xl.Message);
        Assert.True(pdf.Success, pdf.Message);

        using var wb = new XLWorkbook(new MemoryStream(xl.Value!.Content));
        var summaryWs = wb.Worksheet("Summary");
        Assert.Equal(allCons.Totals.TotalClients, summaryWs.Cell("B10").GetValue<int>());
        Assert.Equal(allCons.Totals.TotalServiceHours, summaryWs.Cell("B12").GetValue<double>());

        using var pdfDoc = PdfDocument.Open(pdf.Value!.Content);
        var pdfText = string.Join("\n", pdfDoc.GetPages().Select(p => p.Text));
        Assert.Contains("Unique Clients Served", pdfText);
        Assert.Contains(allCons.Totals.TotalClients.ToString(), pdfText);
    }

    [Fact]
    public async Task AdminPrivacy_GetVisitSignOffAndSearchMaskFamilyAndStripPii_WithoutAlteringStoredDb()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        var cid = (await host.Clients.RegisterAsync(new RegisterClientRequest
        {
            FirstName = "Corazon",
            MiddleName = "Reyes",
            LastName = "Valdez",
            DateOfBirth = new DateTime(1978, 9, 10),
            Sex = "Female",
            CivilStatus = "Widowed",
            Address = "25 Quirino Ave., Buhangin, Davao City, Davao del Sur, Region XI",
            ContactNumber = "+639175551234",
            Sector = Lists.Sectors[0],
            Concern = "Food assistance",
            RegisteredDate = new DateTime(2025, 10, 1)
        })).Value!;
        var expectedPcn = PcnRules.Generate(new DateTime(2025, 10, 1), cid);

        await CompleteAllDocumentsAsync(host, cid);
        var intake = (await host.Intakes.GetAsync(cid)).Value!;
        PopulateValidSixStep(intake, "Rosa Mae Santos");
        intake.Consent.SignedFormReference = "FOXI-PRIV-001";
        intake.FamilyMembers.Add(new FamilyMember
        {
            SortOrder = 0,
            Name = "Salvador Valdez",
            Relationship = "Spouse",
            Age = 49,
            Occupation = "Driver",
            Income = 6000m
        });
        var saved = await host.Intakes.SaveVisitAsync(intake, submitForReview: true);
        Assert.True(saved.Success, saved.Message);
        var intakeId = saved.Value!.Id;

        // Administrator loads GetVisitAsync and SignOffReviewAsync -> personal & family PII redacted
        await host.Auth.LogoutAsync();
        await host.LoginAdminAsync();

        var adminVisit = (await host.Intakes.GetVisitAsync(intakeId)).Value!;
        Assert.Equal("C••••••", adminVisit.Information.FirstName);
        Assert.Equal("V•••••", adminVisit.Information.LastName);
        Assert.Equal("", adminVisit.Information.MiddleName);
        Assert.Equal("", adminVisit.Visit.Pcn);
        Assert.Equal("", adminVisit.Information.Pcn);
        Assert.Null(adminVisit.Information.DateOfBirth);
        Assert.Equal("", adminVisit.Information.MobileNumber);
        Assert.Equal("", adminVisit.Information.CompleteAddress);
        Assert.Equal("", adminVisit.Information.Barangay);
        Assert.Equal("", adminVisit.Beneficiary.CompleteAddress);
        Assert.Equal("", adminVisit.Consent.SignedFormReference);
        Assert.Equal("C•••••• R•••• V•••••", adminVisit.Consent.PrintedName);
        Assert.Single(adminVisit.FamilyMembers);
        Assert.Equal("S••••••• V•••••", adminVisit.FamilyMembers[0].Name);

        var adminSignOff = (await host.Intakes.SignOffReviewAsync(intakeId, "FOXI-ADMIN-REV-7")).Value!;
        Assert.Equal("S••••••• V•••••", adminSignOff.FamilyMembers[0].Name);
        Assert.Equal("", adminSignOff.Information.CompleteAddress);
        Assert.Equal("FOXI-ADMIN-REV-7", adminSignOff.Consent.ReviewerSignedFormReference);

        // Admin returning client search does not match unmasked PCN or expose DOB
        var pcnProbe = (await host.Intakes.SearchReturningClientsAsync(expectedPcn)).Value!;
        Assert.Empty(pcnProbe);

        // Original Focal Person still sees complete unmasked database values (nothing permanently mutated!)
        await host.Auth.LogoutAsync();
        await host.LoginRosaAsync();
        var focalVisit = (await host.Intakes.GetVisitAsync(intakeId)).Value!;
        Assert.Equal("Corazon", focalVisit.Information.FirstName);
        Assert.Equal(expectedPcn, focalVisit.Information.Pcn);
        Assert.Equal("+639175551234", focalVisit.Information.MobileNumber);
        Assert.Equal("25 Quirino Ave., Buhangin, Davao City, Davao del Sur, Region XI", focalVisit.Information.CompleteAddress);
        Assert.Equal("Salvador Valdez", focalVisit.FamilyMembers[0].Name);
    }

    [Fact]
    public async Task DocumentVerification_RechecksCompletenessBeforeSubmissionReferralReturningVisitAndProgression()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        var cid = (await host.Clients.RegisterAsync(new RegisterClientRequest
        {
            FirstName = "Noemi",
            LastName = "Pascual",
            DateOfBirth = new DateTime(1991, 7, 10),
            Sex = "Female",
            CivilStatus = "Single",
            Address = "Agdao, Davao City, Davao del Sur, Region XI",
            ContactNumber = "09172221100",
            Sector = Lists.Sectors[0],
            Concern = "Food assistance",
            RegisteredDate = new DateTime(2025, 10, 1)
        })).Value!;

        await CompleteAllDocumentsAsync(host, cid);
        var docs = (await host.Documents.GetChecklistAsync(cid)).Value!;

        // Uncheck one document AFTER reaching ReadyForIntake
        await host.Documents.SetCompleteAsync(cid, docs[0].Id, false);
        var client = (await host.Clients.GetAsync(cid)).Value!;
        Assert.Equal(CaseStatus.ReadyForIntake, client.Status);

        // Intake submission, returning visit initiation, and referral creation MUST ALL be blocked
        var draft = (await host.Intakes.GetAsync(cid)).Value!;
        PopulateValidSixStep(draft, "Rosa Mae Santos");
        Assert.Equal(ErrorCode.InvalidState, (await host.Intakes.SaveVisitAsync(draft, submitForReview: true)).Code);
        Assert.Equal(ErrorCode.InvalidState, (await host.Intakes.StartNewVisitForReturningClientAsync(cid)).Code);
        Assert.Equal(ErrorCode.InvalidState, (await host.Referrals.CreateAsync(cid, "CSWDO", host.Clock.Today, "Notes")).Code);

        // Corrupted / empty checklist on a ReadyForIntake DB client cannot pass verification either
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            var emptyClient = new Client
            {
                FirstName = "MissingDocs", LastName = "Case", FullName = "MissingDocs Case",
                Age = 40, Sex = "Male", CivilStatus = "Single", Address = "Davao City", ContactNumber = "09179998877",
                Sector = Lists.Sectors[0], Concern = "Food assistance", RegisteredDate = new DateTime(2025, 10, 1),
                AssignedFocalPersonId = client.AssignedFocalPersonId, Status = CaseStatus.ReadyForIntake, CreatedAt = DateTime.UtcNow
            };
            db.Clients.Add(emptyClient);
            await db.SaveChangesAsync();
            var emptyId = emptyClient.Id;

            Assert.Equal(ErrorCode.InvalidState, (await host.Intakes.StartNewVisitForReturningClientAsync(emptyId)).Code);
            Assert.Equal(ErrorCode.InvalidState, (await host.Referrals.CreateAsync(emptyId, "CSWDO", host.Clock.Today, "Notes")).Code);
        }

        // Re-complete missing document -> progression resumes cleanly
        await host.Documents.SetCompleteAsync(cid, docs[0].Id, true);
        Assert.True((await host.Intakes.SaveVisitAsync(draft, submitForReview: true)).Success);
        Assert.True((await host.Referrals.CreateAsync(cid, "CSWDO", host.Clock.Today, "Notes")).Success);

        // Unchecking a doc after Referred also blocks advancing to InProgress until completed again
        await host.Documents.SetCompleteAsync(cid, docs[1].Id, false);
        Assert.Equal(ErrorCode.InvalidState, (await host.Cases.AdvanceAsync(cid, CaseStatus.InProgress)).Code);
        await host.Documents.SetCompleteAsync(cid, docs[1].Id, true);
        Assert.True((await host.Cases.AdvanceAsync(cid, CaseStatus.InProgress)).Success);
    }

    [Fact]
    public async Task ClosedCases_RejectIntakeMutationAndReturningVisits_WhilePreservingHistory()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        string closedClientId;
        string originalAddress;
        int originalVisitCount;
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            var rosa = await db.Users.SingleAsync(u => u.Email == DatabaseSeeder.RosaEmail);
            var closed = await db.Clients.Include(c => c.Intakes)
                .FirstAsync(c => c.AssignedFocalPersonId == rosa.Id && c.Status == CaseStatus.Closed);
            closedClientId = closed.Id;
            originalAddress = closed.Address;
            originalVisitCount = closed.Intakes.Count;
        }

        var closedVisits = (await host.Intakes.ListVisitsAsync(closedClientId)).Value!;
        var firstVisit = (await host.Intakes.GetVisitAsync(closedVisits[0].Id)).Value!;

        // Attempting StartNewVisitForReturningClientAsync or SaveVisitAsync on closed case must be blocked
        var newVisitAttempt = await host.Intakes.StartNewVisitForReturningClientAsync(closedClientId);
        Assert.False(newVisitAttempt.Success);
        Assert.Equal(ErrorCode.InvalidState, newVisitAttempt.Code);

        firstVisit.Information.CompleteAddress = "Tampered Closed Address";
        var saveAttempt = await host.Intakes.SaveVisitAsync(firstVisit, submitForReview: false);
        Assert.False(saveAttempt.Success);
        Assert.Equal(ErrorCode.InvalidState, saveAttempt.Code);

        var verifyClient = (await host.Clients.GetAsync(closedClientId)).Value!;
        Assert.Equal(CaseStatus.Closed, verifyClient.Status);
        Assert.Equal(originalAddress, verifyClient.Address);
        Assert.Equal(originalVisitCount, (await host.Intakes.ListVisitsAsync(closedClientId)).Value!.Count);
    }
}
