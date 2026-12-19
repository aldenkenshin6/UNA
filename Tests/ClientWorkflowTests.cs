using Microsoft.EntityFrameworkCore;
using UNAFinal.Core.Common;
using UNAFinal.Core.Domain;
using UNAFinal.Core.Services;

namespace UNAFinal.Tests;

public class ClientWorkflowTests
{
    private static RegisterClientRequest SampleClient(RepresentativeInfo? rep = null) => new()
    {
        FirstName = "Juan",
        MiddleName = "Dela",
        LastName = "Vega",
        Age = rep is null ? 34 : 9,
        Sex = "Male",
        CivilStatus = "Single",
        Address = "123 Mabini St., Brgy. Poblacion, Quezon City",
        ContactNumber = "09171234567",
        Sector = Lists.Sectors[0],
        Concern = "Medical assistance",
        RegisteredDate = new DateTime(2025, 10, 1),
        Representative = rep
    };

    [Fact]
    public async Task Client_Registration_With_Representative_Uses_Beneficiary_As_Client_And_Preserves_Representative()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        var rep = new RepresentativeInfo
        {
            FirstName = "Elena",
            LastName = "Vega",
            Relationship = "Mother",
            ContactNumber = "09187654321"
        };
        var res = await host.Clients.RegisterAsync(SampleClient(rep));
        Assert.True(res.Success, res.Message);

        var detail = await host.Clients.GetAsync(res.Value!);
        Assert.True(detail.Success);
        Assert.Equal("Juan Dela Vega", detail.Value!.DisplayName);
        Assert.Equal("Elena Vega", detail.Value.RepresentativeName);
        Assert.Equal(CaseStatus.PendingDocuments, detail.Value.Status);
        Assert.Equal(Lists.RequiredDocuments.Length, detail.Value.DocumentsTotal);

        var intake = await host.Intakes.GetAsync(res.Value!);
        Assert.True(intake.Success);
        Assert.Equal("Elena", intake.Value!.Information.FirstName);
        Assert.Equal("Juan", intake.Value.Beneficiary.FirstName);
        Assert.Equal("Mother", intake.Value.Beneficiary.RelationshipToRepresentative);
    }

    [Fact]
    public async Task Full_Case_Lifecycle_And_Invalid_Transition_Rejection()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        // 1. Register -> Pending Documents
        var reg = await host.Clients.RegisterAsync(SampleClient());
        Assert.True(reg.Success, reg.Message);
        var id = reg.Value!;

        // Cannot skip directly to InProgress or Closed
        Assert.Equal(ErrorCode.InvalidState, (await host.Cases.AdvanceAsync(id, CaseStatus.InProgress)).Code);
        Assert.Equal(ErrorCode.InvalidState, (await host.Cases.CloseAsync(id)).Code);
        Assert.Equal(ErrorCode.InvalidState, (await host.Referrals.CreateAsync(id, "DOH", host.Clock.Today, "")).Code);

        // 2. Partial document completion keeps Pending Documents; all complete moves to Ready for Intake
        var docs = (await host.Documents.GetChecklistAsync(id)).Value!;
        for (var i = 0; i < docs.Count - 1; i++)
        {
            var st = await host.Documents.SetCompleteAsync(id, docs[i].Id, true);
            Assert.Equal(CaseStatus.PendingDocuments, st.Value);
        }
        var finalDoc = await host.Documents.SetCompleteAsync(id, docs[^1].Id, true);
        Assert.Equal(CaseStatus.ReadyForIntake, finalDoc.Value);

        // Cannot refer before intake is completed
        var prematureRef = await host.Referrals.CreateAsync(id, "DOH Malasakit Center", host.Clock.Today, "Urgent");
        Assert.Equal(ErrorCode.InvalidState, prematureRef.Code);

        // 3. Intake persistence (draft + completion)
        var intake = (await host.Intakes.GetAsync(id)).Value!;
        intake.Information.Barangay = "Poblacion";
        intake.Information.CityMunicipality = "Quezon City";
        intake.Purpose.Diagnosis = "Post-surgery medication";
        intake.Assessment.SocialWorkerAssessment = "Eligible for CBSS medical assistance.";
        intake.Plan.Interviewer = "Rosa Mae Santos";
        intake.FamilyMembers.Add(new FamilyMember { Name = "Maria Vega", Relationship = "Spouse", Age = 32, Occupation = "Vendor", Income = 5000 });
        intake.IncomeSources.Add(new IncomeSource { Source = "Vending", Amount = 5000 });

        var saveIntake = await host.Intakes.SaveAsync(id, intake, complete: true);
        Assert.True(saveIntake.Success, saveIntake.Message);

        var reloadedIntake = (await host.Intakes.GetAsync(id)).Value!;
        Assert.True(reloadedIntake.IsCompleted);
        Assert.Single(reloadedIntake.FamilyMembers);
        Assert.Single(reloadedIntake.IncomeSources);

        // Unchecking a document after Ready for Intake must NOT move status backward,
        // yet document verification must re-block progression until all required documents are complete again.
        await host.Documents.SetCompleteAsync(id, docs[0].Id, false);
        Assert.Equal(CaseStatus.ReadyForIntake, (await host.Clients.GetAsync(id)).Value!.Status);
        var blockedByMissingDoc = await host.Referrals.CreateAsync(id, "DOH Malasakit Center", host.Clock.Today, "Endorsed for medicines");
        Assert.False(blockedByMissingDoc.Success);
        Assert.Equal(ErrorCode.InvalidState, blockedByMissingDoc.Code);

        // Re-complete missing document to proceed
        await host.Documents.SetCompleteAsync(id, docs[0].Id, true);

        // 4. Referral creation -> Referred
        var refRes = await host.Referrals.CreateAsync(id, "DOH Malasakit Center", host.Clock.Today, "Endorsed for medicines");
        Assert.True(refRes.Success, refRes.Message);
        Assert.Equal(CaseStatus.Referred, (await host.Clients.GetAsync(id)).Value!.Status);

        // 5. Communications & service-hour validation
        Assert.Equal(ErrorCode.Validation, (await host.Clients.UpdateServiceHoursAsync(id, -1)).Code);
        Assert.True((await host.Clients.UpdateServiceHoursAsync(id, 4.5)).Success);
        Assert.True((await host.Clients.UpdateCaseNotesAsync(id, "Coordinated with hospital social worker.")).Success);
        Assert.True((await host.Clients.AddCommunicationAsync(id, host.Clock.Today, CommunicationType.Viber, "Sent guarantee letter copy.")).Success);

        // 6. Referred -> In Progress -> Confirmed -> Closed
        Assert.Equal(ErrorCode.InvalidState, (await host.Cases.AdvanceAsync(id, CaseStatus.Confirmed)).Code);
        Assert.True((await host.Cases.AdvanceAsync(id, CaseStatus.InProgress)).Success);
        Assert.True((await host.Cases.AdvanceAsync(id, CaseStatus.Confirmed)).Success);

        var closeRes = await host.Cases.CloseAsync(id);
        Assert.True(closeRes.Success, closeRes.Message);
        Assert.Equal("/focal/report", closeRes.Value!.NextRoute);
        Assert.Equal("October 2025", closeRes.Value.ReportPeriod);

        // Repeat close rejected
        Assert.Equal(ErrorCode.InvalidState, (await host.Cases.CloseAsync(id)).Code);

        // Closing must NOT auto-submit or create any report
        await using var db = await host.DbFactory.CreateDbContextAsync();
        Assert.False(await db.Reports.AnyAsync(r => r.Period == "October 2025"));
    }
}
