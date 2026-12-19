using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using UNAFinal.Core.Common;
using UNAFinal.Core.Data;
using UNAFinal.Core.Domain;
using UNAFinal.Core.Services;
using Xunit;

namespace UNAFinal.Tests;

public class NewIntakeModuleTests
{
    private static async Task CompleteAllDocumentsAsync(TestHost host, string clientId)
    {
        var clientRes = await host.Clients.GetAsync(clientId);
        Assert.True(clientRes.Success, clientRes.Message);
        foreach (var doc in clientRes.Value!.Documents)
        {
            var r = await host.Documents.SetCompleteAsync(clientId, doc.Id, true);
            Assert.True(r.Success, r.Message);
        }
    }

    private static IntakeForm MakeValidSixStepDraft(IntakeForm d, bool sameAsClient = true)
    {
        d.Visit.Office = "Field Office XI";
        d.Visit.VisitDate = new DateTime(2025, 10, 5);
        d.Visit.VisitTime = "09:15";
        d.Visit.Program = "AICS";
        d.Visit.ServiceLocation = "Onsite";
        d.Visit.ModeOfVisit = "Walk-in";

        d.Information.Barangay = "Matina Crossing";
        d.Information.CityMunicipality = "Davao City";
        d.Information.ProvinceDistrict = "Davao del Sur";
        d.Information.Region = "Region XI";
        d.Information.Occupation = "Vendor";
        d.Information.MonthlyIncome = 7500m;
        d.Information.HasPreviousDswdAssistance = false;

        d.Beneficiary.SameAsClient = sameAsClient;

        d.Purpose.PurposeOfAssistance = "Hospitalization bill assistance";
        d.Purpose.IsMedicalCase = true;
        d.Purpose.Diagnosis = "Dengue fever recovery";
        d.Purpose.OutrightCash = true;
        d.Purpose.AmountNeeded = 5000m;

        d.SectorClass.TargetSectors = new List<string> { "FHONA" };
        d.Assessment.ProblemPresented = "Client needs immediate medical support after hospitalization.";
        d.Assessment.SocialWorkerAssessment = "Eligible for CBSS assessment pending documentary confirmation.";

        d.Plan.MedicalAssistance = true;
        d.Consent.PrintedName = $"{d.Information.FirstName} {d.Information.LastName}".Trim();
        d.Consent.ConsentAcknowledged = true;
        d.Consent.VerificationMethod = "Signature";
        d.Consent.SignedFormReference = "FOXI-CONSENT-2025-001";
        d.Consent.InterviewerName = "Rosa Mae Santos";
        d.Consent.InterviewerSignatureConfirmed = true;
        return d;
    }

    [Fact]
    public async Task Test1_SelfApplyingClient_ReusesSingleIdentity_CountsIncomeOnce_AndAllowsNoPriorAid()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        var reg = await host.Intakes.RegisterAndStartVisitAsync(new StartNewClientIntakeRequest
        {
            FirstName = "Marites",
            LastName = "Dela Cruz",
            DateOfBirth = new DateTime(1985, 5, 10),
            Sex = "Female",
            CivilStatus = "Married",
            Address = "Matina Crossing, Davao City",
            ContactNumber = "09171234567",
            Sector = "Families in Need or at Risk",
            Concern = "Medical assistance",
            VisitDate = new DateTime(2025, 10, 5)
        });
        Assert.True(reg.Success, reg.Message);
        var (clientId, intakeId) = reg.Value;

        // Verify document verification is respected before submission
        var loaded = await host.Intakes.GetVisitAsync(intakeId);
        Assert.True(loaded.Success, loaded.Message);
        var draft = MakeValidSixStepDraft(loaded.Value!, sameAsClient: true);
        draft.Information.HasPreviousDswdAssistance = false;
        draft.PreviousAidEntries.Clear();
        draft.Information.MonthlyIncome = 12000m;

        var blockedByDocs = await host.Intakes.SaveVisitAsync(draft, submitForReview: true);
        Assert.False(blockedByDocs.Success);
        Assert.Equal(ErrorCode.InvalidState, blockedByDocs.Code);

        await CompleteAllDocumentsAsync(host, clientId);

        var submitted = await host.Intakes.SaveVisitAsync(draft, submitForReview: true);
        Assert.True(submitted.Success, submitted.Message);

        var saved = submitted.Value!;
        Assert.Equal(IntakeWorkflowStatus.SubmittedForReview, saved.Status);
        Assert.Equal(40, saved.Information.Age);
        Assert.True(saved.Beneficiary.SameAsClient);
        Assert.Equal("Marites", saved.Beneficiary.FirstName);
        Assert.Equal("Dela Cruz", saved.Beneficiary.LastName);
        Assert.Equal(40, saved.Beneficiary.Age);
        Assert.Empty(saved.PreviousAidEntries);

        // One person counted once in household monthly income
        Assert.Equal(12000m, IntakeCalculations.HouseholdMonthlyIncome(saved.Information, saved.Beneficiary, saved.FamilyMembers));
    }

    [Fact]
    public async Task Test2_ParentRepresentingChild_SavesSixFamilyAndSixAidRows_DraftAndResumePreserveOrderOnce()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        var reg = await host.Intakes.RegisterAndStartVisitAsync(new StartNewClientIntakeRequest
        {
            FirstName = "Lucas",
            LastName = "Reyes",
            DateOfBirth = new DateTime(2016, 8, 20),
            Sex = "Male",
            CivilStatus = "Single",
            Address = "Buhangin, Davao City",
            ContactNumber = "+639181112233",
            Sector = "Families in Need or at Risk",
            Concern = "Medical assistance",
            VisitDate = new DateTime(2025, 10, 5),
            Representative = new RepresentativeInfo
            {
                FirstName = "Elena",
                LastName = "Reyes",
                ContactNumber = "+639181112233",
                Relationship = "Mother"
            }
        });
        Assert.True(reg.Success, reg.Message);
        var (clientId, intakeId) = reg.Value;

        var draftRes = await host.Intakes.GetVisitAsync(intakeId);
        Assert.True(draftRes.Success);
        var draft = MakeValidSixStepDraft(draftRes.Value!, sameAsClient: false);

        draft.Information.DateOfBirth = new DateTime(1990, 3, 12);
        draft.Information.Sex = "Female";
        draft.Information.CivilStatus = "Married";
        draft.Information.MonthlyIncome = 8000m;

        draft.Beneficiary.SameAsClient = false;
        draft.Beneficiary.FirstName = "Lucas";
        draft.Beneficiary.LastName = "Reyes";
        draft.Beneficiary.DateOfBirth = new DateTime(2016, 8, 20);
        draft.Beneficiary.Sex = "Male";
        draft.Beneficiary.CivilStatus = "Single";
        draft.Beneficiary.MonthlyIncome = 0m;
        draft.Beneficiary.RelationshipToRepresentative = "Mother";

        draft.Information.HasPreviousDswdAssistance = true;
        draft.PreviousAidEntries = Enumerable.Range(1, 6).Select(idx => new PreviousAidEntry
        {
            SortOrder = idx - 1,
            Description = $"Prior Aid Entry {idx}",
            DateReceived = new DateTime(2024, idx, 15)
        }).ToList();

        // Include one blank trailing row to verify only populated rows are persisted
        draft.PreviousAidEntries.Add(new PreviousAidEntry { SortOrder = 6, Description = "   ", DateReceived = null });

        draft.FamilyMembers = Enumerable.Range(1, 6).Select(idx => new FamilyMember
        {
            SortOrder = idx - 1,
            Name = $"Family Member {idx}",
            Relationship = idx == 1 ? "Father" : "Sibling",
            Age = 10 + idx * 3,
            Occupation = idx == 1 ? "Driver" : "Student",
            Income = idx == 1 ? 6000m : 0m
        }).ToList();

        var saveDraft = await host.Intakes.SaveVisitAsync(draft, submitForReview: false);
        Assert.True(saveDraft.Success, saveDraft.Message);
        Assert.Equal(IntakeWorkflowStatus.Draft, saveDraft.Value!.Status);

        // Resume via ListDraftsAsync and GetVisitAsync
        var drafts = await host.Intakes.ListDraftsAsync();
        Assert.True(drafts.Success);
        Assert.Contains(drafts.Value!, d => d.Id == intakeId && d.Status == IntakeWorkflowStatus.Draft);

        var resumedRes = await host.Intakes.GetVisitAsync(intakeId);
        Assert.True(resumedRes.Success);
        var resumed = resumedRes.Value!;

        Assert.False(resumed.Beneficiary.SameAsClient);
        Assert.Equal("Elena", resumed.Information.FirstName);
        Assert.Equal("Lucas", resumed.Beneficiary.FirstName);
        Assert.Equal("Mother", resumed.Beneficiary.RelationshipToRepresentative);
        Assert.Equal("+639181112233", resumed.Information.MobileNumber);
        Assert.Equal(35, resumed.Information.Age);
        Assert.Equal(9, resumed.Beneficiary.Age);
        Assert.Equal(6, resumed.FamilyMembers.Count);
        Assert.Equal(6, resumed.PreviousAidEntries.Count);
        Assert.Equal(Enumerable.Range(1, 6).Select(i => $"Family Member {i}"), resumed.FamilyMembers.Select(f => f.Name));
        Assert.Equal(Enumerable.Range(1, 6).Select(i => $"Prior Aid Entry {i}"), resumed.PreviousAidEntries.Select(p => p.Description));
        Assert.Equal(14000m, IntakeCalculations.HouseholdMonthlyIncome(resumed.Information, resumed.Beneficiary, resumed.FamilyMembers));

        // Verify >= 20 row continuation capacity saves and reloads cleanly
        for (var idx = 7; idx <= 21; idx++)
        {
            resumed.FamilyMembers.Add(new FamilyMember { SortOrder = idx - 1, Name = $"Member {idx}", Relationship = "Relative", Age = 20 });
            resumed.PreviousAidEntries.Add(new PreviousAidEntry { SortOrder = idx - 1, Description = $"Aid {idx}", DateReceived = new DateTime(2023, 1, 1).AddDays(idx) });
        }
        var res21 = await host.Intakes.SaveVisitAsync(resumed, submitForReview: false);
        Assert.True(res21.Success, res21.Message);
        Assert.Equal(21, res21.Value!.FamilyMembers.Count);
        Assert.Equal(21, res21.Value!.PreviousAidEntries.Count);
    }

    [Fact]
    public async Task Test3_ReturningClient_SearchPreservesPcn_CreatesSeparateVisit_PreservesEarlierAssessment_AndBlocksDuplicates()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        var reg = await host.Intakes.RegisterAndStartVisitAsync(new StartNewClientIntakeRequest
        {
            FirstName = "Danilo",
            LastName = "Mendoza",
            DateOfBirth = new DateTime(1990, 2, 14),
            Sex = "Male",
            CivilStatus = "Married",
            Address = "Toril, Davao City",
            ContactNumber = "09195556677",
            Sector = "Families in Need or at Risk",
            Concern = "Medical assistance",
            VisitDate = new DateTime(2025, 9, 10)
        });
        Assert.True(reg.Success, reg.Message);
        var (clientId, visit1Id) = reg.Value;
        await CompleteAllDocumentsAsync(host, clientId);

        var assignedPcn = (await host.Clients.GetAsync(clientId)).Value!.Pcn;
        Assert.Equal(PcnRules.Generate(new DateTime(2025, 9, 10), clientId), assignedPcn);

        // Manual PCN entry rejected & duplicate Name+DOB blocked
        var manualPcnReg = await host.Intakes.RegisterAndStartVisitAsync(new StartNewClientIntakeRequest
        {
            Pcn = assignedPcn,
            FirstName = "Other",
            LastName = "Person",
            DateOfBirth = new DateTime(1980, 1, 1),
            Sex = "Male",
            CivilStatus = "Single",
            Address = "Davao",
            ContactNumber = "09170000001",
            Sector = "Families in Need or at Risk",
            Concern = "Food assistance"
        });
        Assert.False(manualPcnReg.Success);
        Assert.Equal(ErrorCode.Validation, manualPcnReg.Code);

        var dupNameDob = await host.Intakes.RegisterAndStartVisitAsync(new StartNewClientIntakeRequest
        {
            Pcn = "",
            FirstName = "Danilo",
            LastName = "Mendoza",
            DateOfBirth = new DateTime(1990, 2, 14),
            Sex = "Male",
            CivilStatus = "Married",
            Address = "Toril, Davao City",
            ContactNumber = "09195556677",
            Sector = "Families in Need or at Risk",
            Concern = "Medical assistance"
        });
        Assert.False(dupNameDob.Success);
        Assert.Equal(ErrorCode.Conflict, dupNameDob.Code);

        // Complete Visit 1 (QueueNumber no longer generated; IntakeCode and PCN identify visit and client)
        var v1 = (await host.Intakes.GetVisitAsync(visit1Id)).Value!;
        Assert.Equal("", v1.Visit.QueueNumber);
        Assert.StartsWith("INT-", v1.IntakeCode);
        MakeValidSixStepDraft(v1, sameAsClient: true);
        v1.Visit.VisitDate = new DateTime(2025, 9, 10);
        v1.Assessment.ProblemPresented = "Initial medical crisis assessment";
        v1.Assessment.SocialWorkerAssessment = "First visit social worker note";
        var v1Sub = await host.Intakes.SaveVisitAsync(v1, submitForReview: true);
        Assert.True(v1Sub.Success, v1Sub.Message);
        var visit1Code = v1Sub.Value!.IntakeCode;
        Assert.Equal(assignedPcn, v1Sub.Value.Visit.Pcn);

        // Search returning client by auto-generated PCN and by Name + DOB
        var searchByPcn = await host.Intakes.SearchReturningClientsAsync(assignedPcn);
        Assert.True(searchByPcn.Success);
        Assert.Single(searchByPcn.Value!, m => m.ClientId == clientId && m.Pcn == assignedPcn);

        var searchByNameDob = await host.Intakes.SearchReturningClientsAsync("Mendoza", new DateTime(1990, 2, 14));
        Assert.True(searchByNameDob.Success);
        Assert.Contains(searchByNameDob.Value!, m => m.ClientId == clientId);

        // Start Visit 2 -> receives its own Intake ID & preserves client's permanent PCN
        var visit2Res = await host.Intakes.StartNewVisitForReturningClientAsync(clientId);
        Assert.True(visit2Res.Success, visit2Res.Message);
        var v2 = visit2Res.Value!;
        Assert.NotEqual(visit1Id, v2.Id);
        Assert.NotEqual(visit1Code, v2.IntakeCode);
        Assert.Equal(visit1Id, v2.Visit.LinkedFromVisitId);
        Assert.Equal(assignedPcn, v2.Visit.Pcn);
        Assert.Equal("", v2.Visit.QueueNumber);
        Assert.Equal("Returning", v2.Visit.ClientType);

        MakeValidSixStepDraft(v2, sameAsClient: true);
        v2.Assessment.ProblemPresented = "Follow-up livelihood support";
        v2.Assessment.SocialWorkerAssessment = "Second visit independent assessment";
        var v2Save = await host.Intakes.SaveVisitAsync(v2, submitForReview: false);
        Assert.True(v2Save.Success, v2Save.Message);

        // Confirm Visit 1 was preserved untouched and ListVisitsAsync lists both
        var v1Reload = (await host.Intakes.GetVisitAsync(visit1Id)).Value!;
        Assert.Equal("Initial medical crisis assessment", v1Reload.Assessment.ProblemPresented);
        Assert.Equal("First visit social worker note", v1Reload.Assessment.SocialWorkerAssessment);

        var visits = await host.Intakes.ListVisitsAsync(clientId);
        Assert.True(visits.Success);
        Assert.Equal(2, visits.Value!.Count);
    }

    [Fact]
    public async Task Test4_ConditionalSelections_ValidateOthers_AndExcludeStaleHiddenDataWhenChanged()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        var reg = await host.Intakes.RegisterAndStartVisitAsync(new StartNewClientIntakeRequest
        {
            FirstName = "Lorna",
            LastName = "Bautista",
            DateOfBirth = new DateTime(1975, 4, 2),
            Sex = "Female",
            CivilStatus = "Widowed",
            Address = "Talomo, Davao City",
            ContactNumber = "09201112222",
            Sector = "Families in Need or at Risk",
            Concern = "Disaster-related assistance"
        });
        Assert.True(reg.Success, reg.Message);
        var (clientId, intakeId) = reg.Value;
        await CompleteAllDocumentsAsync(host, clientId);

        var draft = MakeValidSixStepDraft((await host.Intakes.GetVisitAsync(intakeId)).Value!, sameAsClient: true);
        draft.Crisis.HadRecentCrisis = true;
        draft.Crisis.Hospitalization = true;
        draft.Crisis.CrisisOther = true;
        draft.Crisis.OtherDetails = "Typhoon roof damage";

        draft.External.PhilHealth = true;
        draft.External.ExternalOther = true;
        draft.External.Other = "City Health Guarantee";

        draft.SectorClass.TargetSectors = new List<string> { "PWD" };
        draft.SectorClass.DisabilityTypes = new List<string> { "Physical Disability" };
        draft.SectorClass.Subcategories = new List<string> { "Below Minimum Wage Earner", "Others" };
        draft.SectorClass.BelowMinimumMonthlyIncome = 4500m;
        draft.SectorClass.Other = "Solo caregiver";

        draft.SixMonthIncomes[0].IsSelected = true;
        draft.SixMonthIncomes[0].Amount = 15000m;

        var savedFirst = await host.Intakes.SaveVisitAsync(draft, submitForReview: false);
        Assert.True(savedFirst.Success, savedFirst.Message);
        var current = savedFirst.Value!;
        Assert.Equal("Typhoon roof damage", current.Crisis.OtherDetails);
        Assert.Equal(4500m, current.SectorClass.BelowMinimumMonthlyIncome);
        Assert.Single(current.SectorClass.DisabilityTypes);

        // Toggle off conditionals WITHOUT manually clearing inner stale values, plus mark NotApplicable
        current.Crisis.HadRecentCrisis = false; // Hospitalization & OtherDetails should be excluded
        current.External.NotApplicable = true;  // PhilHealth, ExternalOther & Other should be excluded
        current.SectorClass.Subcategories = new List<string> { "Solo Parent" }; // removes BelowMinimumMonthlyIncome & Other
        current.SectorClass.TargetSectors = new List<string> { "FHONA" };
        current.SectorClass.ShowDisabilityTypes = false; // removes DisabilityTypes
        current.SixMonthIncomes[0].IsSelected = false; // removes 15000 from total and amount

        var savedAfterToggle = await host.Intakes.SaveVisitAsync(current, submitForReview: false);
        Assert.True(savedAfterToggle.Success, savedAfterToggle.Message);
        var cleaned = savedAfterToggle.Value!;

        Assert.False(cleaned.Crisis.Hospitalization);
        Assert.False(cleaned.Crisis.CrisisOther);
        Assert.Equal("", cleaned.Crisis.OtherDetails);
        Assert.True(cleaned.External.NotApplicable);
        Assert.False(cleaned.External.PhilHealth);
        Assert.False(cleaned.External.ExternalOther);
        Assert.Equal("", cleaned.External.Other);
        Assert.Null(cleaned.SectorClass.BelowMinimumMonthlyIncome);
        Assert.Equal("", cleaned.SectorClass.Other);
        Assert.Empty(cleaned.SectorClass.DisabilityTypes);
        Assert.Null(cleaned.SixMonthIncomes[0].Amount);
        Assert.Equal(0m, IntakeCalculations.SixMonthTotal(cleaned.SixMonthIncomes));

        // Verify Others without description fails submission
        cleaned.Crisis.HadRecentCrisis = true;
        cleaned.Crisis.CrisisOther = true;
        cleaned.Crisis.OtherDetails = "";
        var missingOthers = await host.Intakes.SaveVisitAsync(cleaned, submitForReview: true);
        Assert.False(missingOthers.Success);
        Assert.Contains(missingOthers.Errors, err => err.Contains("Recent Crisis"));
    }

    [Fact]
    public async Task Test5_SixMonthIncomeTotals_KeepRequestedAndAssistanceAmountsSeparate_AndRejectInvalidDates()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        var reg = await host.Intakes.RegisterAndStartVisitAsync(new StartNewClientIntakeRequest
        {
            FirstName = "Ramon",
            LastName = "Villanueva",
            DateOfBirth = new DateTime(1980, 11, 2),
            Sex = "Male",
            CivilStatus = "Married",
            Address = "Agdao, Davao City",
            ContactNumber = "+639175551234",
            Sector = "Families in Need or at Risk",
            Concern = "Medical assistance",
            VisitDate = new DateTime(2025, 10, 5)
        });
        Assert.True(reg.Success, reg.Message);
        var (clientId, intakeId) = reg.Value;
        await CompleteAllDocumentsAsync(host, clientId);

        var draft = MakeValidSixStepDraft((await host.Intakes.GetVisitAsync(intakeId)).Value!, sameAsClient: true);
        draft.Information.MonthlyIncome = 7000m;
        draft.Income.CombinedFamilyIncome = 9000m;

        // 42,000 wages (index 0) + 6,000 government transfers (index 4) = 48,000
        draft.SixMonthIncomes[0].IsSelected = true;
        draft.SixMonthIncomes[0].Amount = 42000m;
        draft.SixMonthIncomes[4].IsSelected = true;
        draft.SixMonthIncomes[4].Amount = 6000m;

        // Request amount 8,000 separate from assistance entry 5,000
        draft.Purpose.AmountNeeded = 8000m;
        draft.AssistanceEntries = new List<AssistanceEntry>
        {
            new() { SortOrder = 0, Purpose = "Medical bill assistance", Amount = 5000m, FundSource = "CBSS GRANTS" }
        };

        // Selected 6-month source missing amount must be flagged on submission
        draft.SixMonthIncomes[5].IsSelected = true;
        draft.SixMonthIncomes[5].Amount = null;
        var missingAmt = await host.Intakes.SaveVisitAsync(draft, submitForReview: true);
        Assert.False(missingAmt.Success);
        Assert.Contains(missingAmt.Errors, err => err.Contains("6-month amount"));

        draft.SixMonthIncomes[5].IsSelected = false;

        // Future DOB or prior aid date after visit date must be rejected
        draft.Information.DateOfBirth = new DateTime(2026, 1, 1);
        draft.Information.HasPreviousDswdAssistance = true;
        draft.PreviousAidEntries = new List<PreviousAidEntry>
        {
            new() { Description = "Future aid", DateReceived = new DateTime(2025, 11, 1) }
        };
        var invalidDates = await host.Intakes.SaveVisitAsync(draft, submitForReview: false);
        Assert.False(invalidDates.Success);
        Assert.Contains(invalidDates.Errors, err => err.Contains("birthdate cannot be after"));
        Assert.Contains(invalidDates.Errors, err => err.Contains("date cannot be after"));

        // Restore valid dates and submit
        draft.Information.DateOfBirth = new DateTime(1980, 11, 2);
        draft.Information.HasPreviousDswdAssistance = false;
        draft.PreviousAidEntries.Clear();

        var submitted = await host.Intakes.SaveVisitAsync(draft, submitForReview: true);
        Assert.True(submitted.Success, submitted.Message);

        var reloaded = (await host.Intakes.GetVisitAsync(intakeId)).Value!;
        Assert.Equal(48000m, IntakeCalculations.SixMonthTotal(reloaded.SixMonthIncomes));
        Assert.Equal(7000m, reloaded.Information.MonthlyIncome);
        Assert.Equal(9000m, reloaded.Income.CombinedFamilyIncome);
        Assert.Equal(8000m, reloaded.Purpose.AmountNeeded);
        Assert.Single(reloaded.AssistanceEntries);
        Assert.Equal(5000m, reloaded.AssistanceEntries[0].Amount);
        Assert.Equal("CBSS GRANTS", reloaded.AssistanceEntries[0].FundSource);
        Assert.Equal("+639175551234", reloaded.Information.MobileNumber);
    }

    [Fact]
    public async Task Test6_ReferralWithoutMoney_CreatesNoAutoApproval_BlocksUnauthorizedSignOff_AndAdminReviews()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        var reg = await host.Intakes.RegisterAndStartVisitAsync(new StartNewClientIntakeRequest
        {
            FirstName = "Corazon",
            LastName = "Aquino-Test",
            DateOfBirth = new DateTime(1968, 7, 15),
            Sex = "Female",
            CivilStatus = "Single",
            Address = "San Pedro, Davao City",
            ContactNumber = "09184445566",
            Sector = "Families in Need or at Risk",
            Concern = "Psychosocial support"
        });
        Assert.True(reg.Success, reg.Message);
        var (clientId, intakeId) = reg.Value;
        await CompleteAllDocumentsAsync(host, clientId);

        var draft = MakeValidSixStepDraft((await host.Intakes.GetVisitAsync(intakeId)).Value!, sameAsClient: true);
        draft.Purpose.IsMedicalCase = false;
        draft.Purpose.Diagnosis = "";
        draft.Purpose.OutrightCash = false;
        draft.Purpose.ReferralService = true;
        draft.Purpose.AmountNeeded = null;
        draft.Plan.MedicalAssistance = false;
        draft.Plan.Counseling = true;
        draft.Plan.OnwardReferral = true;
        draft.Plan.ReferredToOffice = "SPMC Social Service Department";
        draft.Plan.ReferralNotes = "Refer for indigent medical assistance assessment";
        draft.AssistanceEntries.Clear();

        // Even if someone tampers with Reviewer fields in memory before submit, submit clears them
        draft.Consent.ReviewerName = "Tampered Reviewer";
        draft.Consent.ReviewerSignatureConfirmed = true;

        var sub = await host.Intakes.SaveVisitAsync(draft, submitForReview: true);
        Assert.True(sub.Success, sub.Message);
        var submitted = sub.Value!;

        Assert.Equal(IntakeWorkflowStatus.SubmittedForReview, submitted.Status);
        Assert.NotNull(submitted.SubmittedAt);
        Assert.Null(submitted.ReviewedAt);
        Assert.Null(submitted.ReviewedById);
        Assert.Equal("", submitted.Consent.ReviewerName);
        Assert.False(submitted.Consent.ReviewerSignatureConfirmed);
        Assert.True(submitted.Plan.OnwardReferral);
        Assert.Empty(submitted.AssistanceEntries);
        Assert.Null(submitted.Purpose.AmountNeeded);

        // Unauthorized Focal Person cannot sign off review
        var focalSignOff = await host.Intakes.SignOffReviewAsync(intakeId, "FAKE-REF");
        Assert.False(focalSignOff.Success);
        Assert.Equal(ErrorCode.Forbidden, focalSignOff.Code);

        // Other Focal Person in different sector cannot even read client's intake
        await host.LoginFocalAsync("m.villanueva@una.dswd.gov.ph");
        var crossFocalGet = await host.Intakes.GetVisitAsync(intakeId);
        Assert.False(crossFocalGet.Success);
        Assert.Equal(ErrorCode.Forbidden, crossFocalGet.Code);

        // Administrator views masked names and signs off review
        await host.LoginAdminAsync();
        var adminView = await host.Intakes.GetVisitAsync(intakeId);
        Assert.True(adminView.Success, adminView.Message);
        Assert.StartsWith("C", adminView.Value!.Information.FirstName);
        Assert.Contains("•", adminView.Value!.Information.FirstName);
        Assert.DoesNotContain("Corazon", adminView.Value!.Information.FirstName);

        var adminSignOff = await host.Intakes.SignOffReviewAsync(intakeId, "FOXI-REV-2025-88");
        Assert.True(adminSignOff.Success, adminSignOff.Message);
        Assert.Equal(IntakeWorkflowStatus.Reviewed, adminSignOff.Value!.Status);
        Assert.Equal("FOXI-REV-2025-88", adminSignOff.Value!.Consent.ReviewerSignedFormReference);

        // Audit logs must not expose clinical answers such as referral notes or diagnoses
        await using var db = await host.DbFactory.CreateDbContextAsync();
        var auditDetails = await db.AuditEntries.Select(a => a.Description).ToListAsync();
        Assert.DoesNotContain(auditDetails, d => d.Contains("SPMC Social Service Department") || d.Contains("indigent"));
    }

    private sealed class TestDbFactory(DbContextOptions<UnaDbContext> options) : IDbContextFactory<UnaDbContext>
    {
        public UnaDbContext CreateDbContext() => new(options);
    }

    [Fact]
    public async Task LegacySchemaUpgrade_InitializeAsync_AllowsMultipleVisitsOnOlderDb()
    {
        var tempDb = Path.Combine(Path.GetTempPath(), $"una-legacy-upgrade-{Guid.NewGuid():N}.db");
        try
        {
            var opts = new DbContextOptionsBuilder<UnaDbContext>()
                .UseSqlite($"Data Source={tempDb}")
                .Options;
            var factory = new TestDbFactory(opts);

            // First create schema via EF to have valid Users/Clients, then downgrade Clients & IntakeForms to legacy v1 shape
            await using (var initDb = factory.CreateDbContext())
            {
                await initDb.Database.EnsureCreatedAsync();
                initDb.Users.Add(new User
                {
                    Name = "Admin",
                    Email = DatabaseSeeder.AdminEmail,
                    PasswordHash = "hash",
                    Role = UserRole.Administrator,
                    Position = "System Administrator",
                    CreatedAt = DateTime.UtcNow
                });
                await initDb.SaveChangesAsync();
            }

            await using (var conn = new SqliteConnection($"Data Source={tempDb}"))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    PRAGMA foreign_keys = OFF;
                    DROP INDEX IF EXISTS IX_Clients_Pcn;
                    ALTER TABLE Clients DROP COLUMN Pcn;
                    DROP TABLE IntakeForms;
                    CREATE TABLE "IntakeForms" (
                        "Id" INTEGER NOT NULL CONSTRAINT "PK_IntakeForms" PRIMARY KEY AUTOINCREMENT,
                        "ClientId" INTEGER NOT NULL,
                        "IsCompleted" INTEGER NOT NULL DEFAULT 0,
                        "CompletedAt" TEXT NULL,
                        "UpdatedAt" TEXT NOT NULL
                    );
                    CREATE UNIQUE INDEX "IX_IntakeForms_ClientId" ON "IntakeForms" ("ClientId");
                    PRAGMA foreign_keys = ON;
                    """;
                await cmd.ExecuteNonQueryAsync();
            }

            // InitializeAsync upgrades legacy schema idempotently
            await DatabaseSeeder.InitializeAsync(factory);
            await DatabaseSeeder.InitializeAsync(factory);

            await using var verifyDb = factory.CreateDbContext();
            var client = new Client
            {
                Pcn = "0001-UPG",
                FirstName = "Test",
                LastName = "Upgrade",
                FullName = "Test Upgrade",
                Age = 30,
                Sex = "Female",
                CivilStatus = "Single",
                Address = "Davao City",
                ContactNumber = "09171234567",
                Sector = "Families in Need or at Risk",
                Concern = "Medical assistance",
                RegisteredDate = new DateTime(2025, 10, 5),
                AssignedFocalPersonId = "U00001",
                Status = CaseStatus.ReadyForIntake,
                CreatedAt = DateTime.UtcNow
            };
            client.Intakes.Add(new IntakeForm { IntakeCode = "INT-1", UpdatedAt = DateTime.UtcNow });
            client.Intakes.Add(new IntakeForm { IntakeCode = "INT-2", UpdatedAt = DateTime.UtcNow });
            verifyDb.Clients.Add(client);
            await verifyDb.SaveChangesAsync();

            Assert.Equal(2, await verifyDb.IntakeForms.CountAsync(i => i.ClientId == client.Id));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (File.Exists(tempDb)) File.Delete(tempDb); } catch { }
        }
    }

    [Fact]
    public async Task AutoPopulation_FromRegistration_RetrievesAddressSectorConcernOfficeVisitTimeAndStaff()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginFocalAsync("j.aquino@una.dswd.gov.ph"); // Assigned sector: Persons with Disabilities

        var pwdClient = await host.Clients.RegisterAsync(new RegisterClientRequest
        {
            FirstName = "Rafael",
            MiddleName = "M.",
            LastName = "Torres",
            Age = 44,
            Sex = "Male",
            CivilStatus = "Married",
            Address = "123 Mabini St., Matina Crossing, Davao City",
            ContactNumber = "09171234567",
            Sector = "Persons with Disabilities",
            Concern = "Medical assistance",
            RegisteredDate = new DateTime(2025, 10, 5)
        });
        Assert.True(pwdClient.Success, pwdClient.Message);

        var loaded = await host.Intakes.GetAsync(pwdClient.Value!);
        Assert.True(loaded.Success, loaded.Message);
        var f = loaded.Value!;

        Assert.Equal("Field Office XI", f.Visit.Office);
        Assert.False(string.IsNullOrWhiteSpace(f.Visit.VisitTime));
        Assert.Equal("Jose Ramon Aquino", f.EncodedByName);
        Assert.Equal("123 Mabini St.", f.Information.HouseNumberStreet);
        Assert.Equal("Matina Crossing", f.Information.Barangay);
        Assert.Equal("Davao City", f.Information.CityMunicipality);
        Assert.Contains("PWD", f.SectorClass.TargetSectors);
        Assert.True(f.SectorClass.ShowDisabilityTypes);
        Assert.Equal("Medical assistance", f.Purpose.PurposeOfAssistance);
        Assert.Equal("Medical assistance", f.Assessment.ProblemPresented);

        // Representative registration populates separate beneficiary with parsed registration address
        var repClient = await host.Clients.RegisterAsync(new RegisterClientRequest
        {
            FirstName = "Marco",
            LastName = "Torres",
            Age = 10,
            Sex = "Male",
            CivilStatus = "Single",
            Address = "45 Bonifacio St., Buhangin, Davao City",
            ContactNumber = "09187654321",
            Sector = "Persons with Disabilities",
            Concern = "Educational assistance",
            RegisteredDate = new DateTime(2025, 10, 5),
            Representative = new RepresentativeInfo
            {
                FirstName = "Nadia",
                LastName = "Torres",
                Relationship = "Mother",
                ContactNumber = "09187654321"
            }
        });
        Assert.True(repClient.Success, repClient.Message);

        var repIntake = (await host.Intakes.GetAsync(repClient.Value!)).Value!;
        Assert.False(repIntake.Beneficiary.SameAsClient);
        Assert.Equal("Nadia", repIntake.Information.FirstName);
        Assert.Equal("Marco", repIntake.Beneficiary.FirstName);
        Assert.Equal("Mother", repIntake.Beneficiary.RelationshipToRepresentative);
        Assert.Equal("45 Bonifacio St.", repIntake.Beneficiary.HouseNumberStreet);
        Assert.Equal("Buhangin", repIntake.Beneficiary.Barangay);
        Assert.Equal("Davao City", repIntake.Beneficiary.CityMunicipality);
    }

    [Fact]
    public async Task ReturningClient_AutoRetrievesPriorAssistance_AllowsUnrecordedRows_AndEnforcesDocsOnResumedDraft()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        // Part 1: Resumed draft must still enforce document verification before submission
        var pendingReg = await host.Intakes.RegisterAndStartVisitAsync(new StartNewClientIntakeRequest
        {
            FirstName = "Teresa",
            LastName = "Navarro",
            DateOfBirth = new DateTime(1979, 6, 18),
            Sex = "Female",
            CivilStatus = "Widowed",
            Address = "Talomo, Davao City",
            ContactNumber = "09172223344",
            Sector = "Families in Need or at Risk",
            Concern = "Medical assistance",
            VisitDate = new DateTime(2025, 10, 5)
        });
        Assert.True(pendingReg.Success, pendingReg.Message);
        var (pendingClientId, pendingVisitId) = pendingReg.Value;

        var pendingDraft = MakeValidSixStepDraft((await host.Intakes.GetVisitAsync(pendingVisitId)).Value!);
        var savedPendingDraft = await host.Intakes.SaveVisitAsync(pendingDraft, submitForReview: false);
        Assert.True(savedPendingDraft.Success, savedPendingDraft.Message);

        var resumedPending = (await host.Intakes.GetVisitAsync(pendingVisitId)).Value!;
        var blockedSubmit = await host.Intakes.SaveVisitAsync(resumedPending, submitForReview: true);
        Assert.False(blockedSubmit.Success);
        Assert.Equal(ErrorCode.InvalidState, blockedSubmit.Code);

        await CompleteAllDocumentsAsync(host, pendingClientId);

        resumedPending.Information.HasPreviousDswdAssistance = true;
        resumedPending.PreviousAidEntries = new List<PreviousAidEntry>
        {
            new() { SortOrder = 0, Description = "DSWD Food Pack 2024", DateReceived = new DateTime(2024, 12, 10) }
        };
        resumedPending.AssistanceEntries = new List<AssistanceEntry>
        {
            new() { SortOrder = 0, Purpose = "Hospital Assistance", Amount = 5000m, FundSource = "CBSS GRANTS" }
        };
        var visit1Submitted = await host.Intakes.SaveVisitAsync(resumedPending, submitForReview: true);
        Assert.True(visit1Submitted.Success, visit1Submitted.Message);

        // Part 2: Returning visit auto-retrieves prior assistance records cleanly and lets staff add unrecorded rows
        var visit2Res = await host.Intakes.StartNewVisitForReturningClientAsync(pendingClientId);
        Assert.True(visit2Res.Success, visit2Res.Message);
        var visit2 = visit2Res.Value!;

        Assert.Equal(true, visit2.Information.HasPreviousDswdAssistance);
        Assert.Equal(2, visit2.PreviousAidEntries.Count);
        Assert.Contains(visit2.PreviousAidEntries, p => p.Description == "DSWD Food Pack 2024");
        Assert.Contains(visit2.PreviousAidEntries, p => p.Description == "Hospital Assistance (PHP 5,000.00)");

        // Staff adds an additional unrecorded prior assistance entry and submits Visit 2
        visit2.PreviousAidEntries.Add(new PreviousAidEntry
        {
            SortOrder = 2,
            Description = "Barangay Emergency Voucher",
            DateReceived = new DateTime(2025, 4, 2)
        });
        visit2.Purpose.PurposeOfAssistance = "Maintenance medicines";
        visit2.Purpose.IsMedicalCase = true;
        visit2.Purpose.Diagnosis = "Hypertension";
        visit2.SectorClass.TargetSectors = new List<string> { "FHONA" };
        visit2.Assessment.ProblemPresented = "Ongoing medical support";
        visit2.Assessment.SocialWorkerAssessment = "Verified returning client";
        visit2.Consent.PrintedName = "Teresa Navarro";
        visit2.Consent.ConsentAcknowledged = true;
        visit2.Consent.VerificationMethod = "Signature";
        visit2.Consent.InterviewerName = "Rosa Mae Santos";

        var visit2Sub = await host.Intakes.SaveVisitAsync(visit2, submitForReview: true);
        Assert.True(visit2Sub.Success, visit2Sub.Message);
        Assert.Equal(3, visit2Sub.Value!.PreviousAidEntries.Count);
    }

    [Fact]
    public async Task Step2_RecognizesRegisteredAddressAndIdentity_AutoFillsConsentPrintedName_AndPreservesManualSignOff()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        // Register with single-string address ("Davao City") — no comma split
        var reg = await host.Clients.RegisterAsync(new RegisterClientRequest
        {
            FirstName = "Rafael",
            MiddleName = "M.",
            LastName = "Torres",
            Age = 44,
            Sex = "Male",
            CivilStatus = "Married",
            Address = "Davao City",
            ContactNumber = "09171234567",
            Sector = "Families in Need or at Risk",
            Concern = "Medical assistance",
            RegisteredDate = new DateTime(2025, 10, 5)
        });
        Assert.True(reg.Success, reg.Message);
        await CompleteAllDocumentsAsync(host, reg.Value!);

        var loaded = (await host.Intakes.GetAsync(reg.Value!)).Value!;
        Assert.Equal("Davao City", loaded.Information.CompleteAddress);
        Assert.Equal(44, loaded.Information.Age);
        Assert.Equal("Rafael M. Torres", loaded.Consent.PrintedName);

        // Consent acknowledgment, verification method & social worker sign-off remain manual
        Assert.False(loaded.Consent.ConsentAcknowledged);
        Assert.Equal("None", loaded.Consent.VerificationMethod);
        Assert.False(loaded.Consent.InterviewerSignatureConfirmed);

        // Fill only missing intake sections (do NOT manually re-enter Step 2 fields or Consent.PrintedName)
        loaded.Information.HasPreviousDswdAssistance = false;
        loaded.Purpose.Diagnosis = "Post-surgery recovery";
        loaded.Assessment.SocialWorkerAssessment = "Verified registration identity.";
        loaded.Consent.InterviewerName = "Rosa Mae Santos";

        // Attempting submission without manual consent/verification still fails
        var missingManualConsent = await host.Intakes.SaveVisitAsync(loaded, submitForReview: true);
        Assert.False(missingManualConsent.Success);

        // Manually complete consent & verification, then submit WITHOUT altering Step 2 registered values
        loaded.Consent.ConsentAcknowledged = true;
        loaded.Consent.VerificationMethod = "Signature";

        var submitted = await host.Intakes.SaveVisitAsync(loaded, submitForReview: true);
        Assert.True(submitted.Success, submitted.Message);
        Assert.Equal("Rafael M. Torres", submitted.Value!.Consent.PrintedName);

        // Required-field validation must NOT be bypassed if registered address is cleared intentionally
        var reg2 = await host.Clients.RegisterAsync(new RegisterClientRequest
        {
            FirstName = "Clara",
            LastName = "Mendoza",
            Age = 33,
            Sex = "Female",
            CivilStatus = "Single",
            Address = "Davao City",
            ContactNumber = "09170001122",
            Sector = "Families in Need or at Risk",
            Concern = "Food assistance",
            RegisteredDate = new DateTime(2025, 10, 5)
        });
        await CompleteAllDocumentsAsync(host, reg2.Value!);
        var clearTest = (await host.Intakes.GetAsync(reg2.Value!)).Value!;
        clearTest.Information.CompleteAddress = "";
        clearTest.Information.Barangay = "";
        clearTest.Information.CityMunicipality = "";
        clearTest.Information.HasPreviousDswdAssistance = false;
        clearTest.Assessment.SocialWorkerAssessment = "Assessment";
        clearTest.Consent.ConsentAcknowledged = true;
        clearTest.Consent.VerificationMethod = "Thumbmark";
        clearTest.Consent.InterviewerName = "Rosa Mae Santos";

        var blocked = await host.Intakes.SaveVisitAsync(clearTest, submitForReview: true);
        Assert.False(blocked.Success);
        Assert.Contains(blocked.Errors, e => e.Contains("address", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ReturningClient_CarriesAllStep2Fields_AllowsDifferentRepOnDraft_WithoutOverwritingPriorVisit()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        var reg = await host.Clients.RegisterAsync(new RegisterClientRequest
        {
            FirstName = "Lucas",
            LastName = "Reyes",
            Age = 9,
            Sex = "Male",
            CivilStatus = "Single",
            Address = "12 Rizal St., Buhangin, Davao City, Davao del Sur, Region XI",
            ContactNumber = "+639181112233",
            Sector = "Families in Need or at Risk",
            Concern = "Medical assistance",
            RegisteredDate = new DateTime(2025, 10, 5),
            Representative = new RepresentativeInfo
            {
                FirstName = "Elena",
                LastName = "Reyes",
                Relationship = "Mother",
                ContactNumber = "+639181112233"
            }
        });
        Assert.True(reg.Success, reg.Message);
        await CompleteAllDocumentsAsync(host, reg.Value!);

        // Visit 1 submitted with Elena Reyes Sr.
        var v1 = (await host.Intakes.GetAsync(reg.Value!)).Value!;
        Assert.Equal("12 Rizal St., Buhangin, Davao City, Davao del Sur, Region XI", v1.Beneficiary.CompleteAddress);
        Assert.Equal("Buhangin", v1.Beneficiary.Barangay);
        Assert.Equal("Davao City", v1.Beneficiary.CityMunicipality);
        Assert.Equal("Davao del Sur", v1.Beneficiary.ProvinceDistrict);
        Assert.Equal("Region XI", v1.Beneficiary.Region);

        v1.Information.Extension = "Sr.";
        v1.Information.Sex = "Female";
        v1.Information.Age = 36;
        v1.Information.CivilStatus = "Married";
        v1.Information.Occupation = "Vendor";
        v1.Information.MonthlyIncome = 8500m;
        v1.Information.CompleteAddress = "12 Rizal St., Buhangin, Davao City, Davao del Sur, Region XI";
        v1.Information.HasPreviousDswdAssistance = false;
        v1.Purpose.Diagnosis = "Asthma flare-up";
        v1.Assessment.SocialWorkerAssessment = "Visit 1 completed";
        v1.Consent.PrintedName = IntakeService.ConfirmedSignerPrintedName(v1.Information);
        v1.Consent.ConsentAcknowledged = true;
        v1.Consent.VerificationMethod = "Signature";
        v1.Consent.InterviewerName = "Rosa Mae Santos";

        var v1Sub = await host.Intakes.SaveVisitAsync(v1, submitForReview: true);
        Assert.True(v1Sub.Success, v1Sub.Message);

        // Visit 2 carries all 17 Step 2 fields + auto-populates PrintedName, while keeping consent manual
        var v2Res = await host.Intakes.StartNewVisitForReturningClientAsync(reg.Value!);
        Assert.True(v2Res.Success, v2Res.Message);
        var v2 = v2Res.Value!;
        Assert.Equal("Sr.", v2.Information.Extension);
        Assert.Equal("Davao del Sur", v2.Beneficiary.ProvinceDistrict);
        Assert.Equal("Region XI", v2.Beneficiary.Region);
        Assert.Equal("Vendor", v2.Information.Occupation);
        Assert.Equal(8500m, v2.Information.MonthlyIncome);
        Assert.Equal("Mother", v2.Beneficiary.RelationshipToRepresentative);
        Assert.Equal("Elena Reyes Sr.", v2.Consent.PrintedName);
        Assert.False(v2.Consent.ConsentAcknowledged);
        Assert.Equal("None", v2.Consent.VerificationMethod);

        // Modify Draft Visit 2 with a different representative for this visit -> saved modifications must persist cleanly
        v2.Information.FirstName = "Pedro";
        v2.Information.LastName = "Reyes";
        v2.Information.Extension = "";
        v2.Information.Sex = "Male";
        v2.Information.Occupation = "Driver";
        v2.Beneficiary.RelationshipToRepresentative = "Father";
        v2.Consent.PrintedName = ""; // empty triggers automatic sync on SaveVisitAsync

        var v2Draft = await host.Intakes.SaveVisitAsync(v2, submitForReview: false);
        Assert.True(v2Draft.Success, v2Draft.Message);

        var resumedV2 = (await host.Intakes.GetVisitAsync(v2.Id)).Value!;
        Assert.Equal("Pedro", resumedV2.Information.FirstName);
        Assert.Equal("Driver", resumedV2.Information.Occupation);
        Assert.Equal("Father", resumedV2.Beneficiary.RelationshipToRepresentative);
        Assert.Equal("Pedro Reyes", resumedV2.Consent.PrintedName);

        // Visit 1 historical record stays untouched
        var reloadedV1 = (await host.Intakes.GetVisitAsync(v1Sub.Value!.Id)).Value!;
        Assert.Equal("Elena", reloadedV1.Information.FirstName);
        Assert.Equal("Vendor", reloadedV1.Information.Occupation);
        Assert.Equal("Mother", reloadedV1.Beneficiary.RelationshipToRepresentative);
    }
}
