using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using UNAFinal.Core.Common;
using UNAFinal.Core.Data;
using UNAFinal.Core.Domain;

namespace UNAFinal.Core.Services;

public sealed record ExportFile(string FileName, string ContentType, byte[] Content);

public sealed class ExportService
{
    public const string XlsxType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    public const string PdfType = "application/pdf";

    private static readonly string Navy = "#0B2A5B";
    private static readonly string Crimson = "#C8102E";
    private static readonly object PdfRenderLock = new();

    private readonly IDbContextFactory<UnaDbContext> _factory;
    private readonly AccessService _access;
    private readonly ReportService _reports;
    private readonly IClock _clock;

    static ExportService() => QuestPDF.Settings.License = LicenseType.Community;

    public ExportService(IDbContextFactory<UnaDbContext> factory, AccessService access, ReportService reports, IClock clock)
    {
        _factory = factory; _access = access; _reports = reports; _clock = clock;
    }

    public async Task<ServiceResult<ExportFile>> ExportFocalReportExcelAsync(string period)
    {
        var view = await _reports.GetReportAsync(period);
        if (!view.Success) return ServiceResult<ExportFile>.From(view);
        var bytes = BuildFocalWorkbook(view.Value!);
        await AuditExportAsync(AuditActions.ExcelExport, $"Exported the {view.Value!.Period} accomplishment report to Excel ({view.Value.TotalClients} clients).");
        return ServiceResult<ExportFile>.Ok(new ExportFile(FocalFileName(view.Value, "xlsx"), XlsxType, bytes));
    }

    public async Task<ServiceResult<ExportFile>> ExportFocalReportPdfAsync(string period)
    {
        var view = await _reports.GetReportAsync(period);
        if (!view.Success) return ServiceResult<ExportFile>.From(view);
        var bytes = BuildFocalPdf(view.Value!);
        await AuditExportAsync(AuditActions.PdfExport, $"Exported the {view.Value!.Period} accomplishment report to PDF ({view.Value.TotalClients} clients).");
        return ServiceResult<ExportFile>.Ok(new ExportFile(FocalFileName(view.Value, "pdf"), PdfType, bytes));
    }

    private static string FocalFileName(ReportView v, string ext) =>
        $"UNA-Accomplishment-Report-{v.Period.Replace(' ', '-')}.{ext}";

    public static byte[] BuildFocalWorkbook(ReportView v)
    {
        using var wb = new XLWorkbook();
        var s = wb.AddWorksheet("Report Summary");
        s.Cell("A1").Value = "UNA Accomplishment Report";
        s.Range("A1:B1").Merge().Style.Font.SetBold().Font.SetFontSize(16).Font.SetFontColor(XLColor.FromHtml(Navy));
        var rows = new (string, object)[]
        {
            ("Focal Person", v.FocalPersonName), ("Sector", v.Sector), ("Reporting Period", v.Period),
            ("Reporting Type", v.Type.Label()), ("Report Status", v.Status?.Label() ?? "Not saved"),
            ("Total Clients Served", v.TotalClients), ("Cases Closed", v.ClosedCases),
            ("Total Service Hours", v.TotalServiceHours), ("Overall Focal Person Remarks", v.OverallRemarks)
        };
        for (var i = 0; i < rows.Length; i++)
        {
            var r = 3 + i;
            s.Cell(r, 1).Value = rows[i].Item1;
            s.Cell(r, 1).Style.Font.SetBold();
            s.Cell(r, 2).Value = XLCellValue.FromObject(rows[i].Item2);
            s.Cell(r, 2).Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Left).Alignment.SetWrapText(true)
                .Alignment.SetVertical(XLAlignmentVerticalValues.Top);
        }
        s.Column(1).Width = 32; s.Column(2).Width = 90;

        var c = wb.AddWorksheet("Clients Served");
        var headers = new[] { "Client Name", "PCN", "Sector", "Concern", "Case Status", "Date Registered", "Service Hours", "Individual Client Remarks" };
        for (var i = 0; i < headers.Length; i++) StyleHeader(c.Cell(1, i + 1), headers[i]);
        var row = 2;
        foreach (var e in v.Entries)
        {
            c.Cell(row, 1).Value = e.ClientName;
            c.Cell(row, 2).Value = e.Pcn;
            c.Cell(row, 2).Style.NumberFormat.SetFormat("@");
            c.Cell(row, 3).Value = e.Sector; c.Cell(row, 4).Value = e.Concern;
            c.Cell(row, 5).Value = e.Status.Label(); c.Cell(row, 6).Value = e.RegisteredDate;
            c.Cell(row, 6).Style.DateFormat.SetFormat("mm/dd/yyyy");
            c.Cell(row, 7).Value = e.ServiceHours; c.Cell(row, 7).Style.NumberFormat.SetFormat("0.0#");
            c.Cell(row, 8).Value = e.Remarks;
            row++;
        }
        FinishTable(c, headers.Length, new[] { 26, 20, 32, 28, 18, 16, 14, 80 });
        return Save(wb);
    }

    public static byte[] BuildFocalPdf(ReportView v)
    {
        lock (PdfRenderLock)
        {
            return Document.Create(doc => doc.Page(page =>
            {
                ConfigurePage(page, "UNA Accomplishment Report", $"{v.FocalPersonName}  |  {v.Period}");
                page.Content().PaddingVertical(8).Column(col =>
                {
                    col.Spacing(8);
                    col.Item().Element(c => KeyValues(c, new[]
                    {
                        ("Focal Person", v.FocalPersonName), ("Sector", v.Sector), ("Reporting Period", v.Period),
                        ("Reporting Type", v.Type.Label()), ("Status", v.Status?.Label() ?? "Not saved"),
                        ("Total Clients Served", v.TotalClients.ToString()), ("Cases Closed", v.ClosedCases.ToString()),
                        ("Total Service Hours", v.TotalServiceHours.ToString("0.##"))
                    }));
                    col.Item().Text("Overall Focal Person Remarks").Bold().FontColor(Navy).FontSize(11);
                    col.Item().Border(0.5f).BorderColor(Colors.Grey.Lighten1).Padding(6)
                        .Text(string.IsNullOrWhiteSpace(v.OverallRemarks) ? "(none)" : v.OverallRemarks);
                    col.Item().Text($"Clients Served ({v.TotalClients})").Bold().FontColor(Navy).FontSize(11);
                    col.Item().Element(c => ClientTable(c, v.Entries, includePcn: true));
                });
            })).GeneratePdf();
        }
    }

    public async Task<ServiceResult<ExportFile>> ExportConsolidatedExcelAsync(ConsolidatedQuery query)
    {
        var data = await LoadConsolidatedAsync(query);
        if (!data.Success) return ServiceResult<ExportFile>.From(data);
        var (reports, totals, filters) = data.Value!;
        var bytes = BuildConsolidatedWorkbook(reports, filters, _clock.UtcNow, totals);
        await AuditExportAsync(AuditActions.ExcelExport, $"Exported consolidated reports to Excel ({reports.Count} reports).");
        return ServiceResult<ExportFile>.Ok(new ExportFile($"UNA-Consolidated-Report-{_clock.Today:yyyyMMdd}.xlsx", XlsxType, bytes));
    }

    public async Task<ServiceResult<ExportFile>> ExportConsolidatedPdfAsync(ConsolidatedQuery query)
    {
        var data = await LoadConsolidatedAsync(query);
        if (!data.Success) return ServiceResult<ExportFile>.From(data);
        var (reports, totals, filters) = data.Value!;
        var bytes = BuildConsolidatedPdf(reports, filters, _clock.UtcNow, totals);
        await AuditExportAsync(AuditActions.PdfExport, $"Exported consolidated reports to PDF ({reports.Count} reports).");
        return ServiceResult<ExportFile>.Ok(new ExportFile($"UNA-Consolidated-Report-{_clock.Today:yyyyMMdd}.pdf", PdfType, bytes));
    }

    private async Task<ServiceResult<(List<ConsolidatedReport>, ConsolidatedTotals, List<string>)>> LoadConsolidatedAsync(ConsolidatedQuery q)
    {
        var bundle = await _reports.GetConsolidatedExportBundleAsync(q);
        if (!bundle.Success) return ServiceResult<(List<ConsolidatedReport>, ConsolidatedTotals, List<string>)>.From(bundle);

        string? focalName = null;
        if (q.FocalPersonId is { } id)
        {
            await using var db = await _factory.CreateDbContextAsync();
            focalName = await db.Users.Where(u => u.Id == id).Select(u => u.Name).FirstOrDefaultAsync();
        }
        return ServiceResult<(List<ConsolidatedReport>, ConsolidatedTotals, List<string>)>.Ok(
            (bundle.Value.Reports, bundle.Value.Totals, DescribeFilters(q, focalName)));
    }

    public static List<string> DescribeFilters(ConsolidatedQuery q, string? focalName)
    {
        var f = new List<string>();
        if (!string.IsNullOrWhiteSpace(q.Search)) f.Add($"Search: \"{q.Search.Trim()}\"");
        if (!string.IsNullOrWhiteSpace(q.Period)) f.Add($"Period: {q.Period}");
        if (q.Type is { } t) f.Add($"Type: {t.Label()}");
        if (q.Status is { } s) f.Add($"Status: {s.Label()}");
        if (q.FocalPersonId is not null) f.Add($"Focal Person: {focalName ?? "Unknown"}");
        if (f.Count == 0) f.Add("None (all reports)");
        return f;
    }

    public static byte[] BuildConsolidatedWorkbook(List<ConsolidatedReport> reports, List<string> filters, DateTime generatedUtc, ConsolidatedTotals? totals = null)
    {
        totals ??= ConsolidatedAggregator.Compute(reports);
        using var wb = new XLWorkbook();
        var s = wb.AddWorksheet("Summary");
        s.Cell("A1").Value = "UNA Consolidated Report";
        s.Range("A1:B1").Merge().Style.Font.SetBold().Font.SetFontSize(16).Font.SetFontColor(XLColor.FromHtml(Navy));
        s.Cell("A3").Value = "Generated"; s.Cell("B3").Value = DateDisplay.LocalDateTime(generatedUtc);
        s.Cell("A4").Value = "Applied Filters"; s.Cell("B4").Value = string.Join("; ", filters);
        var rows = reports.Select(r => r.Row).ToList();
        var summary = new (string, object)[]
        {
            ("Reports Included", totals.Reports),
            ("Drafts (Reports / Unique Clients / Hours)", $"{totals.Drafts} / {totals.DraftMetrics.UniqueClients} / {totals.DraftMetrics.TotalServiceHours:0.##}"),
            ("Submitted (Reports / Unique Clients / Hours)", $"{totals.Submitted} / {totals.SubmittedMetrics.UniqueClients} / {totals.SubmittedMetrics.TotalServiceHours:0.##}"),
            ("Approved (Reports / Unique Clients / Hours)", $"{totals.Approved} / {totals.ApprovedMetrics.UniqueClients} / {totals.ApprovedMetrics.TotalServiceHours:0.##}"),
            ("Unique Clients Served (Deduplicated)", totals.TotalClients),
            ("Unique Closed Cases (Deduplicated)", totals.ClosedCases),
            ("Total Service Hours (Deduplicated)", totals.TotalServiceHours),
            ("Intake Visits (Across Reported Clients)", totals.TotalVisits),
            ("Assistance Transactions (Across Reported Clients)", totals.TotalAssistanceTransactions),
            ("Monthly Subtotal (Reports / Unique Clients / Hours)", $"{totals.Monthly.Reports} / {totals.Monthly.UniqueClients} / {totals.Monthly.TotalServiceHours:0.##}"),
            ("Quarterly Subtotal (Reports / Unique Clients / Hours)", $"{totals.Quarterly.Reports} / {totals.Quarterly.UniqueClients} / {totals.Quarterly.TotalServiceHours:0.##}")
        };
        for (var i = 0; i < summary.Length; i++)
        {
            s.Cell(6 + i, 1).Value = summary[i].Item1;
            s.Cell(6 + i, 2).Value = XLCellValue.FromObject(summary[i].Item2);
            s.Cell(6 + i, 2).Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Left);
        }
        s.Range($"A3:A{5 + summary.Length}").Style.Font.SetBold();
        s.Column(1).Width = 44; s.Column(2).Width = 80;
        s.Cell("B4").Style.Alignment.SetWrapText(true);

        var r1 = wb.AddWorksheet("Reports");
        var h1 = new[] { "Focal Person", "Sector", "Reporting Period", "Type", "Status", "Clients Served", "Service Hours",
            "Submitted", "Approved", "Approved By", "Overall Focal Person Remarks" };
        for (var i = 0; i < h1.Length; i++) StyleHeader(r1.Cell(1, i + 1), h1[i]);
        var n = 2;
        foreach (var r in rows)
        {
            r1.Cell(n, 1).Value = r.FocalPersonName; r1.Cell(n, 2).Value = r.Sector; r1.Cell(n, 3).Value = r.Period;
            r1.Cell(n, 4).Value = r.Type.Label(); r1.Cell(n, 5).Value = r.Status.Label();
            r1.Cell(n, 6).Value = r.TotalClients; r1.Cell(n, 7).Value = r.TotalServiceHours;
            r1.Cell(n, 8).Value = r.SubmittedAt is null ? "" : DateDisplay.LocalDate(r.SubmittedAt);
            r1.Cell(n, 9).Value = r.ApprovedAt is null ? "" : DateDisplay.LocalDate(r.ApprovedAt);
            r1.Cell(n, 10).Value = r.ApprovedByName ?? ""; r1.Cell(n, 11).Value = r.OverallRemarks;
            n++;
        }
        FinishTable(r1, h1.Length, new[] { 24, 34, 18, 12, 12, 14, 14, 14, 14, 22, 70 });

        var a = wb.AddWorksheet("Client Appendix");
        var h2 = new[] { "Focal Person", "Reporting Period", "Report Status", "Client (masked)", "Sector", "Concern",
            "Case Status", "Service Hours", "Individual Client Remarks" };
        for (var i = 0; i < h2.Length; i++) StyleHeader(a.Cell(1, i + 1), h2[i]);
        n = 2;
        foreach (var rep in reports)
            foreach (var c in rep.Clients)
            {
                a.Cell(n, 1).Value = rep.Row.FocalPersonName; a.Cell(n, 2).Value = rep.Row.Period;
                a.Cell(n, 3).Value = rep.Row.Status.Label(); a.Cell(n, 4).Value = c.ClientName;
                a.Cell(n, 5).Value = c.Sector; a.Cell(n, 6).Value = c.Concern; a.Cell(n, 7).Value = c.Status.Label();
                a.Cell(n, 8).Value = c.ServiceHours; a.Cell(n, 9).Value = c.Remarks;
                n++;
            }
        FinishTable(a, h2.Length, new[] { 24, 18, 14, 22, 32, 28, 16, 14, 70 });
        return Save(wb);
    }

    public static byte[] BuildConsolidatedPdf(List<ConsolidatedReport> reports, List<string> filters, DateTime generatedUtc, ConsolidatedTotals? totals = null)
    {
        totals ??= ConsolidatedAggregator.Compute(reports);
        lock (PdfRenderLock)
        {
            return Document.Create(doc => doc.Page(page =>
            {
                ConfigurePage(page, "UNA Consolidated Report", $"Generated {DateDisplay.LocalDateTime(generatedUtc)}");
                page.Content().PaddingVertical(8).Column(col =>
                {
                    col.Spacing(8);
                    col.Item().Text("Applied Filters").Bold().FontColor(Navy).FontSize(11);
                    col.Item().Text(string.Join("; ", filters));
                    col.Item().Text("Report Summary (Deduplicated & Period-Separated)").Bold().FontColor(Navy).FontSize(11);
                    col.Item().Element(c => KeyValues(c, new[]
                    {
                        ("Reports Included", totals.Reports.ToString()),
                        ("Unique Clients Served", totals.TotalClients.ToString()),
                        ("Unique Closed Cases", totals.ClosedCases.ToString()),
                        ("Total Service Hours (Deduplicated)", totals.TotalServiceHours.ToString("0.##")),
                        ("Drafts (Reports / Clients / Hrs)", $"{totals.Drafts} / {totals.DraftMetrics.UniqueClients} / {totals.DraftMetrics.TotalServiceHours:0.##}"),
                        ("Submitted (Reports / Clients / Hrs)", $"{totals.Submitted} / {totals.SubmittedMetrics.UniqueClients} / {totals.SubmittedMetrics.TotalServiceHours:0.##}"),
                        ("Approved (Reports / Clients / Hrs)", $"{totals.Approved} / {totals.ApprovedMetrics.UniqueClients} / {totals.ApprovedMetrics.TotalServiceHours:0.##}"),
                        ("Intake Visits / Transactions", $"{totals.TotalVisits} / {totals.TotalAssistanceTransactions}"),
                        ("Monthly Subtotal (Rep / Clients / Hrs)", $"{totals.Monthly.Reports} / {totals.Monthly.UniqueClients} / {totals.Monthly.TotalServiceHours:0.##}"),
                        ("Quarterly Subtotal (Rep / Clients / Hrs)", $"{totals.Quarterly.Reports} / {totals.Quarterly.UniqueClients} / {totals.Quarterly.TotalServiceHours:0.##}")
                    }));

                    if (reports.Count == 0)
                        col.Item().Text("No reports match the applied filters.").Italic();

                    foreach (var group in reports.GroupBy(r => r.Row.FocalPersonId).OrderBy(g => g.First().Row.FocalPersonName))
                    {
                        var first = group.First().Row;
                        col.Item().PaddingTop(10).Background(Navy).Padding(5)
                            .Text($"{first.FocalPersonName}  —  {first.Sector}").Bold().FontColor(Colors.White).FontSize(11);
                        foreach (var rep in group)
                        {
                            var r = rep.Row;
                            col.Item().ShowEntire().Column(inner =>
                            {
                                inner.Spacing(4);
                                inner.Item().PaddingTop(4).Text(t =>
                                {
                                    t.Span($"{r.Period} ({r.Type.Label()})").Bold().FontColor(Crimson);
                                    t.Span($"   Status: {r.Status.Label()}   Clients: {r.TotalClients}   Service hours: {r.TotalServiceHours:0.##}");
                                });
                                inner.Item().Text($"Submitted: {Date(r.SubmittedAt)}    Approved: {Date(r.ApprovedAt)}"
                                    + (r.ApprovedByName is null ? "" : $"    Approved by: {r.ApprovedByName}")).FontColor(Colors.Grey.Darken2);
                                inner.Item().Text(t =>
                                {
                                    t.Span("Overall remarks: ").Bold();
                                    t.Span(string.IsNullOrWhiteSpace(r.OverallRemarks) ? "(none)" : r.OverallRemarks);
                                });
                            });
                            col.Item().Element(c => ClientTable(c, rep.Clients, includePcn: false));
                        }
                    }
                });
            })).GeneratePdf();
        }
    }

    private static string Date(DateTime? d) => DateDisplay.LocalDate(d);

    private static void ConfigurePage(PageDescriptor page, string title, string subtitle)
    {
        page.Size(PageSizes.A4.Landscape());
        page.Margin(28);
        page.DefaultTextStyle(x => x.FontSize(9).FontFamily(Fonts.Lato));
        page.Header().Column(c =>
        {
            c.Item().Text(title).Bold().FontSize(18).FontColor(Navy);
            c.Item().Text(subtitle).FontColor(Colors.Grey.Darken2);
            c.Item().PaddingTop(4).LineHorizontal(2).LineColor(Crimson);
        });
        page.Footer().AlignCenter().Text(t =>
        {
            t.DefaultTextStyle(x => x.FontSize(8).FontColor(Colors.Grey.Darken1));
            t.Span("UNA — DSWD CBSS   |   Page ");
            t.CurrentPageNumber();
            t.Span(" of ");
            t.TotalPages();
        });
    }

    private static void KeyValues(IContainer container, (string Key, string Value)[] items)
    {
        container.Table(t =>
        {
            t.ColumnsDefinition(cd => { cd.ConstantColumn(150); cd.RelativeColumn(); cd.ConstantColumn(150); cd.RelativeColumn(); });
            for (var i = 0; i < items.Length; i++)
            {
                t.Cell().Padding(3).Text(items[i].Key).Bold().FontColor(Navy);
                t.Cell().Padding(3).Text(items[i].Value);
            }
            if (items.Length % 2 == 1) { t.Cell().Text(""); t.Cell().Text(""); }
        });
    }

    private static void ClientTable(IContainer container, IReadOnlyList<ReportEntry> entries, bool includePcn)
    {
        container.Table(t =>
        {
            t.ColumnsDefinition(cd =>
            {
                cd.ConstantColumn(22);
                if (includePcn) cd.RelativeColumn(1.8f);
                cd.RelativeColumn(2.2f);
                cd.RelativeColumn(2.4f);
                cd.RelativeColumn(2.2f);
                cd.RelativeColumn(1.3f);
                cd.ConstantColumn(40);
                cd.RelativeColumn(5f);
            });
            t.Header(h =>
            {
                var headers = includePcn
                    ? new[] { "#", "PCN", "Client", "Sector", "Concern", "Status", "Hours", "Individual Remarks" }
                    : new[] { "#", "Client", "Sector", "Concern", "Status", "Hours", "Individual Remarks" };
                foreach (var title in headers)
                    h.Cell().Background(Navy).Padding(4).Text(title).Bold().FontColor(Colors.White);
            });
            if (entries.Count == 0)
            {
                t.Cell().ColumnSpan(includePcn ? (uint)8 : 7).Padding(4).Text("No clients in this report.").Italic();
                return;
            }
            for (var i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                var bg = i % 2 == 0 ? Colors.White : Colors.Grey.Lighten4;
                IContainer Cell() => t.Cell().Background(bg).BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(4);
                Cell().Text((i + 1).ToString());
                if (includePcn) Cell().Text(string.IsNullOrWhiteSpace(e.Pcn) ? "—" : e.Pcn);
                Cell().Text(e.ClientName);
                Cell().Text(e.Sector);
                Cell().Text(e.Concern);
                Cell().Text(e.Status.Label());
                Cell().AlignRight().Text(e.ServiceHours.ToString("0.##"));
                Cell().Text(string.IsNullOrWhiteSpace(e.Remarks) ? "(no remarks)" : e.Remarks);
            }
        });
    }

    private static void StyleHeader(IXLCell cell, string text)
    {
        cell.Value = text;
        cell.Style.Font.SetBold().Font.SetFontColor(XLColor.White);
        cell.Style.Fill.SetBackgroundColor(XLColor.FromHtml(Navy));
        cell.Style.Alignment.SetVertical(XLAlignmentVerticalValues.Center).Alignment.SetWrapText(true);
    }

    private static void FinishTable(IXLWorksheet ws, int columns, int[] widths)
    {
        for (var i = 0; i < columns; i++) ws.Column(i + 1).Width = widths[i];
        var used = ws.RangeUsed();
        if (used is not null)
        {
            used.Style.Alignment.SetVertical(XLAlignmentVerticalValues.Top).Alignment.SetWrapText(true);
            used.SetAutoFilter();
        }
        ws.SheetView.FreezeRows(1);
    }

    private static byte[] Save(XLWorkbook wb)
    {
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private async Task AuditExportAsync(string action, string description)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var actor = await _access.ActorAsync(db);
        AuditLog.Add(db, _clock, actor, action, "Report", "", description);
        await db.SaveChangesAsync();
    }
}
