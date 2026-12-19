using Microsoft.EntityFrameworkCore;
using UNAFinal.Core.Common;
using UNAFinal.Core.Data;
using UNAFinal.Core.Domain;
using UNAFinal.Core.Services;

namespace UNAFinal.Tests;

public class DataConsistencyAndValidationTests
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

    [Fact]
    public async Task Phase1_CentralizedRegistration_SupportsPcnDob_AndEnforcesDuplicateRulesWithStaffVerification()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        // 1. Register client via New Client (ClientService.RegisterAsync) -> auto-generates zero-padded PCN & DOB
        var req1 = new RegisterClientRequest
        {
            FirstName = "Rosa Mae",
            MiddleName = "Dela Cruz",
            LastName = "Santos",
            DateOfBirth = new DateTime(1992, 4, 15),
            Sex = "Female",
            CivilStatus = "Married",
            Address = "24 Bonifacio St., Matina Crossing, Davao City, Davao del Sur, Region XI",
            ContactNumber = "0917-555-8899",
            Sector = Lists.Sectors[0],
            Concern = "Medical assistance",
            RegisteredDate = new DateTime(2025, 10, 5)
        };
        var res1 = await host.Clients.RegisterAsync(req1);
        Assert.True(res1.Success, res1.Message);

        var detail = (await host.Clients.GetAsync(res1.Value!)).Value!;
        Assert.Equal(PcnRules.Generate(new DateTime(2025, 10, 5), res1.Value!), detail.Pcn);
        Assert.StartsWith("0011-", detail.Pcn);
        Assert.Equal("Rosa Mae", detail.FirstName);
        Assert.Equal("Dela Cruz", detail.MiddleName);
        Assert.Equal("Santos", detail.LastName);
        Assert.Equal(33, detail.Age);
        Assert.Equal("09175558899", detail.ContactNumber);
        Assert.Equal(new DateTime(1992, 4, 15), detail.DateOfBirth);
        Assert.False(detail.BirthdateUnknown);

        // 2. Manual PCN entry rejected during registration across ClientService and IntakeService
        var manualPcnAttempt = await host.Clients.RegisterAsync(new RegisterClientRequest
        {
            Pcn = detail.Pcn,
            FirstName = "Another",
            LastName = "Person",
            Age = 40,
            Sex = "Male",
            CivilStatus = "Single",
            Address = "Toril, Davao City",
            ContactNumber = "09181112222",
            Sector = Lists.Sectors[0],
            Concern = "Food assistance",
            RegisteredDate = new DateTime(2025, 10, 5)
        });
        Assert.False(manualPcnAttempt.Success);
        Assert.Equal(ErrorCode.Validation, manualPcnAttempt.Code);

        // 3. Name + Age match when birthdate is unknown returns PotentialDuplicate requiring verification
        var registerAgeOnly = await host.Clients.RegisterAsync(new RegisterClientRequest
        {
            Pcn = "",
            FirstName = "Miguel",
            LastName = "Bautista",
            BirthdateUnknown = true,
            Age = 50,
            Sex = "Male",
            CivilStatus = "Widowed",
            Address = "Agdao, Davao City",
            ContactNumber = "09193334444",
            Sector = Lists.Sectors[0],
            Concern = "Food assistance",
            RegisteredDate = new DateTime(2025, 10, 5)
        });
        Assert.True(registerAgeOnly.Success, registerAgeOnly.Message);

        var potentialDup = await host.Clients.RegisterAsync(new RegisterClientRequest
        {
            Pcn = "",
            FirstName = "Miguel",
            LastName = "Bautista",
            BirthdateUnknown = true,
            Age = 50,
            Sex = "Male",
            CivilStatus = "Single",
            Address = "Toril, Davao City",
            ContactNumber = "09197778888",
            Sector = Lists.Sectors[0],
            Concern = "Medical assistance",
            RegisteredDate = new DateTime(2025, 10, 5)
        });
        Assert.False(potentialDup.Success);
        Assert.Equal(ErrorCode.Conflict, potentialDup.Code);
        Assert.True(potentialDup.RequiresDuplicateConfirmation);
        Assert.Single(potentialDup.DuplicateMatches);
        Assert.Equal(registerAgeOnly.Value, potentialDup.DuplicateMatches[0].ClientId);

        // Once staff verifies distinct individual, confirmation permits creating separate client record
        var confirmedSeparate = await host.Clients.RegisterAsync(new RegisterClientRequest
        {
            Pcn = "",
            FirstName = "Miguel",
            LastName = "Bautista",
            BirthdateUnknown = true,
            Age = 50,
            Sex = "Male",
            CivilStatus = "Single",
            Address = "Toril, Davao City",
            ContactNumber = "09197778888",
            Sector = Lists.Sectors[0],
            Concern = "Medical assistance",
            RegisteredDate = new DateTime(2025, 10, 5),
            ConfirmPotentialDuplicate = true
        });
        Assert.True(confirmedSeparate.Success, confirmedSeparate.Message);
        Assert.NotEqual(registerAgeOnly.Value, confirmedSeparate.Value);

        // 4. Shared IntakeService validation rejects invalid future VisitDate and concern > 500 chars
        var badIntakeReg = await host.Intakes.RegisterAndStartVisitAsync(new StartNewClientIntakeRequest
        {
            FirstName = "Test",
            LastName = "Invalid",
            Age = 25,
            Sex = "Female",
            CivilStatus = "Single",
            Address = "Davao City",
            ContactNumber = "09171234567",
            Sector = Lists.Sectors[0],
            Concern = new string('x', 501),
            VisitDate = new DateTime(2025, 10, 6) // after FakeClock.Today (2025-10-05)
        });
        Assert.False(badIntakeReg.Success);
        Assert.Equal(ErrorCode.Validation, badIntakeReg.Code);
    }

    [Fact]
    public async Task Phase2_CompoundNames_MobileNormalization_AddressUpdates_AndHistoricalVisitProtection()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        var reg = await host.Intakes.RegisterAndStartVisitAsync(new StartNewClientIntakeRequest
        {
            FirstName = "Juan Carlos",
            MiddleName = "De Los Reyes",
            LastName = "San Pedro",
            DateOfBirth = new DateTime(1988, 3, 20),
            Sex = "Male",
            CivilStatus = "Married",
            Address = "10 Quirino Ave., Poblacion, Davao City, Davao del Sur, Region XI",
            ContactNumber = "+63 917-222-3333",
            Sector = Lists.Sectors[0],
            Concern = "Medical assistance",
            VisitDate = new DateTime(2025, 10, 1)
        });
        Assert.True(reg.Success, reg.Message);
        var (clientId, visit1Id) = reg.Value;
        await CompleteAllDocumentsAsync(host, clientId);

        var detail = (await host.Clients.GetAsync(clientId)).Value!;
        Assert.Equal("Juan Carlos", detail.FirstName);
        Assert.Equal("De Los Reyes", detail.MiddleName);
        Assert.Equal("San Pedro", detail.LastName);
        Assert.Equal("+639172223333", detail.ContactNumber);

        // Submit Visit 1 with initial address
        var v1 = (await host.Intakes.GetVisitAsync(visit1Id)).Value!;
        Assert.True(v1.Beneficiary.SameAsClient);
        Assert.Equal("Juan Carlos", v1.Information.FirstName);
        Assert.Equal("De Los Reyes", v1.Information.MiddleName);
        Assert.Equal("San Pedro", v1.Information.LastName);

        v1.Information.MobileNumber = "0917-222-3333"; // with hyphens -> must normalize on save
        v1.Information.HasPreviousDswdAssistance = false;
        v1.Purpose.Diagnosis = "Post-op medication";
        v1.Assessment.SocialWorkerAssessment = "Verified Visit 1.";
        v1.Consent.ConsentAcknowledged = true;
        v1.Consent.VerificationMethod = "Signature";
        v1.Consent.InterviewerName = "Rosa Mae Santos";

        var v1Saved = await host.Intakes.SaveVisitAsync(v1, submitForReview: true);
        Assert.True(v1Saved.Success, v1Saved.Message);
        Assert.Equal("09172223333", v1Saved.Value!.Information.MobileNumber);
        Assert.Equal("Rosa Mae Santos", v1Saved.Value!.Plan.Interviewer); // centralized sync

        // Start Visit 2 and update address & contact -> Visit 1 historical snapshot stays intact
        var v2Res = await host.Intakes.StartNewVisitForReturningClientAsync(clientId);
        Assert.True(v2Res.Success, v2Res.Message);
        var v2 = v2Res.Value!;
        Assert.Equal("Juan Carlos", v2.Information.FirstName);
        Assert.Equal("De Los Reyes", v2.Information.MiddleName);
        Assert.Equal("San Pedro", v2.Information.LastName);

        v2.Information.HouseNumberStreet = "88 Acacia St.";
        v2.Information.Barangay = "Toril";
        v2.Information.CityMunicipality = "Davao City";
        v2.Information.ProvinceDistrict = "Davao del Sur";
        v2.Information.Region = "Region XI";
        v2.Information.CompleteAddress = AddressHelper.Compose(
            v2.Information.HouseNumberStreet, v2.Information.Barangay,
            v2.Information.CityMunicipality, v2.Information.ProvinceDistrict, v2.Information.Region);
        v2.Information.MobileNumber = "+63 918-999-0000";

        var v2Saved = await host.Intakes.SaveVisitAsync(v2, submitForReview: false);
        Assert.True(v2Saved.Success, v2Saved.Message);

        var updatedDetail = (await host.Clients.GetAsync(clientId)).Value!;
        Assert.Equal("88 Acacia St., Toril, Davao City, Davao del Sur, Region XI", updatedDetail.Address);
        Assert.Equal("+639189990000", updatedDetail.ContactNumber);

        var v1Historical = (await host.Intakes.GetVisitAsync(visit1Id)).Value!;
        Assert.Equal("10 Quirino Ave., Poblacion, Davao City, Davao del Sur, Region XI", v1Historical.Information.CompleteAddress);
        Assert.Equal("09172223333", v1Historical.Information.MobileNumber);
    }

    [Fact]
    public async Task Phase3_UnknownBirthdate_PartialDraftRows_SeparateBeneficiary_AndStrictValidation()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        var reg = await host.Clients.RegisterAsync(new RegisterClientRequest
        {
            FirstName = "Emilio",
            LastName = "Gomez",
            BirthdateUnknown = true,
            Age = 67,
            Sex = "Male",
            CivilStatus = "Widowed",
            Address = "Buhangin, Davao City",
            ContactNumber = "09171110000",
            Sector = Lists.Sectors[0],
            Concern = "Food assistance",
            RegisteredDate = new DateTime(2025, 10, 1)
        });
        Assert.True(reg.Success, reg.Message);
        await CompleteAllDocumentsAsync(host, reg.Value!);

        var draft = (await host.Intakes.GetAsync(reg.Value!)).Value!;
        Assert.True(draft.Information.BirthdateUnknown);
        Assert.Null(draft.Information.DateOfBirth);
        Assert.Equal(67, draft.Information.ReportedAge);

        // Partial family composition row (no name yet) & partial prior aid row must survive Save Draft,
        // while a completely empty trailing row is dropped
        draft.Information.HasPreviousDswdAssistance = true;
        draft.PreviousAidEntries = new List<PreviousAidEntry>
        {
            new() { SortOrder = 0, Description = "Food pack prior aid", DateReceived = null },
            new() { SortOrder = 1, Description = " ", DateReceived = null }
        };
        draft.FamilyMembers = new List<FamilyMember>
        {
            new() { SortOrder = 0, Name = "", Relationship = "Spouse", Age = 64, Occupation = "Vendor", Income = 2500m },
            new() { SortOrder = 1, Name = " ", Relationship = "", Age = null, Occupation = "", Income = null }
        };

        var savedDraft = await host.Intakes.SaveVisitAsync(draft, submitForReview: false);
        Assert.True(savedDraft.Success, savedDraft.Message);
        Assert.Single(savedDraft.Value!.PreviousAidEntries);
        Assert.Single(savedDraft.Value!.FamilyMembers);
        Assert.Equal("Spouse", savedDraft.Value!.FamilyMembers[0].Relationship);

        // Validation enforces selected TargetSectors even when Categories is already populated
        var invalidSubmit = savedDraft.Value!;
        invalidSubmit.SectorClass.TargetSectors.Clear();
        invalidSubmit.Visit.Office = "Invalid Office";
        invalidSubmit.Assessment.SocialWorkerAssessment = "Valid assessment";
        invalidSubmit.Consent.ConsentAcknowledged = true;
        invalidSubmit.Consent.VerificationMethod = "Thumbmark";
        invalidSubmit.Consent.InterviewerName = "Rosa Mae Santos";

        var badRes = await host.Intakes.SaveVisitAsync(invalidSubmit, submitForReview: true);
        Assert.False(badRes.Success);
        Assert.Contains(badRes.Errors, e => e.Contains("Target Sector"));
        Assert.Contains(badRes.Errors, e => e.Contains("authorized Office"));
        Assert.Contains(badRes.Errors, e => e.Contains("family composition row needs a full name"));

        // Separate beneficiary requires Beneficiary.CivilStatus & RelationshipToRepresentative
        invalidSubmit.Visit.Office = "Field Office XI";
        invalidSubmit.SectorClass.TargetSectors = new List<string> { "SC" };
        invalidSubmit.PreviousAidEntries[0].DateReceived = new DateTime(2025, 1, 15);
        invalidSubmit.FamilyMembers[0].Name = "Lucia Gomez";
        invalidSubmit.Beneficiary.SameAsClient = false;
        invalidSubmit.Beneficiary.FirstName = "Emilio";
        invalidSubmit.Beneficiary.LastName = "Gomez";
        invalidSubmit.Beneficiary.Sex = "Male";
        invalidSubmit.Beneficiary.BirthdateUnknown = true;
        invalidSubmit.Beneficiary.ReportedAge = 67;
        invalidSubmit.Beneficiary.CivilStatus = ""; // missing
        invalidSubmit.Beneficiary.RelationshipToRepresentative = "Nephew";

        var badBen = await host.Intakes.SaveVisitAsync(invalidSubmit, submitForReview: true);
        Assert.False(badBen.Success);
        Assert.Contains(badBen.Errors, e => e.Contains("Beneficiary civil status is required"));

        // Fix separate beneficiary & submit without DOB (unknown birthdate allowed cleanly)
        invalidSubmit.Beneficiary.CivilStatus = "Widowed";
        var submitted = await host.Intakes.SaveVisitAsync(invalidSubmit, submitForReview: true);
        Assert.True(submitted.Success, submitted.Message);
        Assert.True(submitted.Value!.Information.BirthdateUnknown);
        Assert.Equal(67, submitted.Value!.Beneficiary.Age);
    }

    [Fact]
    public async Task Phase4_DatabaseSeederRegionXi_DynamicPeriods_AndMmDdYyyyDatesAreConsistent()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        await using var db = await host.DbFactory.CreateDbContextAsync();
        var intakes = await db.IntakeForms.AsNoTracking()
            .Include(i => i.FamilyMembers)
            .Include(i => i.IncomeSources)
            .ToListAsync();
        var clientsById = await db.Clients.AsNoTracking().ToDictionaryAsync(c => c.Id);

        var intakeService = host.Intakes;
        foreach (var intake in intakes.Where(i => i.Status == IntakeWorkflowStatus.SubmittedForReview))
        {
            var client = clientsById[intake.ClientId];
            Assert.Contains("Region XI", client.Address);
            Assert.DoesNotContain("Quezon City", client.Address);
            Assert.Equal(client.Address, intake.Beneficiary.CompleteAddress);

            var validationErrors = IntakeService.ValidateCommon(intake, intake.Visit.VisitDate, host.Clock.Today);
            validationErrors.AddRange(intakeService.ValidateSixStepSubmission(intake, client));
            Assert.Empty(validationErrors);
        }

        // Dynamic period generator covers current year 2026 & seeded 2025
        var periods2026 = ReportPeriods.List(new DateTime(2026, 12, 19));
        Assert.Contains("December 2026", periods2026);
        Assert.Contains("June 2026", periods2026);
        Assert.Contains("Q4 2026", periods2026);
        Assert.Contains("Q2 2026", periods2026);
        Assert.Contains("September 2025", periods2026);
        Assert.Contains("Q3 2025", periods2026);

        // Date display helper formats MM/dd/yyyy consistently
        Assert.Equal("12/19/2026", DateDisplay.Date(new DateTime(2026, 12, 19)));
        Assert.Equal("—", DateDisplay.Date((DateTime?)null));
    }
}
