using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using UglyToad.PdfPig;
using UNAFinal.Core.Common;
using UNAFinal.Core.Data;
using UNAFinal.Core.Domain;
using UNAFinal.Core.Services;

namespace UNAFinal.Tests;

public class ExportsAndAdminTests
{
    [Fact]
    public async Task Focal_Excel_And_Pdf_Exports_Include_All_Report_Clients_With_Full_Names()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginRosaAsync();

        var view = (await host.Reports.GetReportAsync("Q3 2025")).Value!;
        var xlsx = await host.Exports.ExportFocalReportExcelAsync("Q3 2025");
        var pdf = await host.Exports.ExportFocalReportPdfAsync("Q3 2025");

        Assert.True(xlsx.Success, xlsx.Message);
        Assert.True(pdf.Success, pdf.Message);

        using (var ms = new MemoryStream(xlsx.Value!.Content))
        using (var wb = new XLWorkbook(ms))
        {
            var summary = wb.Worksheet("Report Summary");
            Assert.Equal("UNA Accomplishment Report", summary.Cell("A1").GetString());
            var clients = wb.Worksheet("Clients Served");
            var rowCount = clients.RowsUsed().Count() - 1;
            Assert.Equal(view.TotalClients, rowCount);
            Assert.Contains(view.Entries[0].ClientName, clients.Cell(2, 1).GetString());
        }

        using (var doc = PdfDocument.Open(pdf.Value!.Content))
        {
            var text = string.Join("\n", doc.GetPages().Select(p => p.Text));
            Assert.Contains("UNA Accomplishment Report", text);
            Assert.Contains("Rosa Mae Santos", text);
            foreach (var entry in view.Entries)
                Assert.Contains(entry.ClientName, text);
        }
    }

    [Fact]
    public async Task Consolidated_Exports_Respect_Filters_And_Mask_Every_Client_Name()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginAdminAsync();

        var query = new ConsolidatedQuery { Period = "July 2025", Status = ReportStatus.Approved };
        var filtered = (await host.Reports.GetConsolidatedForExportAsync(query)).Value!;
        Assert.NotEmpty(filtered);
        Assert.All(filtered, r =>
        {
            Assert.Equal("July 2025", r.Row.Period);
            Assert.Equal(ReportStatus.Approved, r.Row.Status);
        });

        var xlsx = await host.Exports.ExportConsolidatedExcelAsync(query);
        var pdf = await host.Exports.ExportConsolidatedPdfAsync(query);
        Assert.True(xlsx.Success, xlsx.Message);
        Assert.True(pdf.Success, pdf.Message);

        await using var db = await host.DbFactory.CreateDbContextAsync();
        var rawNames = await db.Clients.Select(c => c.FullName).ToListAsync();

        using (var ms = new MemoryStream(xlsx.Value!.Content))
        using (var wb = new XLWorkbook(ms))
        {
            var reportsSheet = wb.Worksheet("Reports");
            Assert.Equal(filtered.Count, reportsSheet.RowsUsed().Count() - 1);

            var appendix = wb.Worksheet("Client Appendix");
            var allAppendixText = string.Join("\n", appendix.RowsUsed().Skip(1).Select(r => r.Cell(4).GetString()));
            Assert.Contains('•', allAppendixText);
            foreach (var raw in rawNames)
                Assert.DoesNotContain(raw, allAppendixText, StringComparison.OrdinalIgnoreCase);
        }

        using (var doc = PdfDocument.Open(pdf.Value!.Content))
        {
            var pdfText = string.Join("\n", doc.GetPages().Select(p => p.Text));
            Assert.Contains("UNA Consolidated Report", pdfText);
            Assert.Contains("Period: July 2025", pdfText);
            foreach (var raw in rawNames)
                Assert.DoesNotContain(raw, pdfText, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task Sector_Assignment_Updates_Focal_Caseload_And_Audits_Action()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginAdminAsync();

        var focals = (await host.Assignments.ListFocalPersonsAsync()).Value!;
        var rosa = focals.First(f => f.Name == "Rosa Mae Santos");
        var targetSector = Lists.Sectors[2]; // Persons with Disabilities

        var assign = await host.Assignments.AssignAsync(rosa.Id, targetSector);
        Assert.True(assign.Success, assign.Message);

        await host.Auth.LogoutAsync();
        await host.LoginRosaAsync();
        var list = (await host.Clients.ListAsync(new ClientQuery { PageSize = 200 })).Value!;
        Assert.Contains(list.Items, c => c.Sector == targetSector);

        await host.Auth.LogoutAsync();
        await host.LoginAdminAsync();
        var audit = (await host.Audit.QueryAsync(new AuditQuery { Action = AuditActions.FocalSectorReassigned })).Value!;
        Assert.Contains(audit.Items, a => a.PreviousState == Lists.Sectors[0] && a.NewState == targetSector);
    }

    [Fact]
    public async Task Audit_Trail_Masks_Client_Names_And_Supports_Filtering_And_Pagination()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginAdminAsync();

        var page1 = (await host.Audit.QueryAsync(new AuditQuery { Page = 1 })).Value!;
        Assert.Equal(10, page1.Items.Count);

        await using var db = await host.DbFactory.CreateDbContextAsync();
        var rawNames = await db.Clients.Select(c => c.FullName).ToListAsync();

        foreach (var row in page1.Items)
            foreach (var raw in rawNames)
                Assert.DoesNotContain(raw, row.Description, StringComparison.OrdinalIgnoreCase);

        // Verify Audit Trail Summary stats match live DB counts and enforce Admin-only access
        var sumRes = await host.Audit.GetSummaryStatsAsync();
        Assert.True(sumRes.Success, sumRes.Message);
        var sum = sumRes.Value!;
        Assert.Equal(await db.AuditEntries.CountAsync(), sum.TotalEvents);
        Assert.Equal(await db.AuditEntries.CountAsync(a => a.Action == AuditActions.LoginSuccess), sum.LoginSuccesses);
        Assert.Equal(await db.AuditEntries.CountAsync(a => a.Action == AuditActions.LoginFailed), sum.FailedLogins);
        Assert.Equal(
            await db.AuditEntries.Where(a => a.UserId != null).Select(a => a.UserId!).Distinct().CountAsync(),
            sum.DistinctActingUsers);
        Assert.True(sum.CaseworkAndIntakeEvents > 0);
        Assert.True(sum.GovernanceAndExportEvents > 0);

        await host.Auth.LogoutAsync();
        await host.LoginRosaAsync();
        var focalDenied = await host.Audit.GetSummaryStatsAsync();
        Assert.False(focalDenied.Success);
        Assert.Equal(ErrorCode.Forbidden, focalDenied.Code);
    }
}
