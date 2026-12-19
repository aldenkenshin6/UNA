using Microsoft.EntityFrameworkCore;
using UNAFinal.Core.Common;
using UNAFinal.Core.Data;
using UNAFinal.Core.Domain;

namespace UNAFinal.Core.Services;

public sealed record Series(IReadOnlyList<string> Labels, IReadOnlyList<double> Values)
{
    public static Series Empty => new(Array.Empty<string>(), Array.Empty<double>());
    public double Total => Values.Sum();
}

public sealed record Indicator(string Label, string Value, string? Note = null);

public sealed record UpcomingFollowUpRow(
    string ClientId,
    string DisplayId,
    string ClientName,
    string Sector,
    CaseStatus Status,
    bool IsDirectlyAssigned,
    DateTime? LastContactDate,
    string Reason,
    string Pcn = "");

public sealed record FocalTransactionRow(
    string ClientId,
    string ClientName,
    string TransactionType,
    string Summary,
    DateTime TransactionDate,
    bool IsDirectlyAssigned);

public sealed record AdminTransactionRow(
    string ClientId,
    string MaskedClientName,
    string TransactionType,
    string Sector,
    string Summary,
    DateTime TransactionDate);

public sealed class FocalDashboardData
{
    public int TotalClients { get; init; }
    public int DirectlyAssignedClients { get; init; }
    public int AdditionalSectorClients { get; init; }
    public int ActiveCases { get; init; }
    public int PendingDocuments { get; init; }
    public int PendingIntakes { get; init; }
    public int SubmittedIntakes { get; init; }
    public int ReviewedIntakes { get; init; }
    public int ConfirmedCases { get; init; }
    public int ClosedCases { get; init; }
    public int CompletedCases => ConfirmedCases + ClosedCases;
    public double TotalServiceHours { get; init; }
    public Series MonthlyVolume { get; init; } = Series.Empty;
    public Series StatusDistribution { get; init; } = Series.Empty;
    public Series SexDistribution { get; init; } = Series.Empty;
    public Series CivilStatus { get; init; } = Series.Empty;
    public Series ConcernDistribution { get; init; } = Series.Empty;
    public List<Indicator> Indicators { get; init; } = new();
    public List<UpcomingFollowUpRow> UpcomingFollowUps { get; init; } = new();
    public List<FocalTransactionRow> RecentTransactions { get; init; } = new();
}

public sealed record MaskedClientRow(string Id, string MaskedName, string Sector, string Concern, CaseStatus Status, DateTime RegisteredDate);

public sealed record WorkloadRow(string FocalPersonId, string FocalPersonName, string? Sector, int Clients, int ActiveCases,
    int Confirmed, int Closed, double ServiceHours, int PermittedCaseload = 0);

public sealed class AdminDashboardData
{
    public int TotalClients { get; init; }
    public int ActiveCases { get; init; }
    public int PendingDocuments { get; init; }
    public int CompletedCases { get; init; }
    public int TotalReferrals { get; init; }
    public int PendingIntakeReviews { get; init; }
    public int FocalPersonCount { get; init; }
    public int Drafts { get; init; }
    public int Submitted { get; init; }
    public int Approved { get; init; }
    public int MonthlyReportedUniqueClients { get; init; }
    public int QuarterlyReportedUniqueClients { get; init; }
    public double TotalServiceHours { get; init; }
    public Series MonthlyCaseVolume { get; init; } = Series.Empty;
    public Series MonthlyReferralVolume { get; init; } = Series.Empty;
    public Series SectorDistribution { get; init; } = Series.Empty;
    public Series ServiceHoursBySector { get; init; } = Series.Empty;
    public Series StatusDistribution { get; init; } = Series.Empty;
    public Series ConcernDistribution { get; init; } = Series.Empty;
    public Series SexDistribution { get; init; } = Series.Empty;
    public Series ReportStatus { get; init; } = Series.Empty;
    public Series ReportedClientsByPeriod { get; init; } = Series.Empty;
    public Series ReportedHoursByPeriod { get; init; } = Series.Empty;
    public Series QuarterlyReportedClients { get; init; } = Series.Empty;
    public Series QuarterlyReportedHours { get; init; } = Series.Empty;
    public List<WorkloadRow> Workload { get; init; } = new();
    public List<MaskedClientRow> RecentClients { get; init; } = new();
    public List<AdminTransactionRow> RecentTransactions { get; init; } = new();
    public List<Indicator> Indicators { get; init; } = new();
}

public sealed class DecisionSupportData
{
    public Series MonthlyCaseVolume { get; init; } = Series.Empty;
    public Series SectorDistribution { get; init; } = Series.Empty;
    public Series StatusDistribution { get; init; } = Series.Empty;
    public Series ServiceHoursBySector { get; init; } = Series.Empty;
    public Series ReportStatusTotals { get; init; } = Series.Empty;
    public Series ReportedClientsByPeriod { get; init; } = Series.Empty;
    public Series ReportedHoursByPeriod { get; init; } = Series.Empty;
    public Series QuarterlyReportedClients { get; init; } = Series.Empty;
    public Series QuarterlyReportedHours { get; init; } = Series.Empty;
    public ConsolidatedTotals ReportSummary { get; init; } = ConsolidatedAggregator.Empty;
    public List<WorkloadRow> Workload { get; init; } = new();
    public List<MaskedClientRow> RecentCompletions { get; init; } = new();
    public int TotalCases { get; init; }
    public double TotalServiceHours { get; init; }
}

public sealed class DashboardService
{
    private readonly IDbContextFactory<UnaDbContext> _factory;
    private readonly AccessService _access;
    private readonly IClock _clock;

    public DashboardService(IDbContextFactory<UnaDbContext> factory, AccessService access, IClock? clock = null)
    {
        _factory = factory;
        _access = access;
        _clock = clock ?? new SystemClock();
    }

    private sealed record Row(string Id, string Pcn, string FullName, int Age, string Sex, string CivilStatus, string Sector, string Concern,
        CaseStatus Status, DateTime RegisteredDate, DateTime? ConfirmedDate, DateTime? ClosedDate,
        string FocalId, double Hours, int DocsDone, int DocsTotal, bool IntakeDone, int Referrals);

    private static async Task<List<Row>> LoadRowsAsync(IQueryable<Client> scoped) =>
        await scoped.Select(c => new Row(c.Id, c.Pcn, c.FullName, c.Age, c.Sex, c.CivilStatus, c.Sector, c.Concern, c.Status,
            c.RegisteredDate, c.ConfirmedDate, c.ClosedDate,
            c.AssignedFocalPersonId, c.ServiceHours, c.Documents.Count(d => d.IsComplete),
            c.Documents.Count(), c.Intakes.Any(i => i.IsCompleted), c.Referrals.Count())).ToListAsync();

    private static Series CountBy(IEnumerable<Row> rows, Func<Row, string> key, IEnumerable<string>? order = null)
    {
        var groups = rows.GroupBy(key).ToDictionary(g => g.Key, g => g.Count());
        var labels = (order ?? groups.Keys.OrderByDescending(k => groups[k]).ThenBy(k => k)).ToList();
        if (order is null) labels = labels.Where(groups.ContainsKey).ToList();
        return new Series(labels, labels.Select(l => (double)groups.GetValueOrDefault(l)).ToList());
    }

    private static Series Monthly(IEnumerable<DateTime> dates)
    {
        var list = dates.Select(d => new DateTime(d.Year, d.Month, 1)).ToList();
        if (list.Count == 0) return Series.Empty;
        var start = list.Min(); var end = list.Max();
        if ((end.Year - start.Year) * 12 + end.Month - start.Month >= 12) start = end.AddMonths(-11);
        var labels = new List<string>(); var values = new List<double>();
        for (var m = start; m <= end; m = m.AddMonths(1))
        {
            labels.Add($"{m:MMM yyyy}");
            values.Add(list.Count(d => d == m));
        }
        return new Series(labels, values);
    }

    private static (Series Clients, Series Hours) BuildPeriodSeries(IEnumerable<AccomplishmentReport> subset)
    {
        var groups = subset
            .Where(r => r.Status is ReportStatus.Submitted or ReportStatus.Approved)
            .GroupBy(r => r.Period)
            .OrderBy(g => ReportPeriods.SortKey(g.Key).Start)
            .ToList();

        var labels = new List<string>();
        var clientVals = new List<double>();
        var hourVals = new List<double>();
        foreach (var g in groups)
        {
            var (u, _, h) = ConsolidatedAggregator.Deduplicate(g);
            labels.Add(g.Key);
            clientVals.Add(u);
            hourVals.Add(h);
        }
        return (new Series(labels, clientVals), new Series(labels, hourVals));
    }

    public async Task<ServiceResult<FocalDashboardData>> GetFocalAsync()
    {
        await using var db = await _factory.CreateDbContextAsync();
        var actor = await _access.ActorAsync(db);
        if (actor is null) return ServiceResult<FocalDashboardData>.From(_access.MissingActorError());
        if (actor.Role != UserRole.FocalPerson) return ServiceResult<FocalDashboardData>.From(AccessService.FocalOnly());

        var rows = await LoadRowsAsync(AccessService.Scope(db.Clients.AsNoTracking(), actor));
        var scopedClientIds = rows.Select(r => r.Id).ToHashSet();
        var rowById = rows.ToDictionary(r => r.Id);

        var intakes = await db.IntakeForms.AsNoTracking()
            .Where(i => scopedClientIds.Contains(i.ClientId))
            .Select(i => new { i.Id, i.ClientId, i.IntakeCode, i.Status, i.SubmittedAt, i.ReviewedAt, i.UpdatedAt, i.Visit })
            .ToListAsync();

        var referrals = await db.Referrals.AsNoTracking()
            .Where(r => scopedClientIds.Contains(r.ClientId))
            .Select(r => new { r.Id, r.ClientId, r.ReceivingOffice, r.ReferralDate })
            .ToListAsync();

        var comms = await db.Communications.AsNoTracking()
            .Where(c => scopedClientIds.Contains(c.ClientId))
            .Select(c => new { c.Id, c.ClientId, c.Type, c.Notes, c.Date })
            .ToListAsync();

        var lastCommByClient = comms.GroupBy(c => c.ClientId)
            .ToDictionary(g => g.Key, g => g.Max(x => x.Date));

        var directCount = rows.Count(r => r.FocalId == actor.Id);
        var sectorOnlyCount = rows.Count - directCount;

        var pendingDocs = rows.Count(r => r.Status == CaseStatus.PendingDocuments);
        var submittedIntakes = intakes.Count(i => i.Status == IntakeWorkflowStatus.SubmittedForReview);
        var reviewedIntakes = intakes.Count(i => i.Status == IntakeWorkflowStatus.Reviewed);
        var pendingIntakes = rows.Count(r => !r.IntakeDone);

        var cutoffFollowUp = _clock.Today.AddDays(-7);
        var followUps = rows
            .Where(r => r.Status.IsActive())
            .Select(r =>
            {
                var lastComm = lastCommByClient.TryGetValue(r.Id, out var d) ? d : (DateTime?)null;
                var reason = r.Status switch
                {
                    CaseStatus.PendingDocuments => $"Awaiting document verification ({r.DocsDone}/{r.DocsTotal})",
                    CaseStatus.ReadyForIntake when !r.IntakeDone => "Documents complete — awaiting intake interview",
                    CaseStatus.ReadyForIntake => "Intake submitted — review or prepare referral",
                    CaseStatus.Referred when lastComm is null || lastComm < cutoffFollowUp => "Referred — follow up with receiving office",
                    CaseStatus.InProgress when lastComm is null || lastComm < cutoffFollowUp => "In Progress — check service delivery status",
                    _ => lastComm is null ? "No logged client contact yet" : $"Last contact {DateDisplay.Date(lastComm.Value)}"
                };
                return new UpcomingFollowUpRow(
                    r.Id,
                    Client.DisplayId(r.Id),
                    r.FullName,
                    r.Sector,
                    r.Status,
                    r.FocalId == actor.Id,
                    lastComm,
                    reason,
                    r.Pcn);
            })
            .OrderBy(f => f.LastContactDate ?? DateTime.MinValue)
            .ThenBy(f => f.Status)
            .ToList();

        var recentTx = new List<FocalTransactionRow>();
        foreach (var r in referrals)
        {
            if (!rowById.TryGetValue(r.ClientId, out var cl)) continue;
            recentTx.Add(new FocalTransactionRow(cl.Id, cl.FullName, "Referral", $"Referred to {r.ReceivingOffice}", r.ReferralDate, cl.FocalId == actor.Id));
        }
        foreach (var m in comms)
        {
            if (!rowById.TryGetValue(m.ClientId, out var cl)) continue;
            recentTx.Add(new FocalTransactionRow(cl.Id, cl.FullName, $"Follow-up ({m.Type.Label()})", m.Notes, m.Date, cl.FocalId == actor.Id));
        }
        foreach (var i in intakes.Where(x => x.Status != IntakeWorkflowStatus.Draft))
        {
            if (!rowById.TryGetValue(i.ClientId, out var cl)) continue;
            var txDate = (i.ReviewedAt ?? i.SubmittedAt ?? i.UpdatedAt).Date;
            var txType = i.Status == IntakeWorkflowStatus.Reviewed ? "Intake Reviewed" : "Intake Submitted";
            recentTx.Add(new FocalTransactionRow(cl.Id, cl.FullName, txType, $"{i.IntakeCode} ({i.Visit.Program})", txDate, cl.FocalId == actor.Id));
        }
        foreach (var cl in rows.Where(c => c.Status is CaseStatus.Confirmed or CaseStatus.Closed))
        {
            var dt = (cl.ClosedDate ?? cl.ConfirmedDate ?? cl.RegisteredDate).Date;
            recentTx.Add(new FocalTransactionRow(cl.Id, cl.FullName, cl.Status.Label(), cl.Concern, dt, cl.FocalId == actor.Id));
        }

        var orderedTx = recentTx.OrderByDescending(t => t.TransactionDate).ThenBy(t => t.ClientName).Take(60).ToList();

        var total = rows.Count;
        var docsTotal = rows.Sum(r => r.DocsTotal);
        var docsDone = rows.Sum(r => r.DocsDone);

        var data = new FocalDashboardData
        {
            TotalClients = total,
            DirectlyAssignedClients = directCount,
            AdditionalSectorClients = sectorOnlyCount,
            ActiveCases = rows.Count(r => r.Status.IsActive()),
            PendingDocuments = pendingDocs,
            PendingIntakes = pendingIntakes,
            SubmittedIntakes = submittedIntakes,
            ReviewedIntakes = reviewedIntakes,
            ConfirmedCases = rows.Count(r => r.Status == CaseStatus.Confirmed),
            ClosedCases = rows.Count(r => r.Status == CaseStatus.Closed),
            TotalServiceHours = Math.Round(rows.Sum(r => r.Hours), 2),
            MonthlyVolume = Monthly(rows.Select(r => r.RegisteredDate)),
            StatusDistribution = CountBy(rows, r => r.Status.Label(), EnumLabels.AllStatuses.Select(s => s.Label())),
            SexDistribution = CountBy(rows, r => r.Sex),
            CivilStatus = CountBy(rows, r => r.CivilStatus),
            ConcernDistribution = CountBy(rows, r => r.Concern),
            UpcomingFollowUps = followUps,
            RecentTransactions = orderedTx,
            Indicators = new List<Indicator>
            {
                new("Required documents complete", docsTotal == 0 ? "—" : $"{docsDone * 100.0 / docsTotal:0}%", $"{docsDone} of {docsTotal} documents"),
                new("Intake pipeline", $"{submittedIntakes} / {reviewedIntakes}", $"Submitted / Reviewed ({pendingIntakes} pending)"),
                new("Referrals made", $"{rows.Sum(r => r.Referrals)}", "Across permitted caseload"),
                new("Average service hours", total == 0 ? "—" : $"{rows.Sum(r => r.Hours) / total:0.0}", "Per accessible client"),
                new("Pending documents", $"{pendingDocs}", "Awaiting verification"),
            }
        };
        return ServiceResult<FocalDashboardData>.Ok(data);
    }

    public async Task<ServiceResult<AdminDashboardData>> GetAdminAsync()
    {
        await using var db = await _factory.CreateDbContextAsync();
        var actor = await _access.ActorAsync(db);
        if (actor is null) return ServiceResult<AdminDashboardData>.From(AccessService.NotSignedIn());
        if (actor.Role != UserRole.Administrator) return ServiceResult<AdminDashboardData>.From(AccessService.AdminOnly());

        var rows = await LoadRowsAsync(db.Clients.AsNoTracking());
        var rowById = rows.ToDictionary(r => r.Id);
        var reports = await db.Reports.AsNoTracking().Include(r => r.Clients).ToListAsync();
        var allFocals = await db.Users.AsNoTracking().Where(u => u.RoleId == RoleIds.FocalPerson).OrderBy(u => u.Name).ToListAsync();
        var activeFocals = allFocals.Where(u => u.IsActive).ToList();
        var pendingIntakeReviews = await db.IntakeForms.AsNoTracking().CountAsync(i => i.Status == IntakeWorkflowStatus.SubmittedForReview);

        var referrals = await db.Referrals.AsNoTracking()
            .Select(r => new { r.Id, r.ClientId, r.ReceivingOffice, r.ReferralDate })
            .ToListAsync();

        var reportSummary = await ConsolidatedAggregator.ComputeAsync(db, reports);
        var hoursBySector = rows.GroupBy(r => r.Sector).OrderByDescending(g => g.Sum(r => r.Hours)).ThenBy(g => g.Key).ToList();
        var (monthlyClients, monthlyHours) = BuildPeriodSeries(reports.Where(r => r.Type == ReportType.Monthly));
        var (quarterlyClients, quarterlyHours) = BuildPeriodSeries(reports.Where(r => r.Type == ReportType.Quarterly));

        var workload = allFocals
            .Select(f =>
            {
                var assigned = rows.Where(r => r.FocalId == f.Id).ToList();
                return new { Focal = f, Assigned = assigned };
            })
            .Where(x => x.Focal.IsActive || x.Assigned.Count > 0)
            .Select(x =>
            {
                var f = x.Focal;
                var assigned = x.Assigned;
                var permittedCount = f.IsActive
                    ? rows.Count(r => r.FocalId == f.Id || (f.Sector != null && r.Sector == f.Sector))
                    : assigned.Count;
                var displayName = f.IsActive ? f.Name : $"{f.Name} (Inactive)";
                return new WorkloadRow(f.Id, displayName, f.Sector, assigned.Count, assigned.Count(r => r.Status.IsActive()),
                    assigned.Count(r => r.Status == CaseStatus.Confirmed), assigned.Count(r => r.Status == CaseStatus.Closed),
                    Math.Round(assigned.Sum(r => r.Hours), 2), permittedCount);
            }).ToList();

        var adminTx = new List<AdminTransactionRow>();
        foreach (var r in referrals)
        {
            if (!rowById.TryGetValue(r.ClientId, out var cl)) continue;
            adminTx.Add(new AdminTransactionRow(cl.Id, NameMasker.Mask(cl.FullName), "Referral", cl.Sector, $"Endorsed to {r.ReceivingOffice}", r.ReferralDate));
        }
        foreach (var cl in rows.Where(c => c.Status is CaseStatus.Confirmed or CaseStatus.Closed))
        {
            var dt = (cl.ClosedDate ?? cl.ConfirmedDate ?? cl.RegisteredDate).Date;
            adminTx.Add(new AdminTransactionRow(cl.Id, NameMasker.Mask(cl.FullName), cl.Status.Label(), cl.Sector, cl.Concern, dt));
        }

        var drafts = reports.Count(s => s.Status == ReportStatus.Draft);
        var submitted = reports.Count(s => s.Status == ReportStatus.Submitted);
        var approved = reports.Count(s => s.Status == ReportStatus.Approved);
        var activeCases = rows.Count(r => r.Status.IsActive());
        var pendingDocs = rows.Count(r => r.Status == CaseStatus.PendingDocuments);
        var completedCases = rows.Count(r => r.Status is CaseStatus.Confirmed or CaseStatus.Closed);

        var data = new AdminDashboardData
        {
            TotalClients = rows.Count,
            ActiveCases = activeCases,
            PendingDocuments = pendingDocs,
            CompletedCases = completedCases,
            TotalReferrals = referrals.Count,
            PendingIntakeReviews = pendingIntakeReviews,
            FocalPersonCount = activeFocals.Count,
            Drafts = drafts,
            Submitted = submitted,
            Approved = approved,
            MonthlyReportedUniqueClients = reportSummary.Monthly.UniqueClients,
            QuarterlyReportedUniqueClients = reportSummary.Quarterly.UniqueClients,
            TotalServiceHours = Math.Round(rows.Sum(r => r.Hours), 2),
            MonthlyCaseVolume = Monthly(rows.Select(r => r.RegisteredDate)),
            MonthlyReferralVolume = Monthly(referrals.Select(r => r.ReferralDate)),
            SectorDistribution = CountBy(rows, r => r.Sector),
            ServiceHoursBySector = new Series(
                hoursBySector.Select(g => g.Key).ToList(),
                hoursBySector.Select(g => Math.Round(g.Sum(r => r.Hours), 2)).ToList()),
            StatusDistribution = CountBy(rows, r => r.Status.Label(), EnumLabels.AllStatuses.Select(s => s.Label())),
            ConcernDistribution = CountBy(rows, r => r.Concern),
            SexDistribution = CountBy(rows, r => r.Sex),
            ReportStatus = new Series(new[] { "Draft", "Submitted", "Approved" }, new double[] { drafts, submitted, approved }),
            ReportedClientsByPeriod = monthlyClients,
            ReportedHoursByPeriod = monthlyHours,
            QuarterlyReportedClients = quarterlyClients,
            QuarterlyReportedHours = quarterlyHours,
            Workload = workload,
            RecentClients = rows.OrderByDescending(r => r.RegisteredDate).ThenByDescending(r => r.Id)
                .Select(r => new MaskedClientRow(r.Id, NameMasker.Mask(r.FullName), r.Sector, r.Concern, r.Status, r.RegisteredDate)).ToList(),
            RecentTransactions = adminTx.OrderByDescending(t => t.TransactionDate).ThenBy(t => t.ClientId).Take(60).ToList(),
            Indicators = new List<Indicator>
            {
                new("Pending documents", $"{pendingDocs}", "Awaiting verification"),
                new("Pending intake reviews", $"{pendingIntakeReviews}", "Submitted for review"),
                new("Completed cases", $"{completedCases}", $"{rows.Count(r => r.Status == CaseStatus.Confirmed)} confirmed · {rows.Count(r => r.Status == CaseStatus.Closed)} closed"),
                new("Total referrals", $"{referrals.Count}", "Visit-linked & historical"),
                new("Reported unique clients (M / Q)", $"{reportSummary.Monthly.UniqueClients} / {reportSummary.Quarterly.UniqueClients}", "Monthly & Quarterly kept separate")
            }
        };
        return ServiceResult<AdminDashboardData>.Ok(data);
    }

    /// <summary>Shared backend dataset consumed by RuleBasedRecommendationEngine and Decision Support governance.</summary>
    public async Task<ServiceResult<DecisionSupportData>> GetDecisionSupportAsync()
    {
        await using var db = await _factory.CreateDbContextAsync();
        var actor = await _access.ActorAsync(db);
        if (actor is null) return ServiceResult<DecisionSupportData>.From(AccessService.NotSignedIn());
        if (actor.Role != UserRole.Administrator) return ServiceResult<DecisionSupportData>.From(AccessService.AdminOnly());

        var rows = await LoadRowsAsync(db.Clients.AsNoTracking());
        var reports = await db.Reports.AsNoTracking().Include(r => r.Clients).ToListAsync();
        var focals = await db.Users.AsNoTracking().Where(u => u.RoleId == RoleIds.FocalPerson && u.IsActive).OrderBy(u => u.Name).ToListAsync();

        var reportSummary = await ConsolidatedAggregator.ComputeAsync(db, reports);
        var hoursBySector = rows.GroupBy(r => r.Sector).OrderByDescending(g => g.Sum(r => r.Hours)).ThenBy(g => g.Key).ToList();
        var (monthlyClients, monthlyHours) = BuildPeriodSeries(reports.Where(r => r.Type == ReportType.Monthly));
        var (quarterlyClients, quarterlyHours) = BuildPeriodSeries(reports.Where(r => r.Type == ReportType.Quarterly));

        var workload = focals.Select(f =>
        {
            var assigned = rows.Where(r => r.FocalId == f.Id).ToList();
            var permittedCount = rows.Count(r => r.FocalId == f.Id || (f.Sector != null && r.Sector == f.Sector));
            return new WorkloadRow(f.Id, f.Name, f.Sector, assigned.Count, assigned.Count(r => r.Status.IsActive()),
                assigned.Count(r => r.Status == CaseStatus.Confirmed), assigned.Count(r => r.Status == CaseStatus.Closed),
                Math.Round(assigned.Sum(r => r.Hours), 2), permittedCount);
        }).ToList();

        var data = new DecisionSupportData
        {
            TotalCases = rows.Count,
            TotalServiceHours = Math.Round(rows.Sum(r => r.Hours), 2),
            MonthlyCaseVolume = Monthly(rows.Select(r => r.RegisteredDate)),
            SectorDistribution = CountBy(rows, r => r.Sector),
            StatusDistribution = CountBy(rows, r => r.Status.Label(), EnumLabels.AllStatuses.Select(s => s.Label())),
            ServiceHoursBySector = new Series(hoursBySector.Select(g => g.Key).ToList(),
                hoursBySector.Select(g => Math.Round(g.Sum(r => r.Hours), 2)).ToList()),
            ReportStatusTotals = new Series(new[] { "Draft", "Submitted", "Approved" }, new double[]
            {
                reports.Count(r => r.Status == ReportStatus.Draft), reports.Count(r => r.Status == ReportStatus.Submitted),
                reports.Count(r => r.Status == ReportStatus.Approved)
            }),
            ReportedClientsByPeriod = monthlyClients,
            ReportedHoursByPeriod = monthlyHours,
            QuarterlyReportedClients = quarterlyClients,
            QuarterlyReportedHours = quarterlyHours,
            ReportSummary = reportSummary,
            Workload = workload,
            RecentCompletions = rows.Where(r => r.Status is CaseStatus.Confirmed or CaseStatus.Closed)
                .OrderByDescending(r => r.ClosedDate ?? r.ConfirmedDate ?? r.RegisteredDate)
                .ThenByDescending(r => r.Id)
                .Select(r => new MaskedClientRow(r.Id, NameMasker.Mask(r.FullName), r.Sector, r.Concern, r.Status, r.RegisteredDate)).ToList()
        };
        return ServiceResult<DecisionSupportData>.Ok(data);
    }
}
