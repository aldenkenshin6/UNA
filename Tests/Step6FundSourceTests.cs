using UNAFinal.Core.Common;
using UNAFinal.Core.Domain;
using UNAFinal.Core.Services;

namespace UNAFinal.Tests;

/// <summary>
/// Regression tests covering the Step 6 Fund Source dropdown replacement,
/// centralized configurability, per-row independence, conditional "Others (Please specify)"
/// validation, referral-only support, legacy custom-value preservation, and downstream consistency.
/// </summary>
public class Step6FundSourceTests
{
    private static async Task<(string ClientId, string IntakeId)> RegisterCompletedClientAsync(
        TestHost host, string firstName, string lastName, DateTime dob, string concern = "Medical assistance")
    {
        var reg = await host.Intakes.RegisterAndStartVisitAsync(new StartNewClientIntakeRequest
        {
            FirstName = firstName,
            LastName = lastName,
            DateOfBirth = dob,
            Sex = "Female",
            CivilStatus = "Single",
            Address = "Matina Crossing, Davao City, Davao del Sur, Region XI",
            ContactNumber = "09171234567",
            Sector = "Families in Need or at Risk",
            Concern = concern
        });
        Assert.True(reg.Success, reg.Message);
        var (clientId, intakeId) = reg.Value;

        var cRes = await host.Clients.GetAsync(clientId);
        Assert.True(cRes.Success, cRes.Message);
        foreach (var doc in cRes.Value!.Documents)
            Assert.True((await host.Documents.SetCompleteAsync(clientId, doc.Id, true)).Success);

        return (clientId, intakeId);
    }

    private static void PopulateValidBaseFields(IntakeForm d)
    {
        d.Visit.Office = "Field Office XI";
        d.Visit.Program = "AICS";
        d.Visit.ServiceLocation = "Onsite";
        d.Visit.ModeOfVisit = "Walk-in";
        d.Information.Barangay = "Matina Crossing";
        d.Information.CityMunicipality = "Davao City";
        d.Information.ProvinceDistrict = "Davao del Sur";
        d.Information.Region = "Region XI";
        d.Information.HasPreviousDswdAssistance = false;
        d.Purpose.PurposeOfAssistance = "Medical assistance";
        d.Purpose.IsMedicalCase = true;
        d.Purpose.Diagnosis = "Inpatient recovery";
        d.Purpose.OutrightCash = true;
        d.Purpose.AmountNeeded = 6000m;
        d.SectorClass.TargetSectors = new List<string> { "FHONA" };
        d.Assessment.ProblemPresented = "Needs immediate hospital billing aid.";
        d.Assessment.SocialWorkerAssessment = "Assessed eligible pending review.";
        d.Plan.MedicalAssistance = true;
        d.Consent.PrintedName = $"{d.Information.FirstName} {d.Information.LastName}".Trim();
        d.Consent.ConsentAcknowledged = true;
        d.Consent.VerificationMethod = "Signature";
        d.Consent.SignedFormReference = "FOXI-STEP6-FS-001";
        d.Consent.InterviewerName = "Rosa Mae Santos";
        d.Consent.InterviewerSignatureConfirmed = true;
    }

    [Fact]
    public void FundSourceConfig_DefaultsStrictlyToCbssGrants_SupportsCentralExtensionWithoutReservedPlaceholders()
    {
        var cfg = new IntakeOfficeConfig();
        Assert.Equal(new[] { "CBSS GRANTS" }, cfg.GetFundSourceOptions());
        Assert.Equal("Select Fund Source", IntakeLists.FundSourcePlaceholderLabel);
        Assert.Equal("Others (Please specify)", IntakeLists.FundSourceOtherLabel);

        Assert.Equal("CBSS GRANTS", cfg.TryMatchConfiguredFundSource("  cbss grants "));
        Assert.Null(cfg.TryMatchConfiguredFundSource("Provincial LGU Fund"));
        Assert.True(IntakeOfficeConfig.IsReservedOtherFundSourceText("Others"));
        Assert.True(IntakeOfficeConfig.IsReservedOtherFundSourceText("Others (Please specify)"));

        // Centrally adding an official DSWD source updates availability without UI edits
        cfg.FundSourceOptions.Add("Others");
        cfg.FundSourceOptions.Add("  DSWD AICS TRUST  ");
        cfg.FundSourceOptions.Add("cbss grants");
        Assert.Equal(new[] { "CBSS GRANTS", "DSWD AICS TRUST" }, cfg.GetFundSourceOptions());
    }

    [Fact]
    public async Task Step6FundSource_DropdownValidation_EnforcesMonetaryAndConditionalOtherRequirements_WhileAllowingDrafts()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        var (clientId, intakeId) = await RegisterCompletedClientAsync(host, "Elena", "DavaoFundTest", new DateTime(1985, 5, 10));
        var draft = (await host.Intakes.GetVisitAsync(intakeId)).Value!;
        PopulateValidBaseFields(draft);

        // No automatic fund source pre-assigned on blank assistance entries
        Assert.Empty(draft.AssistanceEntries);
        var defaultNewRow = new AssistanceEntry();
        Assert.Equal("", defaultNewRow.FundSource);
        Assert.False(defaultNewRow.FundSourceIsOther);

        // Independent per-row selection: Row 1 uses CBSS GRANTS, Row 2 chooses Others with blank/whitespace text
        draft.AssistanceEntries = new List<AssistanceEntry>
        {
            new() { SortOrder = 0, Purpose = "Hospitalization", Amount = 3500m, FundSource = "CBSS GRANTS", FundSourceIsOther = false },
            new() { SortOrder = 1, Purpose = "Lab examination", Amount = 2500m, FundSource = "   ", FundSourceIsOther = true }
        };

        // Draft save succeeds cleanly while preserving "Others (Please specify)" state and clearing whitespace
        var savedDraft = await host.Intakes.SaveVisitAsync(draft, submitForReview: false);
        Assert.True(savedDraft.Success, savedDraft.Message);
        var reloadedDraft = (await host.Intakes.GetVisitAsync(intakeId)).Value!;
        Assert.Equal(2, reloadedDraft.AssistanceEntries.Count);
        Assert.Equal("CBSS GRANTS", reloadedDraft.AssistanceEntries[0].FundSource);
        Assert.False(reloadedDraft.AssistanceEntries[0].FundSourceIsOther);
        Assert.Equal("", reloadedDraft.AssistanceEntries[1].FundSource);
        Assert.True(reloadedDraft.AssistanceEntries[1].FundSourceIsOther);

        // Submission rejects blank/whitespace "Specify Other Fund Source"
        var blankOtherSub = await host.Intakes.SaveVisitAsync(reloadedDraft, submitForReview: true);
        Assert.False(blankOtherSub.Success);
        Assert.Contains(blankOtherSub.Errors, err => err.Contains("Specify Other Fund Source"));

        // Submission rejects saving the literal placeholder word "Others"
        reloadedDraft.AssistanceEntries[1].FundSource = "Others";
        var literalOtherSub = await host.Intakes.SaveVisitAsync(reloadedDraft, submitForReview: true);
        Assert.False(literalOtherSub.Success);
        Assert.Contains(literalOtherSub.Errors, err => err.Contains("cannot save 'Others'"));

        // Submission rejects monetary row left at "Select Fund Source" placeholder
        reloadedDraft.AssistanceEntries[1].FundSourceIsOther = false;
        reloadedDraft.AssistanceEntries[1].FundSource = "";
        var missingSelectSub = await host.Intakes.SaveVisitAsync(reloadedDraft, submitForReview: true);
        Assert.False(missingSelectSub.Success);
        Assert.Contains(missingSelectSub.Errors, err => err.Contains("Select a Fund Source"));

        // Specify actual custom fund source -> submits cleanly and persists exact specified name (NOT "Others")
        reloadedDraft.AssistanceEntries[1].FundSourceIsOther = true;
        reloadedDraft.AssistanceEntries[1].FundSource = "  Davao City LGU Trust Fund  ";
        var okSub = await host.Intakes.SaveVisitAsync(reloadedDraft, submitForReview: true);
        Assert.True(okSub.Success, okSub.Message);

        var focalView = (await host.Intakes.GetVisitAsync(intakeId)).Value!;
        Assert.Equal(2, focalView.AssistanceEntries.Count);
        Assert.Equal("CBSS GRANTS", focalView.AssistanceEntries[0].FundSource);
        Assert.False(focalView.AssistanceEntries[0].FundSourceIsOther);
        Assert.Equal("Davao City LGU Trust Fund", focalView.AssistanceEntries[1].FundSource);
        Assert.True(focalView.AssistanceEntries[1].FundSourceIsOther);

        // Case Details Visit History reflects both independent fund sources
        var detail = (await host.Clients.GetAsync(clientId)).Value!;
        var visitSummary = Assert.Single(detail.Visits);
        Assert.Contains("CBSS GRANTS", visitSummary.RecordedAssistanceSummary);
        Assert.Contains("Davao City LGU Trust Fund", visitSummary.RecordedAssistanceSummary);

        // Admin Intake Review preserves non-PII financial fund source details while masking names
        await host.LoginAdminAsync();
        var adminView = (await host.Intakes.GetVisitAsync(intakeId)).Value!;
        Assert.Equal("Davao City LGU Trust Fund", adminView.AssistanceEntries[1].FundSource);
        Assert.Contains("•", adminView.Information.FirstName);
    }

    [Fact]
    public async Task Step6FundSource_ReferralOnlyPreservesZeroRows_LegacyCustomValuesSurviveAcrossReportsAndAnalytics()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        // 1. Referral-only case with untouched blank placeholder row requires no amount or fund source
        var (refCid, refIntakeId) = await RegisterCompletedClientAsync(host, "Ramon", "ReferralOnly", new DateTime(1975, 2, 14), "Psychosocial support");
        var refDraft = (await host.Intakes.GetVisitAsync(refIntakeId)).Value!;
        PopulateValidBaseFields(refDraft);
        refDraft.Purpose.PurposeOfAssistance = "Social service referral only";
        refDraft.Purpose.IsMedicalCase = false;
        refDraft.Purpose.Diagnosis = "";
        refDraft.Purpose.OutrightCash = false;
        refDraft.Purpose.ReferralService = true;
        refDraft.Purpose.AmountNeeded = null;
        refDraft.Plan.MedicalAssistance = false;
        refDraft.Plan.Counseling = true;
        refDraft.Plan.OnwardReferral = true;
        refDraft.Plan.ReferredToOffice = "CSWDO Davao";
        refDraft.Plan.ReferralNotes = "Coordinated psychosocial support referral.";
        refDraft.AssistanceEntries = new List<AssistanceEntry>
        {
            new() { SortOrder = 0, Purpose = "", Amount = null, FundSource = "", FundSourceIsOther = false }
        };

        var refSubmit = await host.Intakes.SaveVisitAsync(refDraft, submitForReview: true);
        Assert.True(refSubmit.Success, refSubmit.Message);
        Assert.Empty(refSubmit.Value!.AssistanceEntries);

        // 2. Legacy custom FundSource value ("MAIP DOH Grant") without FundSourceIsOther flag is preserved without loss
        var (custCid, custIntakeId) = await RegisterCompletedClientAsync(host, "Lorna", "CustomSource", new DateTime(1990, 9, 3));
        var custDraft = (await host.Intakes.GetVisitAsync(custIntakeId)).Value!;
        PopulateValidBaseFields(custDraft);
        custDraft.AssistanceEntries = new List<AssistanceEntry>
        {
            new() { SortOrder = 0, Purpose = "Dialysis subsidy", Amount = 4500m, FundSource = "MAIP DOH Grant", FundSourceIsOther = false }
        };
        var custSubmit = await host.Intakes.SaveVisitAsync(custDraft, submitForReview: true);
        Assert.True(custSubmit.Success, custSubmit.Message);
        Assert.Equal("MAIP DOH Grant", custSubmit.Value!.AssistanceEntries[0].FundSource);

        // Returning visit preserves historical Visit 1 custom FundSource cleanly
        var v2Start = await host.Intakes.StartNewVisitForReturningClientAsync(custCid);
        Assert.True(v2Start.Success, v2Start.Message);
        var reloadedV1 = (await host.Intakes.GetVisitAsync(custIntakeId)).Value!;
        Assert.Equal("MAIP DOH Grant", reloadedV1.AssistanceEntries[0].FundSource);

        // Move custCid through formal referral -> InProgress -> Confirmed -> Closed so it becomes eligible for reporting
        Assert.True((await host.Referrals.CreateForVisitAsync(custCid, "SPMC Malasakit Center", host.Clock.Today, "Dialysis coordination", custIntakeId)).Success);
        Assert.True((await host.Cases.AdvanceAsync(custCid, CaseStatus.InProgress)).Success);
        Assert.True((await host.Clients.UpdateServiceHoursAsync(custCid, 3.0)).Success);
        Assert.True((await host.Cases.AdvanceAsync(custCid, CaseStatus.Confirmed)).Success);
        Assert.True((await host.Cases.CloseAsync(custCid)).Success);

        // Downstream Focal Report, Consolidated Report, Excel/PDF Export & Analytics operate seamlessly
        var currentPeriod = ReportsDateHelper.CurrentMonthlyPeriod(host.Clock.Today);
        var focalRep = await host.Reports.SaveDraftAsync(currentPeriod, "Submitted custom and CBSS fund source visits cleanly.");
        Assert.True(focalRep.Success, focalRep.Message);
        Assert.True((await host.Reports.SaveClientRemarksAsync(currentPeriod, custCid, "Verified MAIP DOH Grant support.")).Success);
        var focalSub = await host.Reports.SubmitAsync(currentPeriod, "Ready for admin consolidation.");
        Assert.True(focalSub.Success, focalSub.Message);
        Assert.True((await host.Exports.ExportFocalReportExcelAsync(currentPeriod)).Success);
        Assert.True((await host.Exports.ExportFocalReportPdfAsync(currentPeriod)).Success);

        await host.LoginAdminAsync();
        var cons = await host.Reports.GetConsolidatedAsync(new ConsolidatedQuery { Period = currentPeriod });
        Assert.True(cons.Success, cons.Message);
        Assert.True(cons.Value!.Totals.TotalAssistanceTransactions >= 1);
        Assert.True((await host.Exports.ExportConsolidatedExcelAsync(new ConsolidatedQuery { Period = currentPeriod })).Success);
        Assert.True((await host.Exports.ExportConsolidatedPdfAsync(new ConsolidatedQuery { Period = currentPeriod })).Success);
        Assert.True((await host.Dashboards.GetAdminAsync()).Success);
    }

    private static class ReportsDateHelper
    {
        public static string CurrentMonthlyPeriod(DateTime today) => today.ToString("MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture);
    }
}
