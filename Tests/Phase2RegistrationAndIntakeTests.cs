using Microsoft.EntityFrameworkCore;
using UNAFinal.Core.Common;
using UNAFinal.Core.Data;
using UNAFinal.Core.Domain;
using UNAFinal.Core.Services;

namespace UNAFinal.Tests;

public class Phase2RegistrationAndIntakeTests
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

    private static void PopulateValidSubmissionFields(IntakeForm d, string interviewer, bool medical = false, bool funeral = false)
    {
        d.Visit.Office = "Field Office XI";
        d.Visit.Program = "AICS";
        d.Visit.ServiceLocation = "Onsite";
        d.Visit.ModeOfVisit = "Walk-in";
        d.Information.HasPreviousDswdAssistance = false;
        d.Purpose.PurposeOfAssistance = medical ? "Medical assistance" : (funeral ? "Funeral assistance" : "Food assistance");
        d.Purpose.IsMedicalCase = medical;
        d.Purpose.Diagnosis = medical ? "Chronic kidney disease stage 3" : "";
        d.Purpose.IsFuneralCase = funeral;
        d.Purpose.CauseOfDeath = funeral ? "Acute myocardial infarction" : "";
        if (d.SectorClass.TargetSectors.Count == 0)
            d.SectorClass.TargetSectors.Add("FHONA");
        d.Assessment.ProblemPresented = "Immediate household assistance needed.";
        d.Assessment.SocialWorkerAssessment = "Validated eligibility pending CBSS review.";
        d.Consent.ConsentAcknowledged = true;
        d.Consent.VerificationMethod = "Signature";
        d.Consent.InterviewerName = interviewer;
    }

    [Fact]
    public async Task DuplicatePcn_WithAndWithoutHyphens_AndDuringProfileUpdateAndIntakeSave_IsPrevented()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        var c1 = (await host.Clients.RegisterAsync(new RegisterClientRequest
        {
            FirstName = "Elena",
            LastName = "Navarro",
            DateOfBirth = new DateTime(1985, 2, 10),
            Sex = "Female",
            CivilStatus = "Married",
            Address = "Matina Crossing, Davao City, Davao del Sur, Region XI",
            ContactNumber = "09171112233",
            Sector = Lists.Sectors[0],
            Concern = "Medical assistance",
            RegisteredDate = new DateTime(2025, 10, 1)
        })).Value!;
        var c1Pcn = (await host.Clients.GetAsync(c1)).Value!.Pcn;
        Assert.Equal(PcnRules.Generate(new DateTime(2025, 10, 1), c1), c1Pcn);

        // Registering another client with a manually supplied PCN MUST fail validation (PCN is auto-generated only)
        var manualPcnAttempt = await host.Clients.RegisterAsync(new RegisterClientRequest
        {
            Pcn = c1Pcn.Replace("-", "", StringComparison.Ordinal),
            FirstName = "Marcos",
            LastName = "Soriano",
            DateOfBirth = new DateTime(1979, 5, 1),
            Sex = "Male",
            CivilStatus = "Single",
            Address = "Buhangin, Davao City, Davao del Sur, Region XI",
            ContactNumber = "09172223344",
            Sector = Lists.Sectors[0],
            Concern = "Food assistance",
            RegisteredDate = new DateTime(2025, 10, 1)
        });
        Assert.False(manualPcnAttempt.Success);
        Assert.Equal(ErrorCode.Validation, manualPcnAttempt.Code);

        // Register distinct second client cleanly -> auto-generates distinct PCN (QueueNumber is no longer generated)
        var c2 = (await host.Clients.RegisterAsync(new RegisterClientRequest
        {
            FirstName = "Marcos",
            LastName = "Soriano",
            DateOfBirth = new DateTime(1979, 5, 1),
            Sex = "Male",
            CivilStatus = "Single",
            Address = "Buhangin, Davao City, Davao del Sur, Region XI",
            ContactNumber = "09172223344",
            Sector = Lists.Sectors[0],
            Concern = "Food assistance",
            RegisteredDate = new DateTime(2025, 10, 1)
        })).Value!;
        var c2Pcn = (await host.Clients.GetAsync(c2)).Value!.Pcn;
        Assert.NotEqual(c1Pcn, c2Pcn);

        // Attempting to alter Client 2's PCN during UpdateProfileAsync MUST fail validation
        var updateTamper = await host.Clients.UpdateProfileAsync(c2, new UpdateClientProfileRequest
        {
            Pcn = c1Pcn.Replace("-", " ", StringComparison.Ordinal),
            FirstName = "Marcos",
            LastName = "Soriano",
            DateOfBirth = new DateTime(1979, 5, 1),
            Sex = "Male",
            CivilStatus = "Single",
            Address = "Buhangin, Davao City, Davao del Sur, Region XI",
            ContactNumber = "09172223344"
        });
        Assert.False(updateTamper.Success);
        Assert.Equal(ErrorCode.Validation, updateTamper.Code);

        // Re-saving Client 1's own profile with unchanged auto-generated PCN succeeds
        var selfUpdate = await host.Clients.UpdateProfileAsync(c1, new UpdateClientProfileRequest
        {
            Pcn = c1Pcn,
            FirstName = "Elena",
            LastName = "Navarro",
            DateOfBirth = new DateTime(1985, 2, 10),
            Sex = "Female",
            CivilStatus = "Married",
            Address = "Matina Crossing, Davao City, Davao del Sur, Region XI",
            ContactNumber = "09171112233"
        });
        Assert.True(selfUpdate.Success, selfUpdate.Message);
        Assert.Equal(c1Pcn, selfUpdate.Value!.Pcn);

        // Attempting to alter Client 2's PCN inside Intake Visit 1 MUST fail validation; QueueNumber stays unset
        var c2Intake = (await host.Intakes.GetAsync(c2)).Value!;
        Assert.Equal("", c2Intake.Visit.QueueNumber);
        c2Intake.Visit.Pcn = c1Pcn.Replace("-", "", StringComparison.Ordinal);
        var intakePcnTamper = await host.Intakes.SaveVisitAsync(c2Intake, submitForReview: false);
        Assert.False(intakePcnTamper.Success);
        Assert.Equal(ErrorCode.Validation, intakePcnTamper.Code);

        c2Intake.Visit.Pcn = c2Pcn;
        var cleanSave = await host.Intakes.SaveVisitAsync(c2Intake, submitForReview: false);
        Assert.True(cleanSave.Success, cleanSave.Message);
        Assert.Equal(c2Pcn, cleanSave.Value!.Visit.Pcn);
        Assert.Equal("", cleanSave.Value.Visit.QueueNumber);

        // Returning-client search still matches by auto-generated PCN even without hyphens
        var foundWithoutHyphens = (await host.Intakes.SearchReturningClientsAsync(c1Pcn.Replace("-", "", StringComparison.Ordinal))).Value!;
        Assert.Single(foundWithoutHyphens, m => m.ClientId == c1 && m.Pcn == c1Pcn);
    }

    [Fact]
    public async Task RegistrationToIntakeAutoPopulation_VerifiedCorrections_AndIncompleteDraftProtection()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        var cid = (await host.Clients.RegisterAsync(new RegisterClientRequest
        {
            FirstName = "Maria Clara",
            MiddleName = "Delos Santos",
            LastName = "De Guzman",
            Extension = "Jr.",
            DateOfBirth = new DateTime(1988, 6, 15),
            Sex = "Female",
            CivilStatus = "Single",
            HouseNumberStreet = "44 Rizal St.",
            Barangay = "Talomo",
            CityMunicipality = "Davao City",
            ProvinceDistrict = "Davao del Sur",
            Region = "Region XI",
            ContactNumber = "+63 917-444-5566",
            Sector = Lists.Sectors[0],
            Concern = "Food assistance",
            RegisteredDate = new DateTime(2025, 10, 1)
        })).Value!;

        var intake = (await host.Intakes.GetAsync(cid)).Value!;
        Assert.True(intake.Beneficiary.SameAsClient);
        Assert.Equal("Maria Clara", intake.Information.FirstName);
        Assert.Equal("Delos Santos", intake.Information.MiddleName);
        Assert.Equal("De Guzman", intake.Information.LastName);
        Assert.Equal("Jr.", intake.Information.Extension);
        Assert.Equal("44 Rizal St.", intake.Information.HouseNumberStreet);
        Assert.Equal("Talomo", intake.Information.Barangay);
        Assert.Equal("Davao City", intake.Information.CityMunicipality);
        Assert.Equal("Davao del Sur", intake.Information.ProvinceDistrict);
        Assert.Equal("Region XI", intake.Information.Region);
        Assert.Equal("+639174445566", intake.Information.MobileNumber);
        Assert.Equal(37, intake.Information.Age);

        // Saving an incomplete draft with modified Name / Sex / DOB=null must NOT unintentionally overwrite verified client profile
        intake.Information.FirstName = "Temporary Draft Name";
        intake.Information.Sex = "";
        intake.Information.DateOfBirth = null;
        intake.Information.Age = null;
        var incompleteDraft = await host.Intakes.SaveVisitAsync(intake, submitForReview: false);
        Assert.True(incompleteDraft.Success, incompleteDraft.Message);

        var detailAfterIncompleteDraft = (await host.Clients.GetAsync(cid)).Value!;
        Assert.Equal("Maria Clara", detailAfterIncompleteDraft.FirstName);
        Assert.Equal("Female", detailAfterIncompleteDraft.Sex);
        Assert.Equal(new DateTime(1988, 6, 15), detailAfterIncompleteDraft.DateOfBirth);

        // Direct verified profile update refreshes un-submitted draft while preserving auto-generated PCN & future submitted snapshots
        var generatedPcn = detailAfterIncompleteDraft.Pcn;
        var directUpdate = await host.Clients.UpdateProfileAsync(cid, new UpdateClientProfileRequest
        {
            Pcn = generatedPcn,
            FirstName = "Maria Luisa",
            MiddleName = "Delos Santos",
            LastName = "De Guzman",
            Extension = "II",
            DateOfBirth = new DateTime(1988, 6, 15),
            Sex = "Female",
            CivilStatus = "Married",
            HouseNumberStreet = "99 Bonifacio St.",
            Barangay = "Buhangin",
            CityMunicipality = "Davao City",
            ProvinceDistrict = "Davao del Sur",
            Region = "Region XI",
            ContactNumber = "09185556677"
        });
        Assert.True(directUpdate.Success, directUpdate.Message);
        Assert.Equal("Maria Luisa Delos Santos De Guzman II", directUpdate.Value!.DisplayName);

        // Confirmed submission updates Client profile (FirstName, Extension, CivilStatus, Address components)
        await CompleteAllDocumentsAsync(host, cid);
        var loaded = (await host.Intakes.GetAsync(cid)).Value!;
        loaded.Information.FirstName = "Maria Luisa";
        loaded.Information.Extension = "III";
        loaded.Information.Sex = "Female";
        loaded.Information.CivilStatus = "Widowed";
        loaded.Information.DateOfBirth = new DateTime(1988, 6, 15);
        loaded.Information.HouseNumberStreet = "77 Quimpo Blvd.";
        loaded.Information.Barangay = "Matina Crossing";
        loaded.Information.CityMunicipality = "Davao City";
        loaded.Information.ProvinceDistrict = "Davao del Sur";
        loaded.Information.Region = "Region XI";
        loaded.Information.CompleteAddress = "77 Quimpo Blvd., Matina Crossing, Davao City, Davao del Sur, Region XI";
        PopulateValidSubmissionFields(loaded, "Rosa Mae Santos");

        var v1Submitted = await host.Intakes.SaveVisitAsync(loaded, submitForReview: true);
        Assert.True(v1Submitted.Success, v1Submitted.Message);
        var syncedClient = (await host.Clients.GetAsync(cid)).Value!;
        Assert.Equal("Maria Luisa", syncedClient.FirstName);
        Assert.Equal("III", syncedClient.Extension);
        Assert.Equal("Widowed", syncedClient.CivilStatus);
        Assert.Equal("77 Quimpo Blvd.", syncedClient.HouseNumberStreet);
        Assert.Equal("Matina Crossing", syncedClient.Barangay);

        // Further UpdateProfileAsync must NOT modify Visit 1 submitted historical snapshot
        var laterUpdate = await host.Clients.UpdateProfileAsync(cid, new UpdateClientProfileRequest
        {
            Pcn = generatedPcn,
            FirstName = "Maria Luisa",
            MiddleName = "Delos Santos",
            LastName = "De Guzman",
            Extension = "IV",
            DateOfBirth = new DateTime(1988, 6, 15),
            Sex = "Female",
            CivilStatus = "Widowed",
            Address = "100 McArthur Hwy., Toril, Davao City, Davao del Sur, Region XI",
            ContactNumber = "09185556677"
        });
        Assert.True(laterUpdate.Success, laterUpdate.Message);

        var visit1Historical = (await host.Intakes.GetVisitAsync(v1Submitted.Value!.Id)).Value!;
        Assert.Equal("III", visit1Historical.Information.Extension);
        Assert.Equal("77 Quimpo Blvd., Matina Crossing, Davao City, Davao del Sur, Region XI", visit1Historical.Information.CompleteAddress);

        // Returning Visit 2 automatically pulls updated authoritative Client profile
        var visit2 = (await host.Intakes.StartNewVisitForReturningClientAsync(cid)).Value!;
        Assert.Equal("IV", visit2.Information.Extension);
        Assert.Equal("100 McArthur Hwy., Toril, Davao City, Davao del Sur, Region XI", visit2.Information.CompleteAddress);
        Assert.True(visit2.Beneficiary.SameAsClient);
    }

    [Fact]
    public async Task OptionalSeparateBeneficiary_AndRepresentativeChangesAcrossVisits_NeverOverwriteClientOrHistory()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        // Register child client with authorized representative
        var cid = (await host.Clients.RegisterAsync(new RegisterClientRequest
        {
            FirstName = "Junior",
            LastName = "Alcantara",
            Extension = "Jr.",
            DateOfBirth = new DateTime(2015, 4, 10),
            Sex = "Male",
            CivilStatus = "Single",
            Address = "10 Jacinto St., Poblacion, Davao City, Davao del Sur, Region XI",
            ContactNumber = "09171119999",
            Sector = Lists.Sectors[3],
            Concern = "Educational assistance",
            RegisteredDate = new DateTime(2025, 9, 15),
            Representative = new RepresentativeInfo
            {
                FirstName = "Maria",
                LastName = "Alcantara",
                Extension = "Sr.",
                Relationship = "Mother",
                ContactNumber = "09171119998"
            }
        })).Value!;
        await CompleteAllDocumentsAsync(host, cid);

        // Visit 1: Separate beneficiary checked by default because rep was registered
        var v1 = (await host.Intakes.GetAsync(cid)).Value!;
        Assert.False(v1.Beneficiary.SameAsClient);
        Assert.Equal("Maria", v1.Information.FirstName);
        Assert.Equal("Sr.", v1.Information.Extension);
        Assert.Equal("Junior", v1.Beneficiary.FirstName);
        Assert.Equal("Jr.", v1.Beneficiary.Extension);
        Assert.Equal("Mother", v1.Beneficiary.RelationshipToRepresentative);

        v1.Information.Sex = "Female";
        v1.Information.CivilStatus = "Married";
        v1.Information.DateOfBirth = new DateTime(1987, 5, 1);
        v1.Information.CompleteAddress = "10 Jacinto St., Poblacion, Davao City, Davao del Sur, Region XI";
        v1.Beneficiary.RelationshipToRepresentative = "Mother";
        PopulateValidSubmissionFields(v1, "Rosa Mae Santos");
        var v1Sub = await host.Intakes.SaveVisitAsync(v1, submitForReview: true);
        Assert.True(v1Sub.Success, v1Sub.Message);

        // Verified Client remains Junior Alcantara (NEVER overwritten by Maria!)
        var clientAfterV1 = (await host.Clients.GetAsync(cid)).Value!;
        Assert.Equal("Junior", clientAfterV1.FirstName);
        Assert.Equal("Maria Alcantara Sr.", clientAfterV1.RepresentativeName);

        // Visit 2: Switch to a DIFFERENT representative (Father Pedro Alcantara) and verify Visit 1 keeps Maria
        var v2 = (await host.Intakes.StartNewVisitForReturningClientAsync(cid)).Value!;
        Assert.False(v2.Beneficiary.SameAsClient);
        v2.Information.FirstName = "Pedro";
        v2.Information.LastName = "Alcantara";
        v2.Information.Extension = "";
        v2.Information.Sex = "Male";
        v2.Information.DateOfBirth = new DateTime(1985, 8, 20);
        v2.Information.MobileNumber = "09178887766";
        v2.Beneficiary.RelationshipToRepresentative = "Father";
        PopulateValidSubmissionFields(v2, "Rosa Mae Santos");
        v2.Consent.PrintedName = "Pedro Alcantara";
        var v2Sub = await host.Intakes.SaveVisitAsync(v2, submitForReview: true);
        Assert.True(v2Sub.Success, v2Sub.Message);

        var v1Check = (await host.Intakes.GetVisitAsync(v1Sub.Value!.Id)).Value!;
        Assert.Equal("Maria", v1Check.Information.FirstName);
        Assert.Equal("Mother", v1Check.Beneficiary.RelationshipToRepresentative);
        Assert.Equal("Junior", (await host.Clients.GetAsync(cid)).Value!.FirstName);

        // Visit 3: Uncheck "Has a separate beneficiary" -> client applying for themselves;
        // stale separate beneficiary values must NOT remain and Visits 1-2 keep historical representative records!
        var v3 = (await host.Intakes.StartNewVisitForReturningClientAsync(cid)).Value!;
        v3.Beneficiary.SameAsClient = true;
        v3.Information.FirstName = "Junior";
        v3.Information.LastName = "Alcantara";
        v3.Information.Extension = "Jr.";
        v3.Information.Sex = "Male";
        v3.Information.CivilStatus = "Single";
        v3.Information.DateOfBirth = new DateTime(2015, 4, 10);
        v3.Information.CompleteAddress = "10 Jacinto St., Poblacion, Davao City, Davao del Sur, Region XI";
        v3.Information.MobileNumber = "09171119999";
        v3.Beneficiary.RelationshipToRepresentative = "Uncle"; // stale value from separate mode must be replaced on save
        v3.Beneficiary.FirstName = "StalePerson";
        PopulateValidSubmissionFields(v3, "Rosa Mae Santos");
        v3.Consent.PrintedName = "Junior Alcantara Jr.";
        var v3Sub = await host.Intakes.SaveVisitAsync(v3, submitForReview: true);
        Assert.True(v3Sub.Success, v3Sub.Message);

        Assert.Equal("Self", v3Sub.Value!.Beneficiary.RelationshipToRepresentative);
        Assert.Equal("Junior", v3Sub.Value!.Beneficiary.FirstName);
        Assert.Equal("", (await host.Clients.GetAsync(cid)).Value!.RepresentativeName);

        // Historical Visit 1 & Visit 2 representatives MUST still exist intact
        Assert.Equal("Maria", (await host.Intakes.GetVisitAsync(v1Sub.Value!.Id)).Value!.Information.FirstName);
        Assert.Equal("Pedro", (await host.Intakes.GetVisitAsync(v2Sub.Value!.Id)).Value!.Information.FirstName);
    }

    [Fact]
    public async Task UnknownBirthdate_WithValidReportedAge_WorksConsistentlyForClientAndBeneficiary()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        var cid = (await host.Clients.RegisterAsync(new RegisterClientRequest
        {
            FirstName = "Teresita",
            LastName = "Magsaysay",
            BirthdateUnknown = true,
            Age = 68,
            Sex = "Female",
            CivilStatus = "Widowed",
            Address = "Toril, Davao City, Davao del Sur, Region XI",
            ContactNumber = "09176665544",
            Sector = Lists.Sectors[0],
            Concern = "Medical assistance",
            RegisteredDate = new DateTime(2025, 10, 1)
        })).Value!;
        await CompleteAllDocumentsAsync(host, cid);

        var draft = (await host.Intakes.GetAsync(cid)).Value!;
        Assert.True(draft.Information.BirthdateUnknown);
        Assert.Null(draft.Information.DateOfBirth);
        Assert.Equal(68, draft.Information.ReportedAge);

        // Switch to separate beneficiary who also has BirthdateUnknown + valid ReportedAge
        draft.Beneficiary.SameAsClient = false;
        draft.Beneficiary.FirstName = "Mateo";
        draft.Beneficiary.LastName = "Magsaysay";
        draft.Beneficiary.BirthdateUnknown = true;
        draft.Beneficiary.ReportedAge = 72;
        draft.Beneficiary.Sex = "Male";
        draft.Beneficiary.CivilStatus = "Widowed";
        draft.Beneficiary.CompleteAddress = "Toril, Davao City, Davao del Sur, Region XI";
        draft.Beneficiary.RelationshipToRepresentative = "Spouse";
        PopulateValidSubmissionFields(draft, "Rosa Mae Santos", medical: true);

        var sub = await host.Intakes.SaveVisitAsync(draft, submitForReview: true);
        Assert.True(sub.Success, sub.Message);
        Assert.Null(sub.Value!.Information.DateOfBirth);
        Assert.Equal(68, sub.Value!.Information.Age);
        Assert.Null(sub.Value!.Beneficiary.DateOfBirth);
        Assert.Equal(72, sub.Value!.Beneficiary.Age);
    }

    [Fact]
    public async Task DocumentReadinessDisplay_UncheckingPreIntake_ConfigurableSectorDocs_AndAdvancedStatusPreservation()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        // 1. Default fallback checklist (unconfirmed sector rules) displays 5/5 -> Ready for Intake, 4/5 -> Pending Documents
        var cid = (await host.Clients.RegisterAsync(new RegisterClientRequest
        {
            FirstName = "Lina",
            LastName = "Bautista",
            DateOfBirth = new DateTime(1990, 3, 15),
            Sex = "Female",
            CivilStatus = "Single",
            Address = "Agdao, Davao City, Davao del Sur, Region XI",
            ContactNumber = "09173334455",
            Sector = Lists.Sectors[0],
            Concern = "Food assistance",
            RegisteredDate = new DateTime(2025, 10, 1)
        })).Value!;

        var docs = (await host.Documents.GetChecklistAsync(cid)).Value!;
        Assert.Equal(5, docs.Count);
        await CompleteAllDocumentsAsync(host, cid);
        Assert.Equal(CaseStatus.ReadyForIntake, (await host.Clients.GetAsync(cid)).Value!.EffectiveStatus);

        // Uncheck 1 document BEFORE intake -> displayed EffectiveStatus returns PendingDocuments (4/5)
        await host.Documents.SetCompleteAsync(cid, docs[0].Id, false);
        var uncheckedPreIntake = (await host.Clients.GetAsync(cid)).Value!;
        Assert.Equal(4, uncheckedPreIntake.DocumentsComplete);
        Assert.Equal(CaseStatus.PendingDocuments, uncheckedPreIntake.EffectiveStatus);

        // Re-check -> returns ReadyForIntake (5/5) and submit intake + refer
        await host.Documents.SetCompleteAsync(cid, docs[0].Id, true);
        var intake = (await host.Intakes.GetAsync(cid)).Value!;
        PopulateValidSubmissionFields(intake, "Rosa Mae Santos");
        Assert.True((await host.Intakes.SaveVisitAsync(intake, submitForReview: true)).Success);
        Assert.True((await host.Referrals.CreateAsync(cid, "CSWDO", new DateTime(2025, 10, 2), "Referral note")).Success);

        // Unchecking a doc after advancing to Referred MUST NOT reset Referred status (while still blocking AdvanceAsync)
        await host.Documents.SetCompleteAsync(cid, docs[0].Id, false);
        var referredDetail = (await host.Clients.GetAsync(cid)).Value!;
        Assert.Equal(CaseStatus.Referred, referredDetail.Status);
        Assert.Equal(CaseStatus.Referred, referredDetail.EffectiveStatus);
        Assert.Equal(ErrorCode.InvalidState, (await host.Cases.AdvanceAsync(cid, CaseStatus.InProgress)).Code);

        // Close case cleanly and verify Closed protection on DocumentService & ClientService.UpdateProfileAsync
        await host.Documents.SetCompleteAsync(cid, docs[0].Id, true);
        Assert.True((await host.Cases.AdvanceAsync(cid, CaseStatus.InProgress)).Success);
        Assert.True((await host.Cases.AdvanceAsync(cid, CaseStatus.Confirmed)).Success);
        Assert.True((await host.Cases.CloseAsync(cid)).Success);
        Assert.Equal(ErrorCode.InvalidState, (await host.Documents.SetCompleteAsync(cid, docs[0].Id, false)).Code);
        Assert.Equal(ErrorCode.InvalidState, (await host.Clients.UpdateProfileAsync(cid, new UpdateClientProfileRequest
        {
            FirstName = "Lina", LastName = "Bautista", DateOfBirth = new DateTime(1990, 3, 15),
            Sex = "Female", CivilStatus = "Single", Address = "Agdao, Davao City", ContactNumber = "09173334455"
        })).Code);

        // 2. Configurable sector-specific requirements without inventing official defaults
        var config = host.Get<IntakeOfficeConfig>();
        Assert.False(config.HasConfirmedSectorDocuments(Lists.Sectors[2]));
        config.SectorDocumentRequirements[Lists.Sectors[2]] = new[] { "PWD ID Card", "Medical Certificate" };
        Assert.True(config.HasConfirmedSectorDocuments(Lists.Sectors[2]));

        await host.Auth.LogoutAsync();
        await host.LoginFocalAsync("j.aquino@una.dswd.gov.ph");
        var pwdCid = (await host.Clients.RegisterAsync(new RegisterClientRequest
        {
            FirstName = "Rico",
            LastName = "Valdez",
            DateOfBirth = new DateTime(1984, 7, 20),
            Sex = "Male",
            CivilStatus = "Single",
            Address = "Buhangin, Davao City, Davao del Sur, Region XI",
            ContactNumber = "09179991122",
            Sector = Lists.Sectors[2],
            Concern = "Medical assistance",
            RegisteredDate = new DateTime(2025, 10, 1)
        })).Value!;

        var pwdDocs = (await host.Documents.GetChecklistAsync(pwdCid)).Value!;
        Assert.Equal(new[] { "PWD ID Card", "Medical Certificate" }, pwdDocs.Select(d => d.Name).ToArray());
        await host.Documents.SetCompleteAsync(pwdCid, pwdDocs[0].Id, true);
        Assert.Equal(CaseStatus.PendingDocuments, (await host.Clients.GetAsync(pwdCid)).Value!.Status);
        await host.Documents.SetCompleteAsync(pwdCid, pwdDocs[1].Id, true);
        Assert.Equal(CaseStatus.ReadyForIntake, (await host.Clients.GetAsync(pwdCid)).Value!.Status);
    }

    [Fact]
    public async Task PartialAssistanceRows_ConditionalMedicalFuneralAndReferralValidation_AndLegacyAlignment()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        var cid = (await host.Clients.RegisterAsync(new RegisterClientRequest
        {
            FirstName = "Nicanor",
            LastName = "Tolentino",
            DateOfBirth = new DateTime(1977, 1, 12),
            Sex = "Male",
            CivilStatus = "Married",
            Address = "Panacan, Davao City, Davao del Sur, Region XI",
            ContactNumber = "09178881122",
            Sector = Lists.Sectors[0],
            Concern = "Food assistance",
            RegisteredDate = new DateTime(2025, 10, 1)
        })).Value!;
        await CompleteAllDocumentsAsync(host, cid);

        // Save Draft preserves partial assistance rows while dropping completely empty rows
        var draft = (await host.Intakes.GetAsync(cid)).Value!;
        PopulateValidSubmissionFields(draft, "Rosa Mae Santos");
        draft.AssistanceEntries = new List<AssistanceEntry>
        {
            new() { SortOrder = 0, Purpose = "Medical bill support", Amount = null, FundSource = "" },
            new() { SortOrder = 1, Purpose = "  ", Amount = null, FundSource = "" }
        };
        var savedPartial = await host.Intakes.SaveVisitAsync(draft, submitForReview: false);
        Assert.True(savedPartial.Success, savedPartial.Message);
        Assert.Single(savedPartial.Value!.AssistanceEntries);

        // Submission rejects partial assistance row missing amount/fund source, OR missing purpose
        var badSub1 = await host.Intakes.SaveVisitAsync(savedPartial.Value!, submitForReview: true);
        Assert.False(badSub1.Success);
        Assert.Contains(badSub1.Errors, e => e.Contains("Partial assistance row"));

        savedPartial.Value!.AssistanceEntries[0] = new AssistanceEntry { Purpose = "", Amount = 3000m, FundSource = "CBSS GRANTS" };
        var badSub2 = await host.Intakes.SaveVisitAsync(savedPartial.Value!, submitForReview: true);
        Assert.False(badSub2.Success);
        Assert.Contains(badSub2.Errors, e => e.Contains("Purpose of Assistance"));

        // Conditional funeral case requires CauseOfDeath; unchecking excludes inactive CauseOfDeath/Diagnosis
        savedPartial.Value!.AssistanceEntries.Clear();
        savedPartial.Value!.Purpose.IsFuneralCase = true;
        savedPartial.Value!.Purpose.CauseOfDeath = "";
        savedPartial.Value!.Purpose.IsMedicalCase = false;
        savedPartial.Value!.Purpose.Diagnosis = "ShouldBeCleared";
        var missingCause = await host.Intakes.SaveVisitAsync(savedPartial.Value!, submitForReview: true);
        Assert.False(missingCause.Success);
        Assert.Contains(missingCause.Errors, e => e.Contains("Cause of death"));

        // Non-medical / non-funeral referral with NO cash rows succeeds cleanly, excluding inactive diagnosis & cause of death
        savedPartial.Value!.Purpose.IsFuneralCase = false;
        savedPartial.Value!.Plan.OnwardReferral = true;
        savedPartial.Value!.Plan.ReferredToOffice = "CSWDO Toril";
        savedPartial.Value!.Plan.ReferralNotes = "Coordinated food assistance referral";
        var nonMoneySub = await host.Intakes.SaveVisitAsync(savedPartial.Value!, submitForReview: true);
        Assert.True(nonMoneySub.Success, nonMoneySub.Message);
        Assert.Equal("", nonMoneySub.Value!.Purpose.Diagnosis);
        Assert.Equal("", nonMoneySub.Value!.Purpose.CauseOfDeath);

        // Verify aligned legacy SaveAsync rejects funeral case without CauseOfDeath, and allows non-medical without Diagnosis
        var legCid = (await host.Clients.RegisterAsync(new RegisterClientRequest
        {
            FirstName = "Perla",
            LastName = "Domingo",
            BirthdateUnknown = true,
            Age = 55,
            Sex = "Female",
            CivilStatus = "Widowed",
            Address = "Davao City",
            ContactNumber = "09174443322",
            Sector = Lists.Sectors[0],
            Concern = "Food assistance",
            RegisteredDate = new DateTime(2025, 10, 1)
        })).Value!;
        await CompleteAllDocumentsAsync(host, legCid);
        var legIntake = (await host.Intakes.GetAsync(legCid)).Value!;
        legIntake.Assessment.SocialWorkerAssessment = "Verified food relief.";
        legIntake.Plan.Interviewer = "Rosa Mae Santos";
        legIntake.Purpose.Diagnosis = "";
        legIntake.Purpose.IsMedicalCase = false;
        legIntake.Purpose.IsFuneralCase = true;
        var legMissingFuneral = await host.Intakes.SaveAsync(legCid, legIntake, complete: true);
        Assert.False(legMissingFuneral.Success);
        Assert.Contains(legMissingFuneral.Errors, e => e.Contains("cause of death", StringComparison.OrdinalIgnoreCase));

        legIntake.Purpose.IsFuneralCase = false;
        var legFoodOk = await host.Intakes.SaveAsync(legCid, legIntake, complete: true);
        Assert.True(legFoodOk.Success, legFoodOk.Message);
    }
}
