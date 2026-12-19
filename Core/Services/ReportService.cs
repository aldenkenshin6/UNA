using Microsoft.EntityFrameworkCore;
using UNAFinal.Core.Common;
using UNAFinal.Core.Data;
using UNAFinal.Core.Domain;

namespace UNAFinal.Core.Services;

public sealed class ReportEntry
{
    public string ClientId { get; set; } = "";
    public string Pcn { get; set; } = "";
    public string ClientName { get; set; } = "";
    public string Sector { get; set; } = "";
    public string Concern { get; set; } = "";
    public CaseStatus Status { get; set; }
    public DateTime RegisteredDate { get; set; }
    public double ServiceHours { get; set; }
    public string Remarks { get; set; } = "";
    public bool HasRemarks => !string.IsNullOrWhiteSpace(Remarks);
}

public sealed class ReportView
{
    public string Period { get; set; } = "";
    public ReportType Type { get; set; }
    public string FocalPersonId { get; set; } = "";
    public string FocalPersonName { get; set; } = "";
    public string Sector { get; set; } = "";
    public string? ReportId { get; set; }
    public ReportStatus? Status { get; set; }
    public string OverallRemarks { get; set; } = "";
    public List<ReportEntry> Entries { get; set; } = new();
    public DateTime? SubmittedAt { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public string? ApprovedByName { get; set; }

    public int TotalClients => Entries.Count;
    public double TotalServiceHours => Math.Round(Entries.Sum(e => e.ServiceHours), 2);
    public int ClosedCases => Entries.Count(e => e.Status == CaseStatus.Closed);
    public int ConfirmedCases => Entries.Count(e => e.Status == CaseStatus.Confirmed);
    public int MissingRemarksCount => Entries.Count(e => !e.HasRemarks);
    public bool IsReadOnly => Status is ReportStatus.Submitted or ReportStatus.Approved;

    public List<string> SubmissionIssues()
    {
        var issues = new List<string>();
        if (Entries.Count == 0) issues.Add("There are no eligible clients to report for this period.");
        if (string.IsNullOrWhiteSpace(OverallRemarks)) issues.Add("Overall Focal Person remarks are required.");
        var missing = Entries.Where(e => !e.HasRemarks).ToList();
        if (missing.Count > 0)
            issues.Add($"{missing.Count} client(s) need individual remarks: {string.Join(", ", missing.Select(m => m.ClientName))}.");
        return issues;
    }
}

public sealed class ReportClientFilter
{
    public string? Search { get; set; }
    public CaseStatus? Status { get; set; }
    public string? Sector { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = Paging.DefaultPageSize;
}

public sealed record FilteredEntries(PagedResult<ReportEntry> Page, int FilteredCount, double FilteredServiceHours);

public static class ReportFilter
{
    public static FilteredEntries Apply(IReadOnlyList<ReportEntry> entries, ReportClientFilter f)
    {
        IEnumerable<ReportEntry> q = entries;
        var term = (f.Search ?? "").Trim();
        var termPcnKey = PcnRules.NormalizeKey(term);
        if (term.Length > 0)
            q = q.Where(e => e.ClientName.Contains(term, StringComparison.OrdinalIgnoreCase)
                          || e.Pcn.Contains(term, StringComparison.OrdinalIgnoreCase)
                          || (termPcnKey.Length > 0 && PcnRules.NormalizeKey(e.Pcn).Contains(termPcnKey, StringComparison.Ordinal))
                          || e.Concern.Contains(term, StringComparison.OrdinalIgnoreCase));
        if (f.Status is { } st) q = q.Where(e => e.Status == st);
        if (!string.IsNullOrWhiteSpace(f.Sector)) q = q.Where(e => e.Sector == f.Sector);
        var list = q.ToList();
        return new FilteredEntries(Paging.Page(list, f.Page, f.PageSize), list.Count, Math.Round(list.Sum(e => e.ServiceHours), 2));
    }
}

public sealed class HistoryQuery
{
    public string? Search { get; set; }
    public string? Period { get; set; }
    public ReportType? Type { get; set; }
    public ReportStatus? Status { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = Paging.DefaultPageSize;
}

public sealed record HistorySummary(int Total, int Drafts, int Submitted, int Approved);

public sealed record HistoryRow(string Id, string Period, ReportType Type, int TotalClients, double TotalServiceHours,
    string OverallRemarks, ReportStatus Status, DateTime? SubmittedAt, DateTime? ApprovedAt);

public sealed record HistoryResult(HistorySummary Summary, PagedResult<HistoryRow> Rows);

public sealed class ReportDetail
{
    public string Id { get; set; } = "";
    public string Period { get; set; } = "";
    public ReportType Type { get; set; }
    public ReportStatus Status { get; set; }
    public string FocalPersonName { get; set; } = "";
    public string Sector { get; set; } = "";
    public int TotalClients { get; set; }
    public double TotalServiceHours { get; set; }
    public int ClosedCases { get; set; }
    public string OverallRemarks { get; set; } = "";
    public DateTime? SubmittedAt { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public string? ApprovedByName { get; set; }
    public PagedResult<ReportEntry> Clients { get; set; } = new(Array.Empty<ReportEntry>(), new PageInfo(1, 10, 0));
}

public sealed class ConsolidatedQuery
{
    public string? Search { get; set; }
    public string? Period { get; set; }
    public ReportStatus? Status { get; set; }
    public string? FocalPersonId { get; set; }
    public ReportType? Type { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = Paging.DefaultPageSize;

    public ConsolidatedQuery Clone() => (ConsolidatedQuery)MemberwiseClone();
}

public sealed record ConsolidatedRow(string Id, string FocalPersonId, string FocalPersonName, string Sector, string Period,
    ReportType Type, int TotalClients, double TotalServiceHours, string OverallRemarks, ReportStatus Status,
    DateTime? SubmittedAt, DateTime? ApprovedAt, string? ApprovedByName)
{
    public bool CanApprove => Status == ReportStatus.Submitted;
}

public sealed record PeriodAggregation(
    int Reports,
    int Drafts,
    int Submitted,
    int Approved,
    int UniqueClients,
    int ClosedCases,
    double TotalServiceHours);

public sealed record ReportStatusMetrics(
    ReportStatus Status,
    int Reports,
    int UniqueClients,
    int ClosedCases,
    double TotalServiceHours,
    int MonthlyReports,
    int MonthlyUniqueClients,
    double MonthlyHours,
    int QuarterlyReports,
    int QuarterlyUniqueClients,
    double QuarterlyHours);

public sealed record ConsolidatedTotals(
    int Reports,
    int Drafts,
    int Submitted,
    int Approved,
    int TotalClients,
    double TotalServiceHours,
    int ClosedCases,
    int TotalVisits,
    int TotalAssistanceTransactions,
    PeriodAggregation Monthly,
    PeriodAggregation Quarterly,
    ReportStatusMetrics DraftMetrics,
    ReportStatusMetrics SubmittedMetrics,
    ReportStatusMetrics ApprovedMetrics,
    bool HasMonthlyAndQuarterlyOverlap);

public sealed record ConsolidatedResult(ConsolidatedTotals Totals, PagedResult<ConsolidatedRow> Rows);

public static class ConsolidatedAggregator
{
    public static ConsolidatedTotals Empty => new(
        0, 0, 0, 0, 0, 0, 0, 0, 0,
        new PeriodAggregation(0, 0, 0, 0, 0, 0, 0),
        new PeriodAggregation(0, 0, 0, 0, 0, 0, 0),
        new ReportStatusMetrics(ReportStatus.Draft, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0),
        new ReportStatusMetrics(ReportStatus.Submitted, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0),
        new ReportStatusMetrics(ReportStatus.Approved, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0),
        false);

    public static async Task<ConsolidatedTotals> ComputeAsync(UnaDbContext db, IReadOnlyList<AccomplishmentReport> reports)
    {
        var distinctClientIds = reports
            .SelectMany(r => r.Clients)
            .Select(c => c.SourceClientId)
            .Distinct()
            .ToList();

        var totalVisits = 0;
        var totalTx = 0;
        if (distinctClientIds.Count > 0)
        {
            var intakes = await db.IntakeForms.AsNoTracking()
                .Where(i => distinctClientIds.Contains(i.ClientId))
                .Select(i => new { i.Id, i.AssistanceEntries })
                .ToListAsync();
            totalVisits = intakes.Count;
            totalTx = intakes.Sum(i => i.AssistanceEntries.Count(a =>
                !string.IsNullOrWhiteSpace(a.Purpose) || a.Amount is > 0 || !string.IsNullOrWhiteSpace(a.FundSource)));
        }

        return Summarize(reports, totalVisits, totalTx);
    }

    public static ConsolidatedTotals Compute(IReadOnlyList<ConsolidatedReport> reports)
    {
        var list = reports.Select(r => new AccomplishmentReport
        {
            Id = r.Row.Id,
            FocalPersonId = r.Row.FocalPersonId,
            FocalPersonName = r.Row.FocalPersonName,
            Sector = r.Row.Sector,
            Period = r.Row.Period,
            Type = r.Row.Type,
            TotalClients = r.Row.TotalClients,
            TotalServiceHours = r.Row.TotalServiceHours,
            OverallRemarks = r.Row.OverallRemarks,
            Status = r.Row.Status,
            SubmittedAt = r.Row.SubmittedAt,
            ApprovedAt = r.Row.ApprovedAt,
            ApprovedByName = r.Row.ApprovedByName,
            Clients = r.Clients.Select(c => new AccomplishmentReportClient
            {
                SourceClientId = c.ClientId,
                ClientName = c.ClientName,
                Sector = c.Sector,
                Concern = c.Concern,
                StatusAtSubmission = c.Status,
                RegisteredDate = c.RegisteredDate,
                ServiceHours = c.ServiceHours,
                Remarks = c.Remarks
            }).ToList()
        }).ToList();

        var distinctCount = list.SelectMany(r => r.Clients).Select(c => c.SourceClientId).Distinct().Count();
        return Summarize(list, distinctCount, 0);
    }

    public static ConsolidatedTotals Summarize(IReadOnlyList<AccomplishmentReport> reports, int totalVisits, int totalTransactions)
    {
        var monthly = reports.Where(r => r.Type == ReportType.Monthly).ToList();
        var quarterly = reports.Where(r => r.Type == ReportType.Quarterly).ToList();
        var hasOverlap = monthly.Count > 0 && quarterly.Count > 0;

        var (uniqueClients, closedCases, uniqueHours) = Deduplicate(reports);
        var monthlyAgg = SummarizePeriodGroup(monthly);
        var quarterlyAgg = SummarizePeriodGroup(quarterly);

        return new ConsolidatedTotals(
            Reports: reports.Count,
            Drafts: reports.Count(r => r.Status == ReportStatus.Draft),
            Submitted: reports.Count(r => r.Status == ReportStatus.Submitted),
            Approved: reports.Count(r => r.Status == ReportStatus.Approved),
            TotalClients: uniqueClients,
            TotalServiceHours: uniqueHours,
            ClosedCases: closedCases,
            TotalVisits: totalVisits,
            TotalAssistanceTransactions: totalTransactions,
            Monthly: monthlyAgg,
            Quarterly: quarterlyAgg,
            DraftMetrics: SummarizeStatus(reports, ReportStatus.Draft),
            SubmittedMetrics: SummarizeStatus(reports, ReportStatus.Submitted),
            ApprovedMetrics: SummarizeStatus(reports, ReportStatus.Approved),
            HasMonthlyAndQuarterlyOverlap: hasOverlap);
    }

    public static (int UniqueClients, int ClosedCases, double Hours) Deduplicate(IEnumerable<AccomplishmentReport> reports)
    {
        var grouped = reports
            .SelectMany(r => r.Clients.Select(c => (Report: r, Client: c)))
            .GroupBy(x => x.Client.SourceClientId)
            .ToList();

        var uniqueClients = grouped.Count;
        var closedCases = grouped.Count(g => g.Any(x => x.Client.StatusAtSubmission == CaseStatus.Closed));
        var hours = Math.Round(grouped.Sum(g => g.Max(x => x.Client.ServiceHours)), 2);
        return (uniqueClients, closedCases, hours);
    }

    private static PeriodAggregation SummarizePeriodGroup(List<AccomplishmentReport> group)
    {
        var (u, c, h) = Deduplicate(group);
        return new PeriodAggregation(
            Reports: group.Count,
            Drafts: group.Count(r => r.Status == ReportStatus.Draft),
            Submitted: group.Count(r => r.Status == ReportStatus.Submitted),
            Approved: group.Count(r => r.Status == ReportStatus.Approved),
            UniqueClients: u,
            ClosedCases: c,
            TotalServiceHours: h);
    }

    private static ReportStatusMetrics SummarizeStatus(IReadOnlyList<AccomplishmentReport> reports, ReportStatus status)
    {
        var matching = reports.Where(r => r.Status == status).ToList();
        var monthly = matching.Where(r => r.Type == ReportType.Monthly).ToList();
        var quarterly = matching.Where(r => r.Type == ReportType.Quarterly).ToList();

        var (u, c, h) = Deduplicate(matching);
        var (mu, _, mh) = Deduplicate(monthly);
        var (qu, _, qh) = Deduplicate(quarterly);

        return new ReportStatusMetrics(status, matching.Count, u, c, h,
            monthly.Count, mu, mh,
            quarterly.Count, qu, qh);
    }
}

public sealed class ConsolidatedReport
{
    public ConsolidatedRow Row { get; set; } = null!;
    public List<ReportEntry> Clients { get; set; } = new();
}

public sealed class ReportService
{
    public const int ClientPageSize = 10;
    private const int MaxRemarksLength = 2000;

    private readonly IDbContextFactory<UnaDbContext> _factory;
    private readonly AccessService _access;
    private readonly IClock _clock;
    private readonly IntakeOfficeConfig _config;

    public ReportService(IDbContextFactory<UnaDbContext> factory, AccessService access, IClock clock, IntakeOfficeConfig? config = null)
    {
        _factory = factory; _access = access; _clock = clock; _config = config ?? new IntakeOfficeConfig();
    }

    public IReadOnlyList<string> GetPeriods() => ReportPeriods.List(_clock.Today);

    public async Task<ServiceResult<ReportView>> GetReportAsync(string period)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var actor = await _access.ActorAsync(db);
        if (actor is null) return ServiceResult<ReportView>.From(_access.MissingActorError());
        if (actor.Role != UserRole.FocalPerson) return ServiceResult<ReportView>.From(AccessService.FocalOnly());
        var canonical = ReportPeriods.Normalize(period);
        if (canonical is null || !ReportPeriods.IsValid(canonical, _clock.Today))
            return ServiceResult<ReportView>.Fail(ErrorCode.Validation, "Select a valid reporting period.");

        var view = await BuildViewAsync(db, actor, canonical);
        return ServiceResult<ReportView>.Ok(view);
    }

    private async Task<ReportView> BuildViewAsync(UnaDbContext db, User actor, string period)
    {
        ReportPeriods.TryParse(period, out var type, out var start, out var end);
        var existing = await db.Reports.AsNoTracking().Include(r => r.Clients)
            .FirstOrDefaultAsync(r => r.FocalPersonId == actor.Id && r.Period == period);

        var view = new ReportView
        {
            Period = period, Type = type, FocalPersonId = actor.Id, FocalPersonName = actor.Name,
            Sector = actor.Sector ?? "—"
        };

        async Task<List<ReportEntry>> SnapshotEntriesAsync()
        {
            var snapIds = existing!.Clients.Select(c => c.SourceClientId).Distinct().ToList();
            var pcns = snapIds.Count == 0
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : await db.Clients.AsNoTracking()
                    .Where(c => snapIds.Contains(c.Id))
                    .ToDictionaryAsync(c => c.Id, c => c.Pcn);

            return existing.Clients.OrderBy(c => c.ClientName)
                .Select(c => new ReportEntry
                {
                    ClientId = c.SourceClientId,
                    Pcn = pcns.GetValueOrDefault(c.SourceClientId, ""),
                    ClientName = c.ClientName, Sector = c.Sector, Concern = c.Concern,
                    Status = c.StatusAtSubmission, RegisteredDate = c.RegisteredDate, ServiceHours = c.ServiceHours,
                    Remarks = c.Remarks
                }).ToList();
        }

        if (existing is not null)
        {
            view.ReportId = existing.Id; view.Status = existing.Status; view.OverallRemarks = existing.OverallRemarks;
            view.SubmittedAt = existing.SubmittedAt; view.ApprovedAt = existing.ApprovedAt;
            view.ApprovedByName = existing.ApprovedByName; view.Sector = existing.Sector;
        }

        if (existing is { Status: ReportStatus.Submitted or ReportStatus.Approved })
        {
            view.Entries = await SnapshotEntriesAsync();
            return view;
        }

        var live = await LiveEntriesAsync(db, actor, _config, start, end);
        if (existing is null)
        {
            view.Entries = live;
        }
        else
        {
            // Drafts always refresh live client status, service hours, sector, concern, and period eligibility
            // while preserving saved remarks from either the live client record or the draft snapshot.
            var savedRemarks = existing.Clients
                .Where(c => !string.IsNullOrWhiteSpace(c.Remarks))
                .GroupBy(c => c.SourceClientId)
                .ToDictionary(g => g.Key, g => g.First().Remarks);

            foreach (var entry in live)
            {
                if (string.IsNullOrWhiteSpace(entry.Remarks) && savedRemarks.TryGetValue(entry.ClientId, out var prev))
                    entry.Remarks = prev;
            }
            view.Entries = live.OrderBy(e => e.ClientName).ToList();
        }
        return view;
    }

    private static async Task<List<ReportEntry>> LiveEntriesAsync(
        UnaDbContext db, User actor, IntakeOfficeConfig config, DateTime start, DateTime end)
    {
        var baseQuery = config.ReportingOwnership == ReportingOwnershipMode.AssignedFocalPersonOnly
            ? db.Clients.AsNoTracking().Where(c => c.AssignedFocalPersonId == actor.Id)
            : AccessService.Scope(db.Clients.AsNoTracking(), actor);

        var rows = await baseQuery
            .Where(c => (c.Status == CaseStatus.Confirmed || c.Status == CaseStatus.Closed)
                        && (c.ClosedDate ?? c.ConfirmedDate) >= start && (c.ClosedDate ?? c.ConfirmedDate) < end)
            .OrderBy(c => c.FullName)
            .Select(c => new ReportEntry
            {
                ClientId = c.Id, Pcn = c.Pcn, ClientName = c.FullName, Sector = c.Sector, Concern = c.Concern, Status = c.Status,
                RegisteredDate = c.RegisteredDate, ServiceHours = c.ServiceHours, Remarks = c.AccomplishmentRemarks
            }).ToListAsync();
        return rows;
    }

    public async Task<ServiceResult> SaveClientRemarksAsync(string period, string clientId, string? remarks)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var actor = await _access.ActorAsync(db);
        if (actor is null) return _access.MissingActorError();
        if (actor.Role != UserRole.FocalPerson) return AccessService.FocalOnly();
        var canonical = ReportPeriods.Normalize(period);
        if (canonical is null || !ReportPeriods.IsValid(canonical, _clock.Today))
            return ServiceResult.Fail(ErrorCode.Validation, "Select a valid reporting period.");

        var clean = (remarks ?? "").Trim();
        if (clean.Length == 0) return ServiceResult.Fail(ErrorCode.Validation, "Enter the client's accomplishment remarks.");
        if (clean.Length > MaxRemarksLength)
            return ServiceResult.Fail(ErrorCode.Validation, $"Remarks must be {MaxRemarksLength} characters or fewer.");

        var view = await BuildViewAsync(db, actor, canonical);
        if (view.IsReadOnly)
            return ServiceResult.Fail(ErrorCode.InvalidState, $"The {view.Status} report for {canonical} is read-only.");
        if (view.Entries.All(e => e.ClientId != clientId))
            return ServiceResult.Fail(ErrorCode.Forbidden, "This client is not part of the selected report.");

        var (_, client, error) = await ClientService.LoadForFocalAsync(db, _access, clientId);
        if (error is not null) return error;

        client!.AccomplishmentRemarks = clean;
        var draftId = await db.Reports
            .Where(r => r.FocalPersonId == actor.Id && r.Period == canonical && r.Status == ReportStatus.Draft)
            .Select(r => r.Id).FirstOrDefaultAsync();
        if (!string.IsNullOrWhiteSpace(draftId))
        {
            var snap = await db.ReportClients.FirstOrDefaultAsync(c => c.ReportId == draftId && c.SourceClientId == clientId);
            if (snap is not null) snap.Remarks = clean;
        }

        AuditLog.Add(db, _clock, actor, AuditActions.ClientRemarksUpdated, "Client", clientId,
            $"Saved accomplishment remarks for {{client}} ({canonical}).", clientId);
        await db.SaveChangesAsync();
        return ServiceResult.Ok();
    }

    public async Task<ServiceResult<string>> SaveDraftAsync(string period, string? overallRemarks)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var prepared = await PrepareAsync(db, period, overallRemarks);
        if (prepared.Error is not null) return ServiceResult<string>.From(prepared.Error);
        var (actor, canonical, view, remarks) = (prepared.Actor!, prepared.Period!, prepared.View!, prepared.Remarks);

        if (view.IsReadOnly)
            return ServiceResult<string>.Fail(ErrorCode.InvalidState,
                $"The {view.Status} report for {canonical} is read-only and cannot be saved as a draft.");

        var report = await UpsertAsync(db, actor, view, remarks, ReportStatus.Draft);
        await db.SaveChangesAsync();
        return ServiceResult<string>.Ok(report.Id);
    }

    public async Task<ServiceResult<string>> SubmitAsync(string period, string? overallRemarks)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var prepared = await PrepareAsync(db, period, overallRemarks);
        if (prepared.Error is not null) return ServiceResult<string>.From(prepared.Error);
        var (actor, canonical, view, remarks) = (prepared.Actor!, prepared.Period!, prepared.View!, prepared.Remarks);

        if (view.Status == ReportStatus.Approved)
            return ServiceResult<string>.Fail(ErrorCode.InvalidState, "This report is already approved and cannot be resubmitted.");
        if (view.Status == ReportStatus.Submitted)
            return ServiceResult<string>.Fail(ErrorCode.InvalidState, "This report has already been submitted and cannot be resubmitted.");

        view.OverallRemarks = remarks;
        var issues = view.SubmissionIssues();
        if (issues.Count > 0)
            return ServiceResult<string>.Fail(ErrorCode.Validation, issues);

        var report = await UpsertAsync(db, actor, view, remarks, ReportStatus.Submitted);
        await db.SaveChangesAsync();
        return ServiceResult<string>.Ok(report.Id);
    }

    private sealed record Prepared(User? Actor, string? Period, ReportView? View, string Remarks, ServiceResult? Error);

    private async Task<Prepared> PrepareAsync(UnaDbContext db, string period, string? overallRemarks)
    {
        var actor = await _access.ActorAsync(db);
        if (actor is null) return new(null, null, null, "", _access.MissingActorError());
        if (actor.Role != UserRole.FocalPerson) return new(actor, null, null, "", AccessService.FocalOnly());
        var canonical = ReportPeriods.Normalize(period);
        if (canonical is null || !ReportPeriods.IsValid(canonical, _clock.Today))
            return new(actor, null, null, "", ServiceResult.Fail(ErrorCode.Validation, "Select a valid reporting period."));
        var remarks = (overallRemarks ?? "").Trim();
        if (remarks.Length > 4000)
            return new(actor, canonical, null, remarks, ServiceResult.Fail(ErrorCode.Validation, "Overall remarks must be 4000 characters or fewer."));
        var view = await BuildViewAsync(db, actor, canonical);
        return new(actor, canonical, view, remarks, null);
    }

    private async Task<AccomplishmentReport> UpsertAsync(UnaDbContext db, User actor, ReportView view, string remarks, ReportStatus status)
    {
        var report = await db.Reports.Include(r => r.Clients)
            .FirstOrDefaultAsync(r => r.FocalPersonId == actor.Id && r.Period == view.Period);
        if (report is { Status: ReportStatus.Submitted or ReportStatus.Approved })
            throw new InvalidOperationException($"Cannot modify historical {report.Status} report {report.Period}.");

        var isNew = report is null;
        var now = _clock.UtcNow;
        var previous = report?.Status.Label();

        if (report is null)
        {
            report = new AccomplishmentReport { FocalPersonId = actor.Id, Period = view.Period, CreatedAt = now };
            db.Reports.Add(report);
        }

        report.FocalPersonName = actor.Name;
        report.Sector = actor.Sector ?? "—";
        report.Type = view.Type;
        report.OverallRemarks = remarks;
        report.TotalClients = view.TotalClients;
        report.TotalServiceHours = view.TotalServiceHours;
        report.ClosedCases = view.ClosedCases;
        report.Status = status;
        report.UpdatedAt = now;
        report.SubmittedAt = status == ReportStatus.Submitted ? now : null;
        report.ApprovedAt = null; report.ApprovedById = null; report.ApprovedByName = null;

        db.ReportClients.RemoveRange(report.Clients);
        report.Clients = view.Entries.Select(e => new AccomplishmentReportClient
        {
            SourceClientId = e.ClientId, ClientName = e.ClientName, Sector = e.Sector, Concern = e.Concern,
            StatusAtSubmission = e.Status, RegisteredDate = e.RegisteredDate, ServiceHours = e.ServiceHours,
            Remarks = e.Remarks
        }).ToList();

        await db.SaveChangesAsync();
        var action = status == ReportStatus.Submitted ? AuditActions.ReportSubmitted
            : isNew ? AuditActions.DraftCreated : AuditActions.DraftUpdated;
        AuditLog.Add(db, _clock, actor, action, "Report", report.Id,
            $"{action}: {view.Period} ({view.TotalClients} clients, {view.TotalServiceHours:0.##} service hours).",
            null, previous, status.Label());
        return report;
    }

    public async Task<ServiceResult<HistoryResult>> GetHistoryAsync(HistoryQuery q)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var actor = await _access.ActorAsync(db);
        if (actor is null) return ServiceResult<HistoryResult>.From(_access.MissingActorError());
        if (actor.Role != UserRole.FocalPerson) return ServiceResult<HistoryResult>.From(AccessService.FocalOnly());

        var all = await db.Reports.AsNoTracking().Where(r => r.FocalPersonId == actor.Id)
            .Select(r => new HistoryRow(r.Id, r.Period, r.Type, r.TotalClients, r.TotalServiceHours,
                r.OverallRemarks, r.Status, r.SubmittedAt, r.ApprovedAt)).ToListAsync();

        var summary = new HistorySummary(all.Count, all.Count(r => r.Status == ReportStatus.Draft),
            all.Count(r => r.Status == ReportStatus.Submitted), all.Count(r => r.Status == ReportStatus.Approved));

        IEnumerable<HistoryRow> f = all;
        var term = (q.Search ?? "").Trim();
        if (term.Length > 0)
            f = f.Where(r => r.Period.Contains(term, StringComparison.OrdinalIgnoreCase)
                          || r.OverallRemarks.Contains(term, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(q.Period)) f = f.Where(r => r.Period == q.Period);
        if (q.Type is { } t) f = f.Where(r => r.Type == t);
        if (q.Status is { } s) f = f.Where(r => r.Status == s);

        var ordered = f.OrderByDescending(r => ReportPeriods.SortKey(r.Period).Start)
                       .ThenBy(r => ReportPeriods.SortKey(r.Period).TypeOrder).ToList();
        return ServiceResult<HistoryResult>.Ok(new HistoryResult(summary, Paging.Page(ordered, q.Page, q.PageSize)));
    }

    public async Task<ServiceResult<ReportDetail>> GetDetailAsync(string reportId, int clientPage = 1, int clientPageSize = ClientPageSize)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var actor = await _access.ActorAsync(db);
        if (actor is null) return ServiceResult<ReportDetail>.From(_access.MissingActorError());

        var report = await db.Reports.AsNoTracking().Include(r => r.Clients).FirstOrDefaultAsync(r => r.Id == reportId);
        if (report is null) return ServiceResult<ReportDetail>.Fail(ErrorCode.NotFound, "Report not found.");
        if (actor.Role == UserRole.FocalPerson && report.FocalPersonId != actor.Id)
            return ServiceResult<ReportDetail>.Fail(ErrorCode.Forbidden, "You are not authorized to view this report.");

        var entries = ToEntries(report, actor);
        var pageSize = Math.Max(1, clientPageSize);
        return ServiceResult<ReportDetail>.Ok(new ReportDetail
        {
            Id = report.Id, Period = report.Period, Type = report.Type, Status = report.Status,
            FocalPersonName = report.FocalPersonName, Sector = report.Sector,
            TotalClients = report.TotalClients, TotalServiceHours = report.TotalServiceHours,
            ClosedCases = report.ClosedCases, OverallRemarks = report.OverallRemarks,
            SubmittedAt = report.SubmittedAt, ApprovedAt = report.ApprovedAt, ApprovedByName = report.ApprovedByName,
            Clients = Paging.Page(entries, clientPage, pageSize)
        });
    }

    private static List<ReportEntry> ToEntries(AccomplishmentReport report, User viewer) =>
        report.Clients.OrderBy(c => c.ClientName).Select(c => new ReportEntry
        {
            ClientId = c.SourceClientId,
            ClientName = AccessService.DisplayName(viewer, c.ClientName),
            Sector = c.Sector, Concern = c.Concern, Status = c.StatusAtSubmission,
            RegisteredDate = c.RegisteredDate, ServiceHours = c.ServiceHours, Remarks = c.Remarks
        }).ToList();

    private static IEnumerable<ConsolidatedRow> FilterRows(IEnumerable<ConsolidatedRow> rows, ConsolidatedQuery q)
    {
        var term = (q.Search ?? "").Trim();
        if (term.Length > 0)
            rows = rows.Where(r => r.FocalPersonName.Contains(term, StringComparison.OrdinalIgnoreCase)
                                || r.Period.Contains(term, StringComparison.OrdinalIgnoreCase)
                                || r.OverallRemarks.Contains(term, StringComparison.OrdinalIgnoreCase)
                                || r.Sector.Contains(term, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(q.Period)) rows = rows.Where(r => r.Period == q.Period);
        if (q.Status is { } s) rows = rows.Where(r => r.Status == s);
        if (!string.IsNullOrWhiteSpace(q.FocalPersonId)) rows = rows.Where(r => r.FocalPersonId == q.FocalPersonId);
        if (q.Type is { } t) rows = rows.Where(r => r.Type == t);
        return rows.OrderByDescending(r => ReportPeriods.SortKey(r.Period).Start)
                   .ThenBy(r => ReportPeriods.SortKey(r.Period).TypeOrder)
                   .ThenBy(r => r.FocalPersonName);
    }

    private static ConsolidatedRow ToRow(AccomplishmentReport r) =>
        new(r.Id, r.FocalPersonId, r.FocalPersonName, r.Sector, r.Period, r.Type, r.TotalClients,
            r.TotalServiceHours, r.OverallRemarks, r.Status, r.SubmittedAt, r.ApprovedAt, r.ApprovedByName);

    public async Task<ServiceResult<ConsolidatedResult>> GetConsolidatedAsync(ConsolidatedQuery q)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var actor = await _access.ActorAsync(db);
        if (actor is null) return ServiceResult<ConsolidatedResult>.From(AccessService.NotSignedIn());
        if (actor.Role != UserRole.Administrator) return ServiceResult<ConsolidatedResult>.From(AccessService.AdminOnly());

        var entities = await db.Reports.AsNoTracking().Include(r => r.Clients).ToListAsync();
        var byId = entities.ToDictionary(r => r.Id);
        var filteredRows = FilterRows(entities.Select(ToRow), q).ToList();
        var filteredEntities = filteredRows.Select(r => byId[r.Id]).ToList();
        var totals = await ConsolidatedAggregator.ComputeAsync(db, filteredEntities);
        return ServiceResult<ConsolidatedResult>.Ok(new ConsolidatedResult(totals, Paging.Page(filteredRows, q.Page, q.PageSize)));
    }

    public async Task<ServiceResult<List<ConsolidatedReport>>> GetConsolidatedForExportAsync(ConsolidatedQuery q)
    {
        var bundle = await GetConsolidatedExportBundleAsync(q);
        if (!bundle.Success) return ServiceResult<List<ConsolidatedReport>>.From(bundle);
        return ServiceResult<List<ConsolidatedReport>>.Ok(bundle.Value!.Reports);
    }

    public async Task<ServiceResult<(List<ConsolidatedReport> Reports, ConsolidatedTotals Totals)>> GetConsolidatedExportBundleAsync(ConsolidatedQuery q)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var actor = await _access.ActorAsync(db);
        if (actor is null) return ServiceResult<(List<ConsolidatedReport>, ConsolidatedTotals)>.From(AccessService.NotSignedIn());
        if (actor.Role != UserRole.Administrator) return ServiceResult<(List<ConsolidatedReport>, ConsolidatedTotals)>.From(AccessService.AdminOnly());

        var reports = await db.Reports.AsNoTracking().Include(r => r.Clients).ToListAsync();
        var byId = reports.ToDictionary(r => r.Id);
        var rows = FilterRows(reports.Select(ToRow), q).ToList();
        var filteredEntities = rows.Select(row => byId[row.Id]).ToList();
        var totals = await ConsolidatedAggregator.ComputeAsync(db, filteredEntities);
        var result = rows.Select(row => new ConsolidatedReport { Row = row, Clients = ToEntries(byId[row.Id], actor) }).ToList();
        return ServiceResult<(List<ConsolidatedReport>, ConsolidatedTotals)>.Ok((result, totals));
    }

    public async Task<ServiceResult> ApproveAsync(string reportId)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var actor = await _access.ActorAsync(db);
        if (actor is null) return _access.MissingActorError();
        if (actor.Role != UserRole.Administrator) return AccessService.AdminOnly();

        var report = await db.Reports.FirstOrDefaultAsync(r => r.Id == reportId);
        if (report is null) return ServiceResult.Fail(ErrorCode.NotFound, "Report not found.");
        if (report.Status == ReportStatus.Draft)
            return ServiceResult.Fail(ErrorCode.InvalidState, "A draft report cannot be approved. It must be submitted first.");
        if (report.Status == ReportStatus.Approved)
            return ServiceResult.Fail(ErrorCode.InvalidState, "This report has already been approved.");

        report.Status = ReportStatus.Approved;
        report.ApprovedAt = _clock.UtcNow;
        report.ApprovedById = actor.Id;
        report.ApprovedByName = actor.Name;
        report.UpdatedAt = _clock.UtcNow;
        AuditLog.Add(db, _clock, actor, AuditActions.ReportApproved, "Report", report.Id,
            $"Approved the {report.Period} report of {report.FocalPersonName}.", null,
            ReportStatus.Submitted.Label(), ReportStatus.Approved.Label());
        await db.SaveChangesAsync();
        return ServiceResult.Ok();
    }
}
