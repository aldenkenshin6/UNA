using UNAFinal.Core.Common;
using UNAFinal.Core.Domain;
using UNAFinal.Core.Services;

namespace UNAFinal.Tests;

public class PaginationAndFilteringTests
{
    [Fact]
    public void Pagination_Clamps_Invalid_Pages_And_Handles_Empty_Range()
    {
        var empty = Paging.Page(Array.Empty<int>(), page: 4, pageSize: 10);
        Assert.Equal(1, empty.Info.Page);
        Assert.Equal(1, empty.Info.TotalPages);
        Assert.Equal("0–0 of 0", empty.Info.RangeText);
        Assert.False(empty.Info.HasPrevious);
        Assert.False(empty.Info.HasNext);

        var items = Enumerable.Range(1, 25).ToList();
        var clamped = Paging.Page(items, page: 99, pageSize: 10);
        Assert.Equal(3, clamped.Info.Page);
        Assert.Equal("21–25 of 25", clamped.Info.RangeText);
        Assert.True(clamped.Info.HasPrevious);
        Assert.False(clamped.Info.HasNext);
    }

    [Fact]
    public async Task Client_List_Clamps_After_Narrowing_Filter_And_Resets_Correctly()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        // Rosa has >= 45 clients (5+ pages)
        var page3 = (await host.Clients.ListAsync(new ClientQuery { Page = 3 })).Value!;
        Assert.Equal(3, page3.Info.Page);

        // If a narrowing filter leaves fewer pages while on page 5, Paging clamps to the last valid page
        var narrowed = (await host.Clients.ListAsync(new ClientQuery { Status = CaseStatus.ReadyForIntake, Page = 5 })).Value!;
        Assert.Equal(1, narrowed.Info.Page);
        Assert.True(narrowed.Info.TotalRecords > 0);
    }
}
