using UNAFinal.Core.Domain;
using UNAFinal.Core.Services;

namespace UNAFinal.Core.Analytics;

/// <summary>
/// Phase 5I configurable Rule-Based Recommendation Engine.
/// Strictly advisory: never approves assistance, assigns staff, prioritizes individual clients, or mutates operational cases.
/// </summary>
public sealed class RuleBasedRecommendationEngine
{
    public List<RecommendationItem> Generate(
        DecisionSupportData? dashboard,
        RegressionEvaluation? forecast,
        DataReadinessAssessment? readiness,
        RecommendationThresholdsConfig config,
        DateTime generatedAtUtc,
        string reportingPeriod)
    {
        var items = new List<RecommendationItem>();
        var isDemo = config.RulesAreDemonstrationThresholds;
        var version = config.RuleVersion;

        // 1. Workload concentration / surge review
        if (dashboard is not null && dashboard.Workload.Count > 0)
        {
            var maxWorkload = dashboard.Workload.OrderByDescending(w => w.ActiveCases).First();
            var minWorkload = dashboard.Workload.OrderBy(w => w.ActiveCases).First();

            if (maxWorkload.ActiveCases >= config.HighWorkloadActiveCasesThreshold)
            {
                items.Add(new RecommendationItem(
                    Title: "Review Active Caseload Load on High-Volume Focal Person Desk",
                    Category: "Personnel Workload",
                    SupportingAnalyticalData: $"{maxWorkload.FocalPersonName} ({maxWorkload.Sector ?? "Unassigned"}) currently manages {maxWorkload.ActiveCases} active case(s) and {maxWorkload.ServiceHours:0.##} service hours.",
                    TriggeredRule: $"RULE-WL-01: ActiveCases ({maxWorkload.ActiveCases}) >= Configurable Threshold ({config.HighWorkloadActiveCasesThreshold})",
                    Reason: "Sustained active caseload near or above threshold can delay follow-up interviews, documentation checks, and service monitoring.",
                    SuggestedOperationalAction: "Advisory: Administrator may review upcoming case routing or schedule temporary co-assistance during weekly CBSS coordination.",
                    ApplicableReportingPeriod: reportingPeriod,
                    GeneratedAtUtc: generatedAtUtc,
                    RuleVersion: version,
                    IsDemonstrationRule: isDemo));
            }

            var gap = maxWorkload.ActiveCases - minWorkload.ActiveCases;
            if (dashboard.Workload.Count >= 2 && gap >= config.WorkloadImbalanceGapThreshold)
            {
                items.Add(new RecommendationItem(
                    Title: "Evaluate Active Case Distribution Across CBSS Sectors",
                    Category: "Workload Distribution",
                    SupportingAnalyticalData: $"Active caseload ranges from {minWorkload.ActiveCases} ({minWorkload.FocalPersonName}) to {maxWorkload.ActiveCases} ({maxWorkload.FocalPersonName}); spread = {gap} case(s).",
                    TriggeredRule: $"RULE-WL-02: ActiveCaseloadSpread ({gap}) >= Configurable Gap Threshold ({config.WorkloadImbalanceGapThreshold})",
                    Reason: "Uneven active case concentration across sectors highlights differing administrative review workloads.",
                    SuggestedOperationalAction: "Advisory: Review sector assignment coverage and support staff allocation for upcoming intake cycles.",
                    ApplicableReportingPeriod: reportingPeriod,
                    GeneratedAtUtc: generatedAtUtc,
                    RuleVersion: version,
                    IsDemonstrationRule: isDemo));
            }
        }

        // 2. Pending document backlog monitoring
        if (dashboard is not null && dashboard.TotalCases > 0)
        {
            var statusPairs = dashboard.StatusDistribution.Labels.Zip(dashboard.StatusDistribution.Values).ToList();
            var pendingDocsCount = statusPairs.Where(p => p.First == CaseStatus.PendingDocuments.Label()).Select(p => p.Second).FirstOrDefault();
            var pendingPct = Math.Round(pendingDocsCount * 100.0 / dashboard.TotalCases, 1);

            if (pendingPct >= config.PendingDocumentsBacklogPercentThreshold)
            {
                items.Add(new RecommendationItem(
                    Title: "Address Pending Documentary Verification Backlog",
                    Category: "Follow-Up Workload",
                    SupportingAnalyticalData: $"{pendingDocsCount:0} of {dashboard.TotalCases} total cases ({pendingPct:0.0}%) are currently in '{CaseStatus.PendingDocuments.Label()}'.",
                    TriggeredRule: $"RULE-DOC-01: PendingDocumentsShare ({pendingPct:0.0}%) >= Threshold ({config.PendingDocumentsBacklogPercentThreshold:0.0}%)",
                    Reason: "Cases remain blocked from formal intake submission until required sector verification documents are completed.",
                    SuggestedOperationalAction: "Advisory: Schedule routine Focal Person SMS/Viber reminders to help clients complete pending barangay or medical documents.",
                    ApplicableReportingPeriod: reportingPeriod,
                    GeneratedAtUtc: generatedAtUtc,
                    RuleVersion: version,
                    IsDemonstrationRule: isDemo));
            }
        }

        // 3. Service category concentration resource planning
        if (readiness is not null && readiness.TotalClients > 0 && readiness.ConcernDistribution.Count > 0)
        {
            var topConcern = readiness.ConcernDistribution.OrderByDescending(kv => kv.Value).First();
            var sharePct = Math.Round(topConcern.Value * 100.0 / readiness.TotalClients, 1);
            if (sharePct >= config.ConcernConcentrationPercentThreshold)
            {
                items.Add(new RecommendationItem(
                    Title: $"Prepare Partner Coordination for '{topConcern.Key}' Demand",
                    Category: "Resource Preparation",
                    SupportingAnalyticalData: $"'{topConcern.Key}' accounts for {topConcern.Value} of {readiness.TotalClients} client record(s) ({sharePct:0.0}%).",
                    TriggeredRule: $"RULE-SVC-01: TopConcernShare ({sharePct:0.0}%) >= Threshold ({config.ConcernConcentrationPercentThreshold:0.0}%)",
                    Reason: "High concentration in a single service category helps guide advance coordination with external partner agencies and guarantee-letter desks.",
                    SuggestedOperationalAction: $"Advisory: Verify coordination contacts and template readiness for partner offices handling '{topConcern.Key}'.",
                    ApplicableReportingPeriod: reportingPeriod,
                    GeneratedAtUtc: generatedAtUtc,
                    RuleVersion: version,
                    IsDemonstrationRule: isDemo));
            }
        }

        // 4. Linear regression forecasted demand rules (advisory & transparent about baseline/coverage)
        if (forecast is not null)
        {
            var nextForecast = forecast.Points.FirstOrDefault(p => p.IsForecast);
            if (forecast.ForecastHorizonEnabled && nextForecast is not null && forecast.BaselineMean > 0)
            {
                var surgePct = Math.Round((nextForecast.DisplayPrediction - forecast.BaselineMean) * 100.0 / forecast.BaselineMean, 1);
                if (surgePct >= config.ForecastSurgePercentThreshold)
                {
                    items.Add(new RecommendationItem(
                        Title: "Prepare Operational Capacity for Projected Volume Increase",
                        Category: "Forecasted Demand Planning",
                        SupportingAnalyticalData: $"Linear Regression projects {nextForecast.DisplayPrediction:0.##} ({nextForecast.PeriodLabel}) vs. training average baseline {forecast.BaselineMean:0.##} (+{surgePct:0.0}%; Model MAE={forecast.ModelMae:0.##}, Baseline MAE={forecast.BaselineMae:0.##}).",
                        TriggeredRule: $"RULE-DEM-01: ProjectedSurge (+{surgePct:0.0}%) >= Threshold (+{config.ForecastSurgePercentThreshold:0.0}%)",
                        Reason: "Projected demand increase signals potential rise in intake scheduling and front-desk queuing load.",
                        SuggestedOperationalAction: "Advisory: Review intake desk scheduling and pre-stage standard GIS forms ahead of the forecast period (no automatic fund commitment).",
                        ApplicableReportingPeriod: nextForecast.PeriodLabel,
                        GeneratedAtUtc: generatedAtUtc,
                        RuleVersion: version,
                        IsDemonstrationRule: isDemo));
                }
            }
            else if (!forecast.ForecastHorizonEnabled)
            {
                items.Add(new RecommendationItem(
                    Title: "Maintain Manual Baseline Demand Planning Until Historical Coverage Grows",
                    Category: "Model & Demand Governance",
                    SupportingAnalyticalData: $"Available completed months = {forecast.TotalHistoricalMonths}; max enabled horizon = {forecast.SupportedMaxHorizonMonths} month(s).",
                    TriggeredRule: $"RULE-DEM-02: CompletedMonths ({forecast.TotalHistoricalMonths}) Insufficient for Requested Horizon (+{forecast.RequestedHorizonMonths} mo)",
                    Reason: forecast.HorizonStatusMessage ?? "Historical time-series coverage is below the threshold needed for extended regression horizons.",
                    SuggestedOperationalAction: "Advisory: Rely on historical descriptive counts and monthly Accomplishment Reports until sufficient multi-month history accumulates.",
                    ApplicableReportingPeriod: reportingPeriod,
                    GeneratedAtUtc: generatedAtUtc,
                    RuleVersion: version,
                    IsDemonstrationRule: isDemo));
            }
        }

        // Fallback explicit operational monitoring item if no alert threshold triggered
        if (items.Count == 0)
        {
            items.Add(new RecommendationItem(
                Title: "Routine Operational Monitoring — No Threshold Alerts Triggered",
                Category: "Operational Planning",
                SupportingAnalyticalData: $"{dashboard?.TotalCases ?? 0} total cases across {dashboard?.Workload.Count ?? 0} active Focal Person desk(s).",
                TriggeredRule: "RULE-OPS-00: All configurable workload, backlog, and surge indicators within demonstration bounds.",
                Reason: "Current descriptive indicators and demand forecasts fall within configured nominal bounds.",
                SuggestedOperationalAction: "Advisory: Continue standard CBSS weekly monitoring and supervisory intake review.",
                ApplicableReportingPeriod: reportingPeriod,
                GeneratedAtUtc: generatedAtUtc,
                RuleVersion: version,
                IsDemonstrationRule: isDemo));
        }

        return items;
    }
}
