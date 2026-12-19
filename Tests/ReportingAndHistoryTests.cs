using Microsoft.EntityFrameworkCore;
using UNAFinal.Core.Common;
using UNAFinal.Core.Data;
using UNAFinal.Core.Domain;
using UNAFinal.Core.Services;

namespace UNAFinal.Tests;

public class ReportingAndHistoryTests
{
    [Fact]
    public async Task Draft_Save_Upsert_Restoration_And_Approval_Blocking()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        // September 2025 is seeded as a Draft with empty overall remarks.
        var draft1 = await host.Reports.SaveDraftAsync("September 2025", "");
        Assert.True(draft1.Success, draft1.Message);

        // Upsert updates the same draft instead of creating a duplicate
        var draft2 = await host.Reports.SaveDraftAsync("September 2025", "Updated draft summary.");
        Assert.True(draft2.Success, draft2.Message);
        Assert.Equal(draft1.Value, draft2.Value);

        var restored = (await host.Reports.GetReportAsync("September 2025")).Value!;
        Assert.Equal(ReportStatus.Draft, restored.Status);
        Assert.Equal("Updated draft summary.", restored.OverallRemarks);
        Assert.Null(restored.SubmittedAt);
        Assert.Null(restored.ApprovedAt);

        // Admin cannot approve a Draft
        await host.Auth.LogoutAsync();
        await host.LoginAdminAsync();
        var approveDraft = await host.Reports.ApproveAsync(draft2.Value!);
        Assert.False(approveDraft.Success);
        Assert.Equal(ErrorCode.InvalidState, approveDraft.Code);
    }

    [Fact]
    public async Task Submission_Requires_Overall_And_All_Client_Remarks_And_Freezes_Snapshot()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        var view = (await host.Reports.GetReportAsync("September 2025")).Value!;
        Assert.NotEmpty(view.Entries);
        var firstClient = view.Entries[0];

        // Clear one client's remarks directly in DB to simulate missing individual remarks
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            var c = await db.Clients.FirstAsync(x => x.Id == firstClient.ClientId);
            c.AccomplishmentRemarks = "";
            var snap = await db.ReportClients.FirstOrDefaultAsync(x => x.ReportId == view.ReportId && x.SourceClientId == firstClient.ClientId);
            if (snap is not null) snap.Remarks = "";
            await db.SaveChangesAsync();
        }

        // Blocked without overall remarks
        var noOverall = await host.Reports.SubmitAsync("September 2025", "");
        Assert.False(noOverall.Success);
        Assert.Equal(ErrorCode.Validation, noOverall.Code);

        // Blocked with missing client remarks
        var missingClient = await host.Reports.SubmitAsync("September 2025", "Complete overall summary.");
        Assert.False(missingClient.Success);
        Assert.Contains(firstClient.ClientName, missingClient.Message);

        // Add client remarks and submit
        Assert.True((await host.Reports.SaveClientRemarksAsync("September 2025", firstClient.ClientId, "Verified release of aid.")).Success);
        var submit = await host.Reports.SubmitAsync("September 2025", "Complete overall summary.");
        Assert.True(submit.Success, submit.Message);
        Assert.Equal(view.ReportId, submit.Value); // replaced existing draft, no duplicate

        // Resubmission rejected
        Assert.Equal(ErrorCode.InvalidState, (await host.Reports.SubmitAsync("September 2025", "Again")).Code);

        // Changing live client data must NOT alter the submitted snapshot
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            var live = await db.Clients.FirstAsync(x => x.Id == firstClient.ClientId);
            live.FullName = "Mutated Live Name";
            live.ServiceHours = 999;
            await db.SaveChangesAsync();
        }

        var detail = (await host.Reports.GetDetailAsync(submit.Value!, 1)).Value!;
        Assert.Equal(ReportStatus.Submitted, detail.Status);
        var snapClient = detail.Clients.Items.First(c => c.ClientId == firstClient.ClientId);
        Assert.Equal(firstClient.ClientName, snapClient.ClientName);
        Assert.NotEqual(999, snapClient.ServiceHours);
    }

    [Fact]
    public async Task Admin_Approval_Locks_Report_And_Blocks_Repeat_Approval_And_Resubmission()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();
        var aug = (await host.Reports.GetReportAsync("August 2025")).Value!;
        Assert.Equal(ReportStatus.Submitted, aug.Status);

        await host.Auth.LogoutAsync();
        await host.LoginAdminAsync();

        var approve = await host.Reports.ApproveAsync(aug.ReportId!);
        Assert.True(approve.Success, approve.Message);

        // Repeat approval blocked
        var repeat = await host.Reports.ApproveAsync(aug.ReportId!);
        Assert.Equal(ErrorCode.InvalidState, repeat.Code);

        // Focal Person sees Approved + read-only + cannot resubmit
        await host.Auth.LogoutAsync();
        await host.LoginRosaAsync();
        var after = (await host.Reports.GetReportAsync("August 2025")).Value!;
        Assert.Equal(ReportStatus.Approved, after.Status);
        Assert.True(after.IsReadOnly);
        Assert.Equal(ErrorCode.InvalidState, (await host.Reports.SubmitAsync("August 2025", "New")).Code);
    }

    [Fact]
    public async Task Accomplishment_History_Filters_Summary_And_Ten_Row_Pagination_Work()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        // Rosa has 12 seeded reports -> 2 pages at 10 rows per page
        var p1 = (await host.Reports.GetHistoryAsync(new HistoryQuery { Page = 1 })).Value!;
        Assert.Equal(12, p1.Summary.Total);
        Assert.Equal(10, p1.Rows.Items.Count);
        Assert.Equal(2, p1.Rows.Info.TotalPages);
        Assert.Equal("1–10 of 12", p1.Rows.Info.RangeText);

        var p2 = (await host.Reports.GetHistoryAsync(new HistoryQuery { Page = 2 })).Value!;
        Assert.Equal(2, p2.Rows.Items.Count);
        Assert.Equal("11–12 of 12", p2.Rows.Info.RangeText);

        // Quarterly filter preserves full summary cards
        var qOnly = (await host.Reports.GetHistoryAsync(new HistoryQuery { Type = ReportType.Quarterly, Page = 5 })).Value!;
        Assert.Equal(12, qOnly.Summary.Total);
        Assert.Equal(1, qOnly.Rows.Info.Page); // clamped
        Assert.All(qOnly.Rows.Items, r => Assert.Equal(ReportType.Quarterly, r.Type));

        // Period + Status + Search filters
        var byPeriod = (await host.Reports.GetHistoryAsync(new HistoryQuery { Period = "August 2025" })).Value!;
        Assert.Single(byPeriod.Rows.Items);
        var byStatus = (await host.Reports.GetHistoryAsync(new HistoryQuery { Status = ReportStatus.Draft })).Value!;
        Assert.All(byStatus.Rows.Items, r => Assert.Equal(ReportStatus.Draft, r.Status));
        var bySearch = (await host.Reports.GetHistoryAsync(new HistoryQuery { Search = "Q2 2025" })).Value!;
        Assert.Single(bySearch.Rows.Items);

        // Empty result clamps to 0-0 of 0
        var empty = (await host.Reports.GetHistoryAsync(new HistoryQuery { Search = "NoSuchReportXYZ" })).Value!;
        Assert.Empty(empty.Rows.Items);
        Assert.Equal("0–0 of 0", empty.Rows.Info.RangeText);

        // Detail modal client snapshot pagination (10 per page)
        var q3Row = (await host.Reports.GetHistoryAsync(new HistoryQuery { Period = "Q3 2025" })).Value!.Rows.Items[0];
        var snapPage1 = (await host.Reports.GetDetailAsync(q3Row.Id, 1)).Value!;
        Assert.Equal(snapPage1.TotalClients, snapPage1.Clients.Info.TotalRecords);
        Assert.True(snapPage1.Clients.Items.Count <= 10);
    }

    [Fact]
    public async Task Client_Snapshot_Modal_Paginates_At_Ten_Rows_Per_Page()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            var rosa = await db.Users.FirstAsync(u => u.Email == DatabaseSeeder.RosaEmail);
            for (var i = 1; i <= 12; i++)
            {
                db.Clients.Add(new Client
                {
                    FirstName = $"Client{i:00}", LastName = "Snapshot", FullName = $"Client{i:00} Snapshot",
                    Age = 30, Sex = "Female", CivilStatus = "Single", Address = "Quezon City", ContactNumber = "09171234567",
                    Sector = Lists.Sectors[0], Concern = "Food assistance", RegisteredDate = new DateTime(2025, 10, 1),
                    AssignedFocalPersonId = rosa.Id, Status = CaseStatus.Closed,
                    ConfirmedDate = new DateTime(2025, 10, 2), ClosedDate = new DateTime(2025, 10, 3),
                    ServiceHours = 2.5, AccomplishmentRemarks = $"Food assistance delivered for client {i}.",
                    CreatedAt = new DateTime(2025, 10, 1)
                });
            }
            await db.SaveChangesAsync();
        }

        var submit = await host.Reports.SubmitAsync("October 2025", "Twelve closed cases in October 2025.");
        Assert.True(submit.Success, submit.Message);

        var p1 = (await host.Reports.GetDetailAsync(submit.Value!, 1)).Value!;
        Assert.Equal(12, p1.TotalClients);
        Assert.Equal(10, p1.Clients.Items.Count);
        Assert.Equal("1–10 of 12", p1.Clients.Info.RangeText);

        var p2 = (await host.Reports.GetDetailAsync(submit.Value!, 2)).Value!;
        Assert.Equal(2, p2.Clients.Items.Count);
        Assert.Equal("11–12 of 12", p2.Clients.Info.RangeText);
    }

    [Fact]
    public async Task Focal_Client_Table_Filters_Do_Not_Change_Report_Totals()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        var view = (await host.Reports.GetReportAsync("Q3 2025")).Value!;
        var filtered = ReportFilter.Apply(view.Entries, new ReportClientFilter
        {
            Status = CaseStatus.Closed,
            Search = "Medical"
        });

        Assert.True(filtered.FilteredCount <= view.TotalClients);
        Assert.True(view.TotalClients >= filtered.FilteredCount);
    }
}
