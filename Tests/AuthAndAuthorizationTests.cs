using Microsoft.EntityFrameworkCore;
using UNAFinal.Core.Common;
using UNAFinal.Core.Data;
using UNAFinal.Core.Domain;
using UNAFinal.Core.Services;

namespace UNAFinal.Tests;

public class AuthAndAuthorizationTests
{
    [Fact]
    public async Task Valid_Admin_Login_Routes_To_Admin_Dashboard_And_Records_Audit()
    {
        await using var host = await TestHost.CreateAsync();
        var res = await host.Auth.LoginAsync(DatabaseSeeder.AdminEmail, DatabaseSeeder.AdminPassword);

        Assert.True(res.Success);
        Assert.Equal(UserRole.Administrator, res.Value!.Role);
        Assert.Equal("/admin", AuthService.HomeRoute(res.Value.Role));
        Assert.True(host.Session.IsAuthenticated);

        await using var db = await host.DbFactory.CreateDbContextAsync();
        Assert.Contains(db.AuditEntries, a => a.Action == AuditActions.LoginSuccess && a.Role == "Administrator");
    }

    [Fact]
    public async Task Valid_Focal_Login_Loads_Rosa_Sector_And_Routes_To_Focal_Dashboard()
    {
        await using var host = await TestHost.CreateAsync();
        var res = await host.Auth.LoginAsync(DatabaseSeeder.RosaEmail, DatabaseSeeder.FocalPassword);

        Assert.True(res.Success);
        Assert.Equal("Rosa Mae Santos", res.Value!.Name);
        Assert.Equal(UserRole.FocalPerson, res.Value.Role);
        Assert.Equal(Lists.Sectors[0], res.Value.Sector);
        Assert.Equal("/focal", AuthService.HomeRoute(res.Value.Role));
    }

    [Fact]
    public async Task Invalid_Login_Rejects_With_Generic_Message_And_Audits_Failure()
    {
        await using var host = await TestHost.CreateAsync();

        var missing = await host.Auth.LoginAsync("", "");
        Assert.False(missing.Success);

        var wrongEmail = await host.Auth.LoginAsync("nobody@una.dswd.gov.ph", "Focal@2025");
        var wrongPass = await host.Auth.LoginAsync(DatabaseSeeder.RosaEmail, "WrongPassword");

        Assert.False(wrongEmail.Success);
        Assert.False(wrongPass.Success);
        Assert.Equal("Invalid email or password.", wrongEmail.Message);
        Assert.Equal(wrongEmail.Message, wrongPass.Message);
        Assert.False(host.Session.IsAuthenticated);

        await using var db = await host.DbFactory.CreateDbContextAsync();
        Assert.Equal(2, await db.AuditEntries.CountAsync(a => a.Action == AuditActions.LoginFailed));
    }

    [Fact]
    public async Task Logout_Clears_Session_Selected_Client_And_Report_State()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();
        host.Session.SelectedClientId = "C00001";
        host.Session.SelectedReportPeriod = "September 2025";
        host.Session.SelectedReportId = "RP00005";

        await host.Auth.LogoutAsync();

        Assert.False(host.Session.IsAuthenticated);
        Assert.Null(host.Session.CurrentUser);
        Assert.Null(host.Session.SelectedClientId);
        Assert.Null(host.Session.SelectedReportPeriod);
        Assert.Null(host.Session.SelectedReportId);

        await using var db = await host.DbFactory.CreateDbContextAsync();
        Assert.Contains(db.AuditEntries, a => a.Action == AuditActions.Logout);
    }

    [Fact]
    public void Role_Based_Navigation_Blocks_Cross_Role_Routes_And_Keeps_History_Parent_Active()
    {
        Assert.True(Navigation.CanAccess(UserRole.FocalPerson, "/focal"));
        Assert.True(Navigation.CanAccess(UserRole.FocalPerson, "/focal/report/history"));
        Assert.False(Navigation.CanAccess(UserRole.FocalPerson, "/admin"));
        Assert.False(Navigation.CanAccess(UserRole.FocalPerson, "/admin/reports"));

        Assert.True(Navigation.CanAccess(UserRole.Administrator, "/admin"));
        Assert.True(Navigation.CanAccess(UserRole.Administrator, "/admin/audit"));
        Assert.False(Navigation.CanAccess(UserRole.Administrator, "/focal"));
        Assert.False(Navigation.CanAccess(UserRole.Administrator, "/focal/cases"));

        var active = Navigation.ActiveItem(UserRole.FocalPerson, "/focal/report/history");
        Assert.NotNull(active);
        Assert.Equal("/focal/report", active!.Href);
    }

    [Fact]
    public async Task Focal_Person_Cannot_Retrieve_Unauthorized_Client_Or_Report()
    {
        await using var host = await TestHost.CreateAsync();
        await using var db = await host.DbFactory.CreateDbContextAsync();
        var rosa = await db.Users.FirstAsync(u => u.Email == DatabaseSeeder.RosaEmail);
        var unauthorizedClient = await db.Clients.FirstAsync(c =>
            c.AssignedFocalPersonId != rosa.Id && c.Sector != rosa.Sector);
        var otherReport = await db.Reports.FirstAsync(r => r.FocalPersonId != rosa.Id);

        await host.LoginRosaAsync();

        var clientRes = await host.Clients.GetAsync(unauthorizedClient.Id);
        Assert.False(clientRes.Success);
        Assert.Equal(ErrorCode.Forbidden, clientRes.Code);

        var docRes = await host.Documents.GetChecklistAsync(unauthorizedClient.Id);
        Assert.Equal(ErrorCode.Forbidden, docRes.Code);

        var intakeRes = await host.Intakes.GetAsync(unauthorizedClient.Id);
        Assert.Equal(ErrorCode.Forbidden, intakeRes.Code);

        var reportRes = await host.Reports.GetDetailAsync(otherReport.Id);
        Assert.Equal(ErrorCode.Forbidden, reportRes.Code);

        var caseload = await host.Clients.ListAsync(new ClientQuery { PageSize = 200 });
        Assert.True(caseload.Success);
        Assert.True(caseload.Value!.Info.TotalRecords >= 45);
        Assert.DoesNotContain(caseload.Value.Items, i => i.Id == unauthorizedClient.Id);
    }

    [Fact]
    public async Task Administrator_Views_Mask_Client_Names_Everywhere_Including_Search_And_Details()
    {
        Assert.Equal("S•••••• M•••••••", NameMasker.Mask("Soledad Martinez"));

        await using var host = await TestHost.CreateAsync();
        await host.LoginAdminAsync();

        var list = await host.Clients.ListAsync(new ClientQuery { PageSize = 100 });
        Assert.True(list.Success);
        Assert.All(list.Value!.Items, item =>
        {
            Assert.DoesNotContain("Soledad", item.DisplayName);
            Assert.Contains('•', item.DisplayName);
        });

        // Searching by full unmasked name must NOT return Soledad Martinez to Admin.
        var probe = await host.Clients.ListAsync(new ClientQuery { Search = "Soledad Martinez" });
        Assert.True(probe.Success);
        Assert.Empty(probe.Value!.Items);

        // Detail must mask name and suppress raw address/contact/representative.
        var soledadId = list.Value.Items.First(i => i.DisplayName == "S•••••• M•••••••").Id;
        var detail = await host.Clients.GetAsync(soledadId);
        Assert.True(detail.Success);
        Assert.Equal("S•••••• M•••••••", detail.Value!.DisplayName);
        Assert.Null(detail.Value.Address);
        Assert.Null(detail.Value.ContactNumber);
        Assert.Null(detail.Value.RepresentativeName);
    }

    [Fact]
    public async Task Chart_Dashboard_Data_Respects_Focal_Authorization()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        var dash = await host.Dashboards.GetFocalAsync();
        Assert.True(dash.Success);

        var list = await host.Clients.ListAsync(new ClientQuery { PageSize = 200 });
        Assert.Equal(list.Value!.Info.TotalRecords, dash.Value!.TotalClients);
    }

    [Fact]
    public async Task All_Clients_Summary_Stats_Compute_Totals_Respect_Filters_And_Enforce_Scoping()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginAdminAsync();

        var allList = await host.Clients.ListAsync(new ClientQuery { PageSize = 500 });
        var allStats = await host.Clients.GetSummaryStatsAsync();
        Assert.True(allStats.Success);
        Assert.Equal(allList.Value!.Info.TotalRecords, allStats.Value!.TotalClients);
        Assert.Equal(allList.Value.Items.Count(c => c.Status.IsActive()), allStats.Value.ActiveCases);
        Assert.Equal(allList.Value.Items.Count(c => c.Status == CaseStatus.Confirmed), allStats.Value.ConfirmedCases);
        Assert.Equal(allList.Value.Items.Count(c => c.Status == CaseStatus.Closed), allStats.Value.ClosedCases);
        Assert.Equal(Math.Round(allList.Value.Items.Sum(c => c.ServiceHours), 2), allStats.Value.TotalServiceHours);

        var closedStats = await host.Clients.GetSummaryStatsAsync(new ClientQuery { Status = CaseStatus.Closed });
        Assert.True(closedStats.Success);
        Assert.Equal(allStats.Value.ClosedCases, closedStats.Value!.TotalClients);
        Assert.Equal(0, closedStats.Value.ActiveCases);

        // Unmasked search probe must return zero matches for Administrator.
        var maskedProbe = await host.Clients.GetSummaryStatsAsync(new ClientQuery { Search = "Soledad Martinez" });
        Assert.True(maskedProbe.Success);
        Assert.Equal(0, maskedProbe.Value!.TotalClients);

        await host.LoginRosaAsync();
        var rosaList = await host.Clients.ListAsync(new ClientQuery { PageSize = 500 });
        var rosaStats = await host.Clients.GetSummaryStatsAsync();
        Assert.True(rosaStats.Success);
        Assert.Equal(rosaList.Value!.Info.TotalRecords, rosaStats.Value!.TotalClients);
    }

    [Fact]
    public void Sidebar_ActiveItem_Matches_Every_Admin_And_Focal_Route()
    {
        Assert.Equal("/admin", Navigation.ActiveItem(UserRole.Administrator, "admin")?.Href);
        Assert.Equal("/admin/users", Navigation.ActiveItem(UserRole.Administrator, "/admin/users")?.Href);
        Assert.Equal("/admin/users", Navigation.ActiveItem(UserRole.Administrator, "/admin/assign")?.Href);
        Assert.True(Navigation.CanAccess(UserRole.Administrator, "/admin/users"));
        Assert.True(Navigation.CanAccess(UserRole.Administrator, "/admin/assign"));
        Assert.Equal("/admin/clients", Navigation.ActiveItem(UserRole.Administrator, "/admin/clients")?.Href);
        Assert.Equal("/admin/clients", Navigation.ActiveItem(UserRole.Administrator, "/admin/clients/12")?.Href);
        Assert.Equal("/admin/reports", Navigation.ActiveItem(UserRole.Administrator, "/admin/reports?tab=1")?.Href);
        Assert.Equal("/admin/decision-support", Navigation.ActiveItem(UserRole.Administrator, "/admin/decision-support")?.Href);
        Assert.Equal("/admin/audit", Navigation.ActiveItem(UserRole.Administrator, "/admin/audit")?.Href);

        Assert.Equal("/focal", Navigation.ActiveItem(UserRole.FocalPerson, "focal")?.Href);
        Assert.Equal("/focal/new-client", Navigation.ActiveItem(UserRole.FocalPerson, "/focal/new-client")?.Href);
        Assert.Equal("/focal/intake", Navigation.ActiveItem(UserRole.FocalPerson, "/focal/intake")?.Href);
        Assert.Equal("/focal/cases", Navigation.ActiveItem(UserRole.FocalPerson, "/focal/cases/5/documents")?.Href);
        Assert.Equal("/focal/report", Navigation.ActiveItem(UserRole.FocalPerson, "/focal/report")?.Href);
    }
}
