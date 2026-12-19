using Microsoft.EntityFrameworkCore;
using UNAFinal.Core.Common;
using UNAFinal.Core.Data;
using UNAFinal.Core.Domain;

namespace UNAFinal.Core.Analytics;

/// <summary>
/// Dataset readiness audit and leak-free non-PII extraction from operational UNA records.
/// Never reads/includes personal identifiers, free-text case notes, or future outcomes as model inputs.
/// </summary>
public sealed class DatasetExtractionService
{
    public static string IncomeBucket(decimal? monthlyIncome) => monthlyIncome switch
    {
        null => "Missing",
        <= 0m => "Zero",
        < 5000m => "Below5000",
        < 10000m => "From5000To9999",
        _ => "10000AndAbove"
    };

    public async Task<DataReadinessAssessment> AssessReadinessAsync(
        UnaDbContext db,
        IClock clock,
        DatasetOrigin datasetOrigin = DatasetOrigin.UnaDemonstration)
    {
        var clients = await db.Clients.AsNoTracking()
            .Select(c => new
            {
                c.Id, c.FirstName, c.LastName, c.DateOfBirth, c.BirthdateUnknown,
                c.Sector, c.Concern, c.RegisteredDate, c.Sex
            })
            .ToListAsync();

        var intakes = await db.IntakeForms.AsNoTracking()
            .Select(i => new
            {
                i.Id, i.ClientId, i.Status, i.IsCompleted,
                i.Visit, i.Information, i.Purpose, i.Income, i.Crisis
            })
            .ToListAsync();

        var clientVisits = intakes.Select(i => i.Visit.VisitDate?.Date ?? clients.FirstOrDefault(c => c.Id == i.ClientId)?.RegisteredDate.Date)
            .Where(d => d is not null)
            .Select(d => d!.Value)
            .ToList();

        var allDates = clients.Select(c => c.RegisteredDate.Date).Concat(clientVisits).ToList();
        var minDate = allDates.Count > 0 ? allDates.Min() : (DateTime?)null;
        var maxDate = allDates.Count > 0 ? allDates.Max() : (DateTime?)null;

        var monthlySeries = await ExtractMonthlyDemandSeriesAsync(db, clock, excludeIncompleteCurrentMonth: false);
        var missingMonths = monthlySeries
            .Where(m => m.IsMissingGapMonth)
            .Select(m => m.PeriodLabel)
            .ToList();

        var incomePresent = 0;
        var incomeZero = 0;
        var incomeMissing = 0;
        var duplicateCount = 0;

        var seenFingerprints = new HashSet<string>(StringComparer.Ordinal);
        foreach (var intake in intakes)
        {
            var inc = intake.Information.MonthlyIncome ?? intake.Income.CombinedFamilyIncome;
            if (inc is null) incomeMissing++;
            else if (inc.Value <= 0m) incomeZero++;
            else incomePresent++;

            var vd = intake.Visit.VisitDate?.ToString("yyyy-MM-dd") ?? "";
            var fp = $"{intake.ClientId}|{vd}|{intake.Purpose.PurposeOfAssistance}|{inc?.ToString("0.##") ?? "NULL"}";
            if (!seenFingerprints.Add(fp)) duplicateCount++;
        }

        var concernDist = clients.GroupBy(c => string.IsNullOrWhiteSpace(c.Concern) ? "Unspecified" : c.Concern)
            .OrderByDescending(g => g.Count())
            .ToDictionary(g => g.Key, g => g.Count());
        var sectorDist = clients.GroupBy(c => string.IsNullOrWhiteSpace(c.Sector) ? "Unspecified" : c.Sector)
            .OrderByDescending(g => g.Count())
            .ToDictionary(g => g.Key, g => g.Count());

        var completedSeries = monthlySeries.Where(m => !m.IsCurrentIncompleteMonth && !m.IsMissingGapMonth).ToList();
        var completedMonths = completedSeries.Count;

        // Check chronological staleness relative to clock.Today
        var currentMonthStart = new DateTime(clock.Today.Year, clock.Today.Month, 1);
        var lastCompletedStart = completedSeries.Count > 0
            ? new DateTime(completedSeries[^1].Year, completedSeries[^1].Month, 1)
            : (DateTime?)null;
        var monthsBehind = lastCompletedStart is { } lc
            ? Math.Max(0, (currentMonthStart.Year - lc.Year) * 12 + currentMonthStart.Month - lc.Month)
            : 0;
        var isOutdated = lastCompletedStart is not null && monthsBehind >= 2;
        var outdatedMsg = lastCompletedStart is { } lastM && isOutdated
            ? $"Historical records end at {lastM:MMM yyyy} ({monthsBehind} month(s) behind {clock.Today:MMM yyyy})."
            : "";

        // Historical coverage alone never qualifies a fictional/unverified model as operationally validated.
        var isOperationalForecastReady = false;

        var limitations = new List<string>
        {
            datasetOrigin == DatasetOrigin.UnaDemonstration
                ? "Dataset origin is synthetic prototype demonstration records (DSWD Field Office XI), not verified production CBSS history; models remain Demonstration Only."
                : "Operational validation requires verified historical datasets, documented evaluation, and explicit administrator approval.",
            "No independently verified Case Priority labels (High / Medium / Low) exist in historical records; UNA does not fabricate priority labels from income/age thresholds.",
            $"Historical monthly span covers {completedMonths} completed month(s); multi-year seasonality validation requires >= 12–24 months of verified CBSS records."
        };
        if (isOutdated)
            limitations.Add(outdatedMsg);
        if (duplicateCount > 0)
            limitations.Add($"Detected {duplicateCount} duplicate client/date/purpose intake observation pattern(s) requiring deduplication during extraction.");
        if (missingMonths.Count > 0)
            limitations.Add($"Detected {missingMonths.Count} gap month(s) with no recorded service activity between {minDate:MM/dd/yyyy} and {maxDate:MM/dd/yyyy}.");

        return new DataReadinessAssessment
        {
            DatasetOrigin = datasetOrigin,
            TotalClients = clients.Count,
            TotalIntakeVisits = intakes.Count,
            DuplicateObservationCount = duplicateCount,
            DateCoverageStart = minDate,
            DateCoverageEnd = maxDate,
            DistinctMonthsCount = monthlySeries.Count(m => !m.IsMissingGapMonth),
            MissingMonthsDetected = missingMonths,
            IsHistoricalDataOutdated = isOutdated,
            MonthsBehindCurrentDate = monthsBehind,
            OutdatedDataMessage = outdatedMsg,
            IncomePresentCount = incomePresent,
            IncomeZeroCount = incomeZero,
            IncomeMissingCount = incomeMissing,
            BirthdateKnownCount = clients.Count(c => !c.BirthdateUnknown && c.DateOfBirth is not null),
            BirthdateUnknownCount = clients.Count(c => c.BirthdateUnknown || c.DateOfBirth is null),
            ConcernDistribution = concernDist,
            SectorDistribution = sectorDist,
            HasVerifiedPriorityLabels = false,
            VerifiedPriorityLabelCount = 0,
            IsOperationalClassificationReady = false,
            IsOperationalForecastingReady = isOperationalForecastReady,
            OperationalClassificationMessage = AnalyticsConstants.InsufficientValidatedDataMessage,
            OperationalForecastingMessage = completedMonths < 3
                ? $"{AnalyticsConstants.InsufficientValidatedDataMessage} Fewer than 3 completed months available."
                : datasetOrigin == DatasetOrigin.UnaDemonstration
                    ? "Fictional demonstration records only (Demonstration Only). Coverage alone does not confer operational validation."
                    : "Pending verified dataset evaluation and authorized administrator approval.",
            Limitations = limitations
        };
    }

    /// <summary>
    /// Extracts leak-free, PII-free intake observations strictly using attributes known at intake arrival.
    /// Returns empty list for CasePriority because no independently verified operational priority labels exist.
    /// </summary>
    public async Task<List<SanitizedCaseObservation>> ExtractClassificationObservationsAsync(
        UnaDbContext db,
        ClassificationTarget target)
    {
        if (target == ClassificationTarget.CasePriority)
        {
            // Phase 5D: Never fabricate High/Medium/Low priority labels from income, age, or disability.
            return new List<SanitizedCaseObservation>();
        }

        var clients = await db.Clients.AsNoTracking()
            .Select(c => new
            {
                c.Id, c.Age, c.BirthdateUnknown, c.Sex, c.Sector, c.Concern, c.RegisteredDate
            })
            .ToDictionaryAsync(c => c.Id);

        var rawIntakes = await db.IntakeForms.AsNoTracking()
            .Select(i => new
            {
                i.Id, i.ClientId, i.SubmittedAt, i.UpdatedAt,
                i.Visit, i.Information, i.Beneficiary, i.Purpose, i.Income, i.Crisis
            })
            .ToListAsync();

        var intakes = rawIntakes
            .OrderBy(i => i.ClientId)
            .ThenBy(i => i.Visit.VisitDate ?? i.SubmittedAt ?? i.UpdatedAt)
            .ThenBy(i => i.Id)
            .ToList();

        var visitsSeenPerClient = new Dictionary<string, int>(StringComparer.Ordinal);
        var result = new List<SanitizedCaseObservation>(intakes.Count);
        var seenDedup = new HashSet<string>(StringComparer.Ordinal);

        foreach (var intake in intakes)
        {
            if (!clients.TryGetValue(intake.ClientId, out var c)) continue;

            var visitCountBeforeThis = visitsSeenPerClient.GetValueOrDefault(c.Id, 0);
            visitsSeenPerClient[c.Id] = visitCountBeforeThis + 1;

            var visitDate = (intake.Visit.VisitDate ?? c.RegisteredDate).Date;
            var monthlyIncome = intake.Information.MonthlyIncome;
            var combinedIncome = intake.Income.CombinedFamilyIncome;

            // Target = client's presenting concern/assistance category (and NEVER used as an input feature)
            var label = !string.IsNullOrWhiteSpace(c.Concern)
                ? c.Concern
                : intake.Purpose.PurposeOfAssistance;
            if (string.IsNullOrWhiteSpace(label)) continue;

            // Deduplicate identical visit-day duplicate entries for the same client & target
            var dedupKey = $"{c.Id}|{visitDate:yyyy-MM-dd}|{label}";
            if (!seenDedup.Add(dedupKey)) continue;

            var age = intake.Information.BirthdateUnknown
                ? (intake.Information.ReportedAge ?? (c.Age > 0 ? c.Age : (int?)null))
                : (intake.Information.Age ?? (c.Age > 0 ? c.Age : (int?)null));

            var effectiveIncome = monthlyIncome ?? combinedIncome;
            result.Add(new SanitizedCaseObservation
            {
                GroupKeyClientId = c.Id,
                ObservationId = intake.Id,
                VisitDate = visitDate,
                Sector = string.IsNullOrWhiteSpace(c.Sector) ? "Unspecified" : c.Sector,
                Age = age,
                BirthdateUnknown = intake.Information.BirthdateUnknown || c.BirthdateUnknown,
                MonthlyIncome = monthlyIncome,
                CombinedFamilyIncome = combinedIncome,
                PreviousVisitCount = visitCountBeforeThis,
                Program = string.IsNullOrWhiteSpace(intake.Visit.Program) ? "AICS" : intake.Visit.Program,
                ServiceLocation = string.IsNullOrWhiteSpace(intake.Visit.ServiceLocation) ? "Onsite" : intake.Visit.ServiceLocation,
                ModeOfVisit = string.IsNullOrWhiteSpace(intake.Visit.ModeOfVisit) ? "Walk-in" : intake.Visit.ModeOfVisit,
                HasSeparateBeneficiary = !intake.Beneficiary.SameAsClient,
                HadRecentCrisis = intake.Crisis.HadRecentCrisis,
                TransactionMonth = visitDate.Month,
                IncomeLevelBucket = IncomeBucket(effectiveIncome),
                GroupSex = string.IsNullOrWhiteSpace(c.Sex) ? "Unspecified" : c.Sex,
                TargetLabel = label
            });
        }

        return result;
    }

    /// <summary>
    /// Aggregates historical monthly counts chronologically using primary client/visit/assistance tables,
    /// keeping UniqueClientsServed, TotalIntakeVisits, ServiceRequests, and AssistanceTransactions strictly separate,
    /// and never double-counting Monthly vs Quarterly reports.
    /// </summary>
    public async Task<List<MonthlyDemandObservation>> ExtractMonthlyDemandSeriesAsync(
        UnaDbContext db,
        IClock clock,
        bool excludeIncompleteCurrentMonth = true)
    {
        var clients = await db.Clients.AsNoTracking()
            .Select(c => new { c.Id, c.RegisteredDate })
            .ToListAsync();

        var intakes = await db.IntakeForms.AsNoTracking()
            .Select(i => new { i.Id, i.ClientId, i.Status, i.IsCompleted, i.Visit, i.Purpose, i.AssistanceEntries })
            .ToListAsync();

        var clientRegDates = clients.ToDictionary(c => c.Id, c => c.RegisteredDate.Date);

        // Deduplicated per (ClientId, YearMonth, Purpose/Visit)
        var visitMonths = new Dictionary<(int Year, int Month), List<(string ClientId, string IntakeId, bool HasRequest, int TxCount)>>();
        var regMonths = new Dictionary<(int Year, int Month), HashSet<string>>();

        foreach (var c in clients)
        {
            var key = (c.RegisteredDate.Year, c.RegisteredDate.Month);
            if (!regMonths.TryGetValue(key, out var set))
            {
                set = new HashSet<string>(StringComparer.Ordinal);
                regMonths[key] = set;
            }
            set.Add(c.Id);
        }

        var dedupVisits = new HashSet<(string ClientId, DateTime Date, string Program, string Purpose)>();
        foreach (var intake in intakes)
        {
            var vd = (intake.Visit.VisitDate ?? (clientRegDates.TryGetValue(intake.ClientId, out var rd) ? rd : default)).Date;
            if (vd == default) continue;

            // Avoid counting exact duplicate double-entry intake rows in monthly demand totals
            var dedupKey = (intake.ClientId, vd, intake.Visit.Program ?? "", intake.Purpose.PurposeOfAssistance ?? "");
            if (!dedupVisits.Add(dedupKey)) continue;

            var ym = (vd.Year, vd.Month);
            if (!visitMonths.TryGetValue(ym, out var list))
            {
                list = new List<(string, string, bool, int)>();
                visitMonths[ym] = list;
            }

            var hasRequest = !string.IsNullOrWhiteSpace(intake.Purpose.PurposeOfAssistance) || intake.Purpose.AmountNeeded is > 0;
            // Only count explicitly recorded assistance transactions (formal referrals alone are NOT counted as disbursements)
            var txCount = (intake.Status is IntakeWorkflowStatus.SubmittedForReview or IntakeWorkflowStatus.Reviewed || intake.IsCompleted)
                ? intake.AssistanceEntries.Count(a => !string.IsNullOrWhiteSpace(a.Purpose) || a.Amount is > 0)
                : 0;
            list.Add((intake.ClientId, intake.Id, hasRequest, txCount));
        }

        var allKeys = visitMonths.Keys.Union(regMonths.Keys).OrderBy(k => k.Year).ThenBy(k => k.Month).ToList();
        if (allKeys.Count == 0) return new List<MonthlyDemandObservation>();

        var firstMonth = new DateTime(allKeys[0].Year, allKeys[0].Month, 1);
        var lastMonth = new DateTime(allKeys[^1].Year, allKeys[^1].Month, 1);
        var currentMonthStart = new DateTime(clock.Today.Year, clock.Today.Month, 1);

        var observations = new List<MonthlyDemandObservation>();
        for (var m = firstMonth; m <= lastMonth; m = m.AddMonths(1))
        {
            var key = (m.Year, m.Month);
            var hasVisits = visitMonths.TryGetValue(key, out var vList);
            var hasRegs = regMonths.TryGetValue(key, out var rSet);
            var isMissingGap = !hasVisits && !hasRegs;

            var uniqueClients = new HashSet<string>(StringComparer.Ordinal);
            if (hasRegs) foreach (var id in rSet!) uniqueClients.Add(id);
            if (hasVisits) foreach (var v in vList!) uniqueClients.Add(v.ClientId);

            var totalVisits = hasVisits ? vList!.Count : 0;
            if (totalVisits == 0 && hasRegs) totalVisits = rSet!.Count;
            var totalRequests = hasVisits ? vList!.Count(v => v.HasRequest) : (hasRegs ? rSet!.Count : 0);
            var totalTx = hasVisits ? vList!.Sum(v => v.TxCount) : 0;

            var isIncomplete = m >= currentMonthStart;
            if (excludeIncompleteCurrentMonth && isIncomplete)
                continue;

            observations.Add(new MonthlyDemandObservation(
                m.Year,
                m.Month,
                m.ToString("MMM yyyy"),
                uniqueClients.Count,
                totalVisits,
                totalRequests,
                totalTx,
                isIncomplete,
                isMissingGap));
        }

        return observations;
    }
}
