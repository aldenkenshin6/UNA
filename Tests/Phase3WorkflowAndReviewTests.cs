using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UNAFinal.Core;
using UNAFinal.Core.Common;
using UNAFinal.Core.Data;
using UNAFinal.Core.Domain;
using UNAFinal.Core.Services;

namespace UNAFinal.Tests;

public class Phase3WorkflowAndReviewTests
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

    private static RegisterClientRequest SampleClientRequest(string pcn, string first, string last, string concern = "Medical assistance")
        => new()
        {
            FirstName = first,
            MiddleName = "Reyes",
            LastName = last,
            DateOfBirth = new DateTime(1984, 4, 15),
            Sex = "Female",
            CivilStatus = "Married",
            Address = "12 Rizal St, Matina Crossing, Davao City, Davao del Sur, Region XI",
            HouseNumberStreet = "12 Rizal St",
            Barangay = "Matina Crossing",
            CityMunicipality = "Davao City",
            ProvinceDistrict = "Davao del Sur",
            Region = "Region XI",
            ContactNumber = "09171234567",
            Sector = Lists.Sectors[0],
            Concern = concern,
            RegisteredDate = new DateTime(2025, 10, 2)
        };

    private static void PrepareValidSixStepSubmission(
        IntakeForm visit,
        string interviewerName,
        string purpose = "Hospital bill assistance",
        decimal? amount = 5000m,
        bool onwardReferral = false,
        string referredOffice = "",
        string referralNotes = "")
    {
        visit.Visit.Office = "Field Office XI";
        visit.Visit.Program = "AICS";
        visit.Visit.ServiceLocation = "Onsite";
        visit.Visit.ModeOfVisit = "Walk-in";
        visit.Information.HasPreviousDswdAssistance = visit.PreviousAidEntries.Count > 0;
        visit.Purpose.PurposeOfAssistance = purpose;
        visit.Purpose.AmountNeeded = amount;
        visit.Purpose.IsMedicalCase = false;
        visit.Purpose.IsFuneralCase = false;
        visit.Purpose.Diagnosis = "";
        visit.Purpose.CauseOfDeath = "";
        visit.Purpose.ReferralService = onwardReferral;
        if (visit.SectorClass.TargetSectors.Count == 0)
            visit.SectorClass.TargetSectors.Add("FHONA");
        visit.Assessment.ProblemPresented = "Household facing acute medical and subsistence shortage.";
        visit.Assessment.SocialWorkerAssessment = "Eligible for DSWD CBSS assistance upon review.";
        visit.Plan.OnwardReferral = onwardReferral;
        visit.Plan.ReferredToOffice = referredOffice;
        visit.Plan.ReferralNotes = referralNotes;
        visit.Consent.ConsentAcknowledged = true;
        visit.Consent.VerificationMethod = "Signature";
        visit.Consent.InterviewerName = interviewerName;
    }

    [Fact]
    public async Task CaseDetails_DisplaysCompleteVisitHistory_NewestFirst_WithStatusConsistencyAndReadOnlyHistoricalRecords()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        var cid = (await host.Clients.RegisterAsync(SampleClientRequest("0011-2233-4455-6677", "Clarissa", "Gomez"))).Value!;
        await CompleteAllDocumentsAsync(host, cid);

        // Visit 1: Submit for review
        var v1 = (await host.Intakes.GetAsync(cid)).Value!;
        v1.Visit.VisitDate = new DateTime(2025, 10, 2);
        v1.Visit.VisitTime = "09:15";
        PrepareValidSixStepSubmission(v1, "Rosa Mae Santos", "Hospitalization bill", 7500m,
            onwardReferral: true, referredOffice: "SPMC Medical Social Service", referralNotes: "Endorse inpatient billing");
        var sub1 = await host.Intakes.SaveVisitAsync(v1, submitForReview: true);
        Assert.True(sub1.Success, sub1.Message);

        // Cannot modify submitted historical intake
        sub1.Value!.Assessment.ProblemPresented = "Tampered after submit";
        var tamper = await host.Intakes.SaveVisitAsync(sub1.Value, submitForReview: false);
        Assert.False(tamper.Success);
        Assert.Equal(ErrorCode.InvalidState, tamper.Code);

        // Visit 2: Start returning visit later and save as Draft (never touch Visit 1)
        host.Clock.UtcNow = new DateTime(2025, 10, 5, 14, 30, 0, DateTimeKind.Utc);
        var v2Start = await host.Intakes.StartNewVisitForReturningClientAsync(cid);
        Assert.True(v2Start.Success, v2Start.Message);
        var v2 = v2Start.Value!;
        Assert.NotEqual(v1.Id, v2.Id);
        Assert.NotEqual(sub1.Value.IntakeCode, v2.IntakeCode);

        v2.Visit.VisitDate = new DateTime(2025, 10, 5);
        v2.Visit.VisitTime = "14:30";
        v2.Visit.Program = "AKAP";
        v2.Purpose.PurposeOfAssistance = "Subsistence food pack";
        v2.Purpose.AmountNeeded = 3000m;
        var draftSave = await host.Intakes.SaveVisitAsync(v2, submitForReview: false);
        Assert.True(draftSave.Success, draftSave.Message);

        // Resume existing draft cleanly without creating duplicate visit rows
        var resumed = (await host.Intakes.GetVisitAsync(v2.Id)).Value!;
        resumed.Assessment.ProblemPresented = "Updated subsistence concern";
        var draftSave2 = await host.Intakes.SaveVisitAsync(resumed, submitForReview: false);
        Assert.True(draftSave2.Success, draftSave2.Message);

        var visitsList = (await host.Intakes.ListVisitsAsync(cid)).Value!;
        Assert.Equal(2, visitsList.Count);

        // CaseDetails exposes newest-to-oldest complete visit history and separate Case vs Intake statuses
        var detail = (await host.Clients.GetAsync(cid)).Value!;
        Assert.Equal(CaseStatus.ReadyForIntake, detail.Status);
        Assert.Equal(CaseStatus.ReadyForIntake, detail.EffectiveStatus);
        Assert.Equal(IntakeWorkflowStatus.Draft, detail.LatestIntakeStatus);
        Assert.True(detail.HasSubmittedIntake);
        Assert.Equal(2, detail.VisitCount);
        Assert.Equal(2, detail.Visits.Count);

        // Order: newest (Visit 2 on Oct 5) first, Visit 1 (Oct 2) second
        var firstRow = detail.Visits[0];
        var secondRow = detail.Visits[1];
        Assert.Equal(v2.Id, firstRow.IntakeId);
        Assert.Equal(draftSave2.Value!.IntakeCode, firstRow.IntakeCode);
        Assert.Equal(new DateTime(2025, 10, 5), firstRow.VisitDate?.Date);
        Assert.Equal("14:30", firstRow.VisitTime);
        Assert.Equal("Returning", firstRow.ClientType);
        Assert.Equal("AKAP", firstRow.Program);
        Assert.Equal("Subsistence food pack", firstRow.PurposeOfAssistance);
        Assert.Equal(3000m, firstRow.RequestedAmount);
        Assert.Equal("Rosa Mae Santos", firstRow.AssignedFocalPersonName);
        Assert.Equal(IntakeWorkflowStatus.Draft, firstRow.IntakeStatus);
        Assert.Equal("Pending Intake Completion", firstRow.ReferralStatus);

        Assert.Equal(sub1.Value.Id, secondRow.IntakeId);
        Assert.Equal(sub1.Value.IntakeCode, secondRow.IntakeCode);
        Assert.Equal(new DateTime(2025, 10, 2), secondRow.VisitDate?.Date);
        Assert.Equal("09:15", secondRow.VisitTime);
        Assert.Equal("New", secondRow.ClientType);
        Assert.Equal("AICS", secondRow.Program);
        Assert.Equal("Hospitalization bill", secondRow.PurposeOfAssistance);
        Assert.Equal(7500m, secondRow.RequestedAmount);
        Assert.Equal("Rosa Mae Santos", secondRow.AssignedFocalPersonName);
        Assert.Equal(IntakeWorkflowStatus.SubmittedForReview, secondRow.IntakeStatus);
        Assert.Equal("Onward Referral Ready (SPMC Medical Social Service)", secondRow.ReferralStatus);

        // CaseMonitoring list supports IntakeStatus filter while separating CaseStatus vs IntakeStatus
        var filteredDraft = (await host.Clients.ListAsync(new ClientQuery { Search = "Clarissa Reyes Gomez", IntakeStatus = IntakeWorkflowStatus.Draft })).Value!;
        Assert.Single(filteredDraft.Items);
        Assert.Equal(IntakeWorkflowStatus.Draft, filteredDraft.Items[0].LatestIntakeStatus);
        Assert.True(filteredDraft.Items[0].HasSubmittedIntake);

        var filteredReviewed = (await host.Clients.ListAsync(new ClientQuery { Search = "Clarissa Reyes Gomez", IntakeStatus = IntakeWorkflowStatus.Reviewed })).Value!;
        Assert.Empty(filteredReviewed.Items);
    }

    [Fact]
    public async Task Step6OnwardReferral_PrefillsCreateReferral_WithoutAutoCreating_AndPreventsDuplicates()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        var cid = (await host.Clients.RegisterAsync(SampleClientRequest("0022-3344-5566-7788", "Danilo", "Ramos"))).Value!;
        await CompleteAllDocumentsAsync(host, cid);

        // Submit referral-only intake (OnwardReferral = true, AmountNeeded = null -> valid without cash amount!)
        var intake = (await host.Intakes.GetAsync(cid)).Value!;
        PrepareValidSixStepSubmission(intake, "Rosa Mae Santos",
            purpose: "Specialized therapy endorsement",
            amount: null,
            onwardReferral: true,
            referredOffice: "DSWD Field Office XI Crisis Intervention Unit",
            referralNotes: "Needs specialized trauma counseling endorsement.");
        var sub = await host.Intakes.SaveVisitAsync(intake, submitForReview: true);
        Assert.True(sub.Success, sub.Message);

        // OnwardReferral must NOT auto-create a Referral row
        await using (var db = await host.DbFactory.CreateDbContextAsync())
            Assert.Equal(0, await db.Referrals.CountAsync(r => r.ClientId == cid));

        // Create Referral automatically retrieves Step 6 referral information for the visit
        var prefillRes = await host.Referrals.GetPrefillAsync(cid, sub.Value!.Id);
        Assert.True(prefillRes.Success, prefillRes.Message);
        var prefill = prefillRes.Value!;
        Assert.Equal(sub.Value.Id, prefill.SelectedIntakeFormId);
        Assert.Equal("DSWD Field Office XI Crisis Intervention Unit", prefill.ReceivingOffice);
        Assert.Equal("Needs specialized trauma counseling endorsement.", prefill.Notes);
        Assert.Equal("Specialized therapy endorsement", prefill.PurposeOfAssistance);
        Assert.Null(prefill.RequestedAmount);

        // Focal confirms and creates the visit-linked formal referral
        var createRes = await host.Referrals.CreateForVisitAsync(
            cid, prefill.ReceivingOffice, host.Clock.Today, prefill.Notes, prefill.SelectedIntakeFormId);
        Assert.True(createRes.Success, createRes.Message);

        // Verify stored Referral links both ClientId and IntakeFormId
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            var r = await db.Referrals.SingleAsync(x => x.Id == createRes.Value);
            Assert.Equal(cid, r.ClientId);
            Assert.Equal(sub.Value.Id, r.IntakeFormId);
        }

        // Duplicate referral for the same intake visit is rejected
        var dupRes = await host.Referrals.CreateForVisitAsync(
            cid, prefill.ReceivingOffice, host.Clock.Today, "Duplicate attempt", sub.Value.Id);
        Assert.False(dupRes.Success);
        Assert.Equal(ErrorCode.Conflict, dupRes.Code);

        // Mismatched IntakeFormId belonging to another client (even when other client is eligible) is rejected
        var otherCid = (await host.Clients.RegisterAsync(SampleClientRequest("0099-8877-6655-4433", "Mona", "Perez"))).Value!;
        await CompleteAllDocumentsAsync(host, otherCid);
        var otherIntake = (await host.Intakes.GetAsync(otherCid)).Value!;
        PrepareValidSixStepSubmission(otherIntake, "Rosa Mae Santos");
        Assert.True((await host.Intakes.SaveVisitAsync(otherIntake, submitForReview: true)).Success);
        var badLink = await host.Referrals.CreateForVisitAsync(
            otherCid, "Other Office", host.Clock.Today, "Cross-client link attempt", sub.Value.Id);
        Assert.False(badLink.Success);
        Assert.Equal(ErrorCode.NotFound, badLink.Code);

        // Updating the referral works and writes AuditActions.ReferralUpdated
        host.Clock.UtcNow = host.Clock.UtcNow.AddDays(1);
        var updRes = await host.Referrals.UpdateAsync(
            createRes.Value!, "DSWD XI CIU - Updated Desk", host.Clock.Today, "Updated endorsement memo.");
        Assert.True(updRes.Success, updRes.Message);

        var detail = (await host.Clients.GetAsync(cid)).Value!;
        Assert.Equal(CaseStatus.Referred, detail.Status);
        Assert.Single(detail.Referrals);
        Assert.Equal(sub.Value.Id, detail.Referrals[0].IntakeFormId);
        Assert.Equal(sub.Value.IntakeCode, detail.Referrals[0].IntakeCode);
        Assert.Equal($"Referred to DSWD XI CIU - Updated Desk ({DateDisplay.Date(host.Clock.Today)})", detail.Visits.Single().ReferralStatus);

        var entityIdStr = createRes.Value!;
        await using (var db = await host.DbFactory.CreateDbContextAsync())
            Assert.True(await db.AuditEntries.AnyAsync(a => a.Action == AuditActions.ReferralUpdated && a.EntityId == entityIdStr));
    }

    [Fact]
    public async Task ReturningClientWorkflow_AllowsSecondVisitReferral_LoadsAllHistoricalReferrals_AndPreservesVisit1()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        var cid = (await host.Clients.RegisterAsync(SampleClientRequest("0033-4455-6677-8899", "Teresa", "Bautista"))).Value!;
        await CompleteAllDocumentsAsync(host, cid);

        // Visit 1 + Formal Referral 1 + Advance to InProgress
        var v1 = (await host.Intakes.GetAsync(cid)).Value!;
        PrepareValidSixStepSubmission(v1, "Rosa Mae Santos", "Dialysis session 1", 6000m,
            onwardReferral: true, referredOffice: "SPMC Dialysis Unit", referralNotes: "First batch referral");
        var sub1 = (await host.Intakes.SaveVisitAsync(v1, submitForReview: true)).Value!;
        var ref1 = await host.Referrals.CreateForVisitAsync(
            cid, "SPMC Dialysis Unit", new DateTime(2025, 10, 2), "Batch 1 dialysis referral", sub1.Id);
        Assert.True(ref1.Success, ref1.Message);
        Assert.True((await host.Cases.AdvanceAsync(cid, CaseStatus.InProgress)).Success);

        // Visit 2 keeps prior formal referral separate from confirmed PreviousAidEntries while exposing HistoricalReferrals
        host.Clock.UtcNow = new DateTime(2025, 10, 6, 11, 0, 0, DateTimeKind.Utc);
        var v2 = (await host.Intakes.StartNewVisitForReturningClientAsync(cid)).Value!;
        Assert.Single(v2.HistoricalReferrals);
        Assert.Empty(v2.PreviousAidEntries);

        PrepareValidSixStepSubmission(v2, "Rosa Mae Santos", "Post-dialysis laboratory", 4500m,
            onwardReferral: true, referredOffice: "Davao Regional Laboratory", referralNotes: "Second visit lab endorsement");
        var sub2 = (await host.Intakes.SaveVisitAsync(v2, submitForReview: true)).Value!;

        // Returning visit referral succeeds without blocking on Visit 1 or regressing InProgress -> Referred
        var ref2 = await host.Referrals.CreateForVisitAsync(
            cid, "Davao Regional Laboratory", new DateTime(2025, 10, 6), "Visit 2 laboratory referral", sub2.Id);
        Assert.True(ref2.Success, ref2.Message);

        var midDetail = (await host.Clients.GetAsync(cid)).Value!;
        Assert.Equal(CaseStatus.InProgress, midDetail.Status);
        Assert.Equal(2, midDetail.Referrals.Count);

        // Visit 3 automatically loads ALL historical referrals chronologically into HistoricalReferrals without polluting PreviousAidEntries
        host.Clock.UtcNow = new DateTime(2025, 10, 10, 9, 0, 0, DateTimeKind.Utc);
        var v3 = (await host.Intakes.StartNewVisitForReturningClientAsync(cid)).Value!;
        Assert.Equal(2, v3.HistoricalReferrals.Count);
        Assert.Contains("SPMC Dialysis Unit", v3.HistoricalReferrals[0].ReceivingOffice);
        Assert.Contains("Davao Regional Laboratory", v3.HistoricalReferrals[1].ReceivingOffice);
        Assert.True(v3.HistoricalReferrals[0].ReferralDate <= v3.HistoricalReferrals[1].ReferralDate);
        Assert.Empty(v3.PreviousAidEntries);

        // Confirm and close case, then verify closed-case protections remain intact
        Assert.True((await host.Cases.AdvanceAsync(cid, CaseStatus.Confirmed)).Success);
        Assert.True((await host.Cases.CloseAsync(cid)).Success);

        var closedStart = await host.Intakes.StartNewVisitForReturningClientAsync(cid);
        Assert.False(closedStart.Success);
        Assert.Equal(ErrorCode.InvalidState, closedStart.Code);

        var closedReferral = await host.Referrals.CreateForVisitAsync(cid, "Blocked Office", host.Clock.Today, "Blocked", sub2.Id);
        Assert.False(closedReferral.Success);
        Assert.Equal(ErrorCode.InvalidState, closedReferral.Code);

        var closedUpdate = await host.Referrals.UpdateAsync(ref2.Value!, "Edited Closed", host.Clock.Today, "Blocked");
        Assert.False(closedUpdate.Success);
        Assert.Equal(ErrorCode.InvalidState, closedUpdate.Code);
    }

    [Fact]
    public async Task DirectAssistanceWithoutReferral_StaysDisabledByDefault_AndWorksWhenConfiguredTrue()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        var cid = (await host.Clients.RegisterAsync(SampleClientRequest("0044-5566-7788-9900", "Lorna", "Villanueva"))).Value!;
        await CompleteAllDocumentsAsync(host, cid);

        var intake = (await host.Intakes.GetAsync(cid)).Value!;
        PrepareValidSixStepSubmission(intake, "Rosa Mae Santos", "Immediate in-house food pack", 2000m, onwardReferral: false);
        Assert.True((await host.Intakes.SaveVisitAsync(intake, submitForReview: true)).Success);

        // Default config has AllowDirectAssistanceWithoutReferral = false (pending CBSS confirmation)
        var blocked = await host.Cases.AdvanceAsync(cid, CaseStatus.InProgress);
        Assert.False(blocked.Success);
        Assert.Equal(ErrorCode.InvalidState, blocked.Code);

        // When configured true by CBSS, a completed non-referral intake can advance ReadyForIntake -> InProgress without fictional referrals
        var enabledConfig = new IntakeOfficeConfig { AllowDirectAssistanceWithoutReferral = true };
        var enabledCases = new CaseService(host.DbFactory, host.Get<AccessService>(), host.Clock, enabledConfig);
        var allowed = await enabledCases.AdvanceAsync(cid, CaseStatus.InProgress);
        Assert.True(allowed.Success, allowed.Message);

        var detail = (await host.Clients.GetAsync(cid)).Value!;
        Assert.Equal(CaseStatus.InProgress, detail.Status);
        Assert.Empty(detail.Referrals);
    }

    [Fact]
    public async Task AdministratorIntakeReview_MasksAllPii_BlocksUnauthorizedAndSelfReview_AndDoesNotAutoApproveAssistance()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        var cid = (await host.Clients.RegisterAsync(SampleClientRequest("0055-6677-8899-0011", "Beatriz", "Mendoza"))).Value!;
        await CompleteAllDocumentsAsync(host, cid);

        var draft = (await host.Intakes.GetAsync(cid)).Value!;
        draft.FamilyMembers.Add(new FamilyMember
        {
            SortOrder = 1, Name = "Rafael Mendoza", Relationship = "Spouse", Age = 43, Occupation = "Carpenter", Income = 7000m
        });
        var draftId = (await host.Intakes.SaveVisitAsync(draft, submitForReview: false)).Value!.Id;

        PrepareValidSixStepSubmission(draft, "Rosa Mae Santos", "Emergency medical grant", 9000m);
        draft.AssistanceEntries.Add(new AssistanceEntry { SortOrder = 1, Purpose = "Medication", Amount = 9000m, FundSource = "CBSS GRANTS" });
        var submitted = (await host.Intakes.SaveVisitAsync(draft, submitForReview: true)).Value!;
        Assert.Equal(draftId, submitted.Id);

        // Focal Person cannot access Admin review list or sign off on reviews
        var focalList = await host.Intakes.ListForAdminReviewAsync(new IntakeReviewQuery());
        Assert.False(focalList.Success);
        Assert.Equal(ErrorCode.Forbidden, focalList.Code);

        var focalSignOff = await host.Intakes.SignOffReviewAsync(submitted.Id, "REF-FOCAL");
        Assert.False(focalSignOff.Success);
        Assert.Equal(ErrorCode.Forbidden, focalSignOff.Code);

        // Other Focal Person is also blocked
        await host.LoginFocalAsync("m.villanueva@una.dswd.gov.ph");
        var otherFocalSignOff = await host.Intakes.SignOffReviewAsync(submitted.Id, "REF-OTHER-FOCAL");
        Assert.False(otherFocalSignOff.Success);
        Assert.Equal(ErrorCode.Forbidden, otherFocalSignOff.Code);

        // Login as Administrator
        await host.LoginAdminAsync();

        // Draft intakes are NOT eligible for review sign-off; search must NOT leak unmasked full name matches
        var unmaskedSearch = (await host.Intakes.ListForAdminReviewAsync(new IntakeReviewQuery { Search = "Beatriz Reyes Mendoza" })).Value!;
        Assert.DoesNotContain(unmaskedSearch.Rows.Items, r => r.IntakeId == submitted.Id);

        var list = (await host.Intakes.ListForAdminReviewAsync(new IntakeReviewQuery { Search = submitted.IntakeCode })).Value!;
        var row = Assert.Single(list.Rows.Items);
        Assert.Equal(submitted.Id, row.IntakeId);
        Assert.Equal(NameMasker.Mask("Beatriz Reyes Mendoza"), row.MaskedClientName);
        Assert.DoesNotContain("Beatriz", row.MaskedClientName, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Reyes", row.MaskedClientName, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Mendoza", row.MaskedClientName, StringComparison.OrdinalIgnoreCase);

        // Admin CaseDetails visit history also masks purpose & clears private referral notes
        var adminDetail = (await host.Clients.GetAsync(cid)).Value!;
        Assert.Equal(NameMasker.Mask("Beatriz Reyes Mendoza"), adminDetail.DisplayName);
        Assert.DoesNotContain("Rafael", adminDetail.Visits[0].PurposeOfAssistance);

        // Admin GetVisitAsync masks family member names, client/rep names, and strips PII
        var adminVisit = (await host.Intakes.GetVisitAsync(submitted.Id)).Value!;
        Assert.Equal("", adminVisit.Visit.Pcn);
        Assert.Equal("", adminVisit.Information.MobileNumber);
        Assert.Equal("", adminVisit.Information.CompleteAddress);
        Assert.Null(adminVisit.Information.DateOfBirth);
        Assert.Single(adminVisit.FamilyMembers);
        Assert.Equal(NameMasker.Mask("Rafael Mendoza"), adminVisit.FamilyMembers[0].Name);

        int reportCountBefore;
        int approvedReportCountBefore;
        await using (var preDb = await host.DbFactory.CreateDbContextAsync())
        {
            reportCountBefore = await preDb.Reports.CountAsync();
            approvedReportCountBefore = await preDb.Reports.CountAsync(r => r.Status == ReportStatus.Approved);
        }

        // Record actual review sign-off
        var signed = await host.Intakes.SignOffReviewAsync(submitted.Id, "GIS-SIGN-2025-1005");
        Assert.True(signed.Success, signed.Message);
        Assert.Equal(IntakeWorkflowStatus.Reviewed, signed.Value!.Status);
        Assert.Equal("Administrator", signed.Value.ReviewedByName);
        Assert.Equal("GIS-SIGN-2025-1005", signed.Value.Consent.ReviewerSignedFormReference);
        Assert.True(signed.Value.Consent.ReviewerSignatureConfirmed);
        Assert.NotNull(signed.Value.ReviewedAt);
        // Response payload returned to Admin remains privacy-masked while DB keeps original unmasked data
        Assert.Equal("", signed.Value.Information.MobileNumber);
        Assert.Equal(NameMasker.Mask("Rafael Mendoza"), signed.Value.FamilyMembers[0].Name);

        // Repeating sign-off on an already-reviewed intake is rejected
        var secondSignOff = await host.Intakes.SignOffReviewAsync(submitted.Id, "DUP-SIGN");
        Assert.False(secondSignOff.Success);
        Assert.Equal(ErrorCode.InvalidState, secondSignOff.Code);

        // Verify in DB: CaseStatus is NOT auto-advanced/approved, no report was auto-created/approved, PII intact
        var intakeIdStr = submitted.Id.ToString();
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            var storedClient = await db.Clients.SingleAsync(c => c.Id == cid);
            Assert.Equal(CaseStatus.ReadyForIntake, storedClient.Status);
            Assert.Equal("Beatriz Reyes Mendoza", storedClient.FullName);

            var storedIntake = await db.IntakeForms.Include(i => i.FamilyMembers).SingleAsync(i => i.Id == submitted.Id);
            Assert.Equal("Rafael Mendoza", storedIntake.FamilyMembers[0].Name);
            Assert.Equal("09171234567", storedIntake.Information.MobileNumber);

            Assert.True(await db.AuditEntries.AnyAsync(a => a.Action == AuditActions.IntakeReviewed && a.EntityId == intakeIdStr));
            Assert.Equal(reportCountBefore, await db.Reports.CountAsync());
            Assert.Equal(approvedReportCountBefore, await db.Reports.CountAsync(r => r.Status == ReportStatus.Approved));
            Assert.False(await db.ReportClients.AnyAsync(rc => rc.SourceClientId == cid));
        }

        // Verify EF DeleteBehavior.Restrict prevents accidental cascading deletion of historical client or intake records
        await using (var delDb = await host.DbFactory.CreateDbContextAsync())
        {
            var trackedClient = await delDb.Clients.SingleAsync(c => c.Id == cid);
            delDb.Clients.Remove(trackedClient);
            var clientDelEx = await Record.ExceptionAsync(() => delDb.SaveChangesAsync());
            Assert.NotNull(clientDelEx);
            delDb.ChangeTracker.Clear();
            Assert.True(await delDb.IntakeForms.AnyAsync(i => i.Id == submitted.Id));
        }
    }

    [Fact]
    public async Task DatabaseUpgradeFromPhase2Copy_PreservesLegacyUnlinkedReferrals_AndEnforcesRestrictFkOnLinkedReferrals()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"una-p3-upgrade-{Guid.NewGuid():N}.db");
        try
        {
            // 1. Build an isolated SQLite DB matching exact Phase 2 EF Core schema (NO Referrals.IntakeFormId column yet)
            await using (var conn = new SqliteConnection($"Data Source={dbPath}"))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE "Users" (
                        "Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "Name" TEXT NOT NULL,
                        "Email" TEXT NOT NULL,
                        "PasswordHash" TEXT NOT NULL,
                        "Role" TEXT NOT NULL,
                        "Position" TEXT NOT NULL,
                        "Sector" TEXT NULL,
                        "IsActive" INTEGER NOT NULL DEFAULT 1,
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
                        "SixMonthIncomes" TEXT NOT NULL DEFAULT '[]',
                        CONSTRAINT "FK_IntakeForms_Clients_ClientId" FOREIGN KEY ("ClientId") REFERENCES "Clients" ("Id") ON DELETE RESTRICT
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
                        "CreatedAt" TEXT NOT NULL,
                        CONSTRAINT "FK_Referrals_Clients_ClientId" FOREIGN KEY ("ClientId") REFERENCES "Clients" ("Id") ON DELETE RESTRICT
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

                    INSERT INTO "Users" ("Id","Name","Email","PasswordHash","Role","Position","Sector","IsActive","CreatedAt")
                    VALUES (1,'Rosa Mae Santos','r.santos@una.dswd.gov.ph','h','FocalPerson','SWO II','Families in Need or at Risk',1,'2025-01-01');

                    INSERT INTO "Clients" ("Id","Pcn","FirstName","MiddleName","LastName","FullName","Age","Sex","CivilStatus","Address","ContactNumber","Sector","Concern","RegisteredDate","AssignedFocalPersonId","Status","CaseNotes","ServiceHours","AccomplishmentRemarks","RepresentativeName","CreatedAt")
                    VALUES (10,'0001-2222-3333-4444','Legacy','Ann','Reyes','Legacy Ann Reyes',40,'Female','Married','Davao City','09171234567','Families in Need or at Risk','Medical assistance','2025-09-10',1,'Referred','Notes',2.0,'','','2025-09-10');

                    INSERT INTO "IntakeForms" ("Id","ClientId","IntakeCode","Status","SubmittedAt","EncodedByUserId","EncodedByName","IsCompleted","CompletedAt","UpdatedAt")
                    VALUES (100,10,'INT-0100','SubmittedForReview','2025-09-10',1,'Rosa Mae Santos',1,'2025-09-10','2025-09-10');

                    INSERT INTO "IntakeForms" ("Id","ClientId","IntakeCode","Status","SubmittedAt","EncodedByUserId","EncodedByName","IsCompleted","CompletedAt","UpdatedAt")
                    VALUES (101,10,'INT-0101','SubmittedForReview','2025-09-20',1,'Rosa Mae Santos',1,'2025-09-20','2025-09-20');

                    INSERT INTO "Referrals" ("Id","ClientId","ReceivingOffice","ReferralDate","Notes","CreatedById","CreatedByName","CreatedAt")
                    VALUES (50,10,'Legacy Receiving Hospital','2025-09-12','Historical pre-Phase3 referral',1,'Rosa Mae Santos','2025-09-12');
                    """;
                await cmd.ExecuteNonQueryAsync();
            }

            // 2. Run Phase 3 DatabaseSeeder.InitializeAsync upgrade on the Phase 2 copy
            var services = new ServiceCollection();
            services.AddUnaCore(dbPath);
            await using var provider = services.BuildServiceProvider();
            var factory = provider.GetRequiredService<IDbContextFactory<UnaDbContext>>();
            await DatabaseSeeder.InitializeAsync(factory);

            await using (var db = await factory.CreateDbContextAsync())
            {
                // Client preserved
                var client = await db.Clients.AsNoTracking().SingleAsync(c => c.Id == "C00010");
                Assert.Equal("Legacy Ann Reyes", client.FullName);
                Assert.Equal("0001-2222-3333-4444", client.Pcn);

                // Both historical visits preserved
                Assert.Equal(2, await db.IntakeForms.CountAsync(i => i.ClientId == "C00010"));

                // Legacy referral preserved AND NOT automatically assigned to latest intake visit (IntakeFormId stays null)
                var legacyReferral = await db.Referrals.AsNoTracking().SingleAsync(r => r.Id == "RF00050");
                Assert.Equal("Legacy Receiving Hospital", legacyReferral.ReceivingOffice);
                Assert.Null(legacyReferral.IntakeFormId);

                // Verify DeleteBehavior.Restrict prevents accidental cascading deletion of historical client & intake records
                var trackedClient = await db.Clients.SingleAsync(c => c.Id == "C00010");
                db.Clients.Remove(trackedClient);
                await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
                db.ChangeTracker.Clear();

                // Verify newly linked referral works cleanly on upgraded schema
                var linkedRef = new Referral
                {
                    ClientId = "C00010", IntakeFormId = "IF00100", ReceivingOffice = "Upgraded Visit-Linked Office",
                    ReferralDate = new DateTime(2025, 10, 1), Notes = "Linked post-upgrade test",
                    CreatedById = "U00001", CreatedByName = "Rosa Mae Santos", CreatedAt = new DateTime(2025, 10, 1)
                };
                db.Referrals.Add(linkedRef);
                await db.SaveChangesAsync();
                Assert.Equal(2, await db.Referrals.CountAsync(r => r.ClientId == "C00010"));
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (File.Exists(dbPath)) File.Delete(dbPath); } catch { }
        }
    }
}
