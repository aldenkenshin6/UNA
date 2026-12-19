namespace UNAFinal.Core.Analytics;

public static class ModelValidationStatuses
{
    public const string DemonstrationOnly = "Demonstration Only";
    public const string InsufficientData = "Insufficient Data";
    public const string BenchmarkOnly = "Benchmark Only";
    public const string PendingValidation = "Pending Validation";
    public const string OperationallyValidated = "Operationally Validated";

    public static bool IsOperationallyValidated(string? status) =>
        string.Equals(status, OperationallyValidated, StringComparison.OrdinalIgnoreCase);

    public static bool IsBenchmark(string? status) =>
        string.Equals(status, BenchmarkOnly, StringComparison.OrdinalIgnoreCase)
        || string.Equals(status, "BenchmarkOnly", StringComparison.OrdinalIgnoreCase);

    public static bool IsDemonstration(string? status) =>
        string.Equals(status, DemonstrationOnly, StringComparison.OrdinalIgnoreCase)
        || string.Equals(status, "DemonstrationOnly", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Normalizes legacy ("ValidatedOperational") and fictional demonstration artifacts so
    /// synthetic or unapproved records can never masquerade as Operationally Validated.
    /// </summary>
    public static string EffectiveStatus(
        string? rawStatus,
        string? datasetSource,
        DatasetOrigin currentOrigin,
        int testingRecordCount)
    {
        var src = datasetSource ?? "";
        if (IsBenchmark(rawStatus) || src.Contains("External", StringComparison.OrdinalIgnoreCase))
            return BenchmarkOnly;

        if (string.Equals(rawStatus, InsufficientData, StringComparison.OrdinalIgnoreCase))
            return InsufficientData;

        if (string.Equals(rawStatus, "ValidatedOperational", StringComparison.OrdinalIgnoreCase)
            || IsDemonstration(rawStatus)
            || currentOrigin == DatasetOrigin.UnaDemonstration
            || src.Contains("Fictional", StringComparison.OrdinalIgnoreCase)
            || src.Contains("Demonstration", StringComparison.OrdinalIgnoreCase)
            || src.Contains("Synthetic", StringComparison.OrdinalIgnoreCase)
            || string.Equals(src, "UNA Historical CBSS Dataset", StringComparison.OrdinalIgnoreCase))
        {
            return DemonstrationOnly;
        }

        if (IsOperationallyValidated(rawStatus))
            return testingRecordCount > 0 ? OperationallyValidated : PendingValidation;

        return PendingValidation;
    }
}

public static class AnalyticsConstants
{
    public const string CurrentFeatureSchemaVersion = "una-ml-v1";
    public const string ExternalCsvSchemaVersion = "csv-benchmark-v1";
    public const string ForecastingSchemaVersion = "una-ols-v1";
    public const string DefaultRecommendationRuleVersion = "CBSS-DEMO-RULES-v1.0";
    public const string InsufficientValidatedDataMessage = "Insufficient validated data for operational prediction.";

    public static readonly IReadOnlyList<string> PiiExcludedFields =
    [
        "Client.FullName", "Client.FirstName", "Client.MiddleName", "Client.LastName", "Client.Extension",
        "Client.Pcn", "Client.ContactNumber", "Client.Address", "Client.HouseNumberStreet",
        "Client.RepresentativeName", "Beneficiary.Name", "Consent.SignedFormReference",
        "Assessment.ProblemPresented", "Assessment.SocialWorkerAssessment", "Client.CaseNotes"
    ];

    public static readonly IReadOnlyList<string> LeakageExcludedFields =
    [
        "Client.Status", "Client.ConfirmedDate", "Client.ClosedDate", "Client.ServiceHours",
        "Client.AccomplishmentRemarks", "IntakeForm.Plan", "IntakeForm.AssistanceEntries",
        "IntakeForm.ReviewedAt", "Referrals", "FutureVisits"
    ];
}

public enum ClassificationTarget
{
    CasePriority,
    AssistanceCategory
}

public enum MonthlyDemandMetric
{
    UniqueClientsServed,
    TotalIntakeVisits,
    ServiceRequests,
    AssistanceTransactions
}

public enum DatasetOrigin
{
    UnaDemonstration,
    ExternalBenchmarkCsv,
    AuthorizedHistoricalCbss
}

public sealed class DataReadinessAssessment
{
    public DatasetOrigin DatasetOrigin { get; init; } = DatasetOrigin.UnaDemonstration;
    public int TotalClients { get; init; }
    public int TotalIntakeVisits { get; init; }
    public int DuplicateObservationCount { get; init; }
    public DateTime? DateCoverageStart { get; init; }
    public DateTime? DateCoverageEnd { get; init; }
    public int DistinctMonthsCount { get; init; }
    public List<string> MissingMonthsDetected { get; init; } = new();
    public int MissingGapMonthsCount => MissingMonthsDetected.Count;
    public bool IsHistoricalDataOutdated { get; init; }
    public int MonthsBehindCurrentDate { get; init; }
    public string OutdatedDataMessage { get; init; } = "";
    public int IncomePresentCount { get; init; }
    public int IncomeZeroCount { get; init; }
    public int IncomeMissingCount { get; init; }
    public int BirthdateKnownCount { get; init; }
    public int BirthdateUnknownCount { get; init; }
    public Dictionary<string, int> ConcernDistribution { get; init; } = new();
    public Dictionary<string, int> SectorDistribution { get; init; } = new();
    public bool HasVerifiedPriorityLabels { get; init; }
    public int VerifiedPriorityLabelCount { get; init; }
    public bool IsOperationalClassificationReady { get; init; }
    public bool IsOperationalForecastingReady { get; init; }
    public string OperationalClassificationMessage { get; init; } = AnalyticsConstants.InsufficientValidatedDataMessage;
    public string OperationalForecastingMessage { get; init; } = "";
    public IReadOnlyList<string> PiiFieldsExcluded { get; init; } = AnalyticsConstants.PiiExcludedFields;
    public IReadOnlyList<string> LeakageFieldsExcluded { get; init; } = AnalyticsConstants.LeakageExcludedFields;
    public List<string> Limitations { get; init; } = new();
}

/// <summary>Sanitized non-PII intake observation extracted solely from intake-time inputs (no outcomes/leakage).</summary>
public sealed class SanitizedCaseObservation
{
    public string GroupKeyClientId { get; init; } = "";
    public string ObservationId { get; init; } = "";
    public DateTime VisitDate { get; init; }
    public string Sector { get; init; } = "";
    public int? Age { get; init; }
    public bool BirthdateUnknown { get; init; }
    /// <summary>Preserves null (missing) distinctly from 0m (verified legitimate zero income).</summary>
    public decimal? MonthlyIncome { get; init; }
    public decimal? CombinedFamilyIncome { get; init; }
    public int PreviousVisitCount { get; init; }
    public string Program { get; init; } = "";
    public string ServiceLocation { get; init; } = "";
    public string ModeOfVisit { get; init; } = "";
    public bool HasSeparateBeneficiary { get; init; }
    public bool? HadRecentCrisis { get; init; }
    public int TransactionMonth { get; init; }
    public string IncomeLevelBucket { get; init; } = "Missing";
    public string GroupSex { get; init; } = "";
    public string TargetLabel { get; set; } = "";
}

public sealed record MonthlyDemandObservation(
    int Year,
    int Month,
    string PeriodLabel,
    int UniqueClientsServed,
    int TotalIntakeVisits,
    int ServiceRequests,
    int AssistanceTransactions,
    bool IsCurrentIncompleteMonth,
    bool IsMissingGapMonth);

public sealed record ClassMetricRow(string ClassName, double Precision, double Recall, double F1Score, int Support);

public sealed record GroupErrorMetric(string GroupName, int SampleCount, double Accuracy, double ErrorRate);

public sealed class ConfusionMatrixData
{
    public List<string> Classes { get; init; } = new();
    /// <summary>Rows = actual class index, Columns = predicted class index.</summary>
    public List<List<int>> Matrix { get; init; } = new();
}

public sealed class ClassificationEvaluation
{
    public string ModelName { get; init; } = "";
    public string Algorithm { get; init; } = "RandomForestClassifier";
    public string TargetVariable { get; init; } = "";
    public string DatasetSource { get; init; } = "";
    public string ValidationStatus { get; init; } = "DemonstrationOnly";
    public int Seed { get; init; }
    public string ParametersSummary { get; init; } = "";
    public int TotalRecords { get; init; }
    public int TrainingRecords { get; init; }
    public int TestingRecords { get; init; }
    public int UniqueTrainClients { get; init; }
    public int UniqueTestClients { get; init; }
    public bool ZeroClientOverlapBetweenTrainAndTest { get; init; }
    public double Accuracy { get; init; }
    public double MacroF1 { get; init; }
    public double WeightedF1 { get; init; }
    public string MajorityBaselineClass { get; init; } = "";
    public double MajorityBaselineAccuracy { get; init; }
    public double MajorityBaselineMacroF1 { get; init; }
    public double AccuracyLiftOverBaseline => Math.Round(Accuracy - MajorityBaselineAccuracy, 4);
    public double MacroF1LiftOverBaseline => Math.Round(MacroF1 - MajorityBaselineMacroF1, 4);
    public bool OutperformsBaseline => Accuracy > MajorityBaselineAccuracy && MacroF1 >= MajorityBaselineMacroF1;
    public List<ClassMetricRow> ClassMetrics { get; init; } = new();
    public Dictionary<string, int> ClassDistributionTrain { get; init; } = new();
    public Dictionary<string, int> ClassDistributionTest { get; init; } = new();
    public ConfusionMatrixData ConfusionMatrix { get; init; } = new();
    public List<GroupErrorMetric> GroupErrors { get; init; } = new();
    public List<string> Limitations { get; init; } = new();
    public DateTime EvaluatedAtUtc { get; init; }
}

public sealed record ForecastPoint(
    string PeriodLabel,
    int TimeIndex,
    double? ActualValue,
    double? HistoricalBaselineValue,
    double RawLinearPrediction,
    double DisplayPrediction,
    bool IsForecast,
    bool HasNegativeRawEstimate,
    string? FlagReason = null);

public sealed class RegressionEvaluation
{
    public string ModelName { get; init; } = "Linear Regression Demand Forecaster";
    public MonthlyDemandMetric Metric { get; init; }
    public string MetricLabel { get; init; } = "";
    public string DatasetSource { get; init; } = "";
    public string ValidationStatus { get; init; } = ModelValidationStatuses.DemonstrationOnly;
    public double Intercept { get; init; }
    public double Slope { get; init; }
    public double? R2 { get; init; }
    public bool IsR2Defined => R2 is not null;
    public int TotalHistoricalMonths { get; init; }
    public string HistoricalCoverageRange { get; init; } = "";
    public int MissingGapMonthsCount { get; init; }
    public bool IsHistoricalDataOutdated { get; init; }
    public int MonthsBehindCurrentDate { get; init; }
    public string OutdatedDataNotice { get; init; } = "";
    public int TrainObservations { get; init; }
    public int TestObservations { get; init; }
    public double ModelMae { get; init; }
    public double ModelRmse { get; init; }
    public double BaselineMean { get; init; }
    public double BaselineMae { get; init; }
    public double BaselineRmse { get; init; }
    public double MaeImprovement => Math.Round(BaselineMae - ModelMae, 4);
    public bool OutperformsBaseline => TestObservations > 0 && ModelMae < BaselineMae;
    public int RollingFoldCount { get; init; }
    public double? RollingModelMae { get; init; }
    public double? RollingBaselineMae { get; init; }
    public int RequestedHorizonMonths { get; init; }
    public int SupportedMaxHorizonMonths { get; init; }
    public bool ForecastHorizonEnabled { get; init; }
    public string? HorizonStatusMessage { get; init; }
    public List<ForecastPoint> Points { get; init; } = new();
    public List<string> Limitations { get; init; } = new();
    public DateTime EvaluatedAtUtc { get; init; }
}

public sealed class DecisionTreeNode
{
    public int? FeatureIndex { get; set; }
    public double Threshold { get; set; }
    public int? PredictedClassIndex { get; set; }
    public double[]? ClassProbabilities { get; set; }
    public DecisionTreeNode? Left { get; set; }
    public DecisionTreeNode? Right { get; set; }
}

public sealed class FittedFeatureSchema
{
    public string SchemaVersion { get; set; } = AnalyticsConstants.CurrentFeatureSchemaVersion;
    public bool IncludeIntakeWorkflowInputs { get; set; } = true;
    public double AgeMedian { get; set; }
    public double? IncomeMedian { get; set; }
    public double? CombinedIncomeMedian { get; set; }
    public List<string> SectorCategories { get; set; } = new();
    public List<string> ProgramCategories { get; set; } = new();
    public List<string> ServiceLocationCategories { get; set; } = new();
    public List<string> ModeCategories { get; set; } = new();
    public List<string> IncomeBrackets { get; set; } = new();
    public List<string> FeatureNames { get; set; } = new();
}

public sealed class RandomForestArtifactPayload
{
    public string SchemaVersion { get; set; } = AnalyticsConstants.CurrentFeatureSchemaVersion;
    public string TargetVariable { get; set; } = "";
    public int Seed { get; set; }
    public int NumTrees { get; set; }
    public int MaxDepth { get; set; }
    public int MinSamplesSplit { get; set; }
    public List<string> ClassLabels { get; set; } = new();
    public FittedFeatureSchema? UnaSchema { get; set; }
    public GenericTabularSchema? GenericSchema { get; set; }
    public List<DecisionTreeNode> Trees { get; set; } = new();
}

public sealed class GenericTabularSchema
{
    public string SchemaVersion { get; set; } = AnalyticsConstants.ExternalCsvSchemaVersion;
    public List<string> FeatureNames { get; set; } = new();
    public List<string> NumericColumns { get; set; } = new();
    public List<string> CategoricalColumns { get; set; } = new();
    public Dictionary<string, double> NumericMedians { get; set; } = new();
    public Dictionary<string, List<string>> CategoricalVocabularies { get; set; } = new();
}

public sealed class LinearRegressionArtifactPayload
{
    public string SchemaVersion { get; set; } = AnalyticsConstants.ForecastingSchemaVersion;
    public MonthlyDemandMetric Metric { get; set; }
    public double Intercept { get; set; }
    public double Slope { get; set; }
    public double BaselineMean { get; set; }
    public int TrainingMonthsCount { get; set; }
    public DateTime? LastTrainingMonthStart { get; set; }
}

public sealed class ExternalCsvMetadata
{
    public string DatasetTitle { get; set; } = "";
    public string SourceName { get; set; } = "";
    public string SourceUrl { get; set; } = "";
    public string License { get; set; } = "";
    public string TargetColumn { get; set; } = "";
    public List<string> AvailableColumns { get; set; } = new();
    public List<string> SelectedFeatureColumns { get; set; } = new();
    public int TotalRowsParsed { get; set; }
    public int DuplicateRowsDetected { get; set; }
    public Dictionary<string, int> MissingCountsByColumn { get; set; } = new();
}

public sealed class ExternalBenchmarkResult
{
    public bool DatasetAvailable { get; init; }
    public string StatusMessage { get; init; } = "";
    public ExternalCsvMetadata Metadata { get; init; } = new();
    public ClassificationEvaluation? Evaluation { get; init; }
}

public sealed class RecommendationThresholdsConfig
{
    public string RuleVersion { get; set; } = AnalyticsConstants.DefaultRecommendationRuleVersion;
    public bool RulesAreDemonstrationThresholds { get; set; } = true;
    public int HighWorkloadActiveCasesThreshold { get; set; } = 8;
    public double ForecastSurgePercentThreshold { get; set; } = 15.0;
    public double PendingDocumentsBacklogPercentThreshold { get; set; } = 20.0;
    public double ConcernConcentrationPercentThreshold { get; set; } = 30.0;
    public int WorkloadImbalanceGapThreshold { get; set; } = 5;
    public int MinimumMonthsForForecastRule { get; set; } = 6;
}

public sealed record RecommendationItem(
    string Title,
    string Category,
    string SupportingAnalyticalData,
    string TriggeredRule,
    string Reason,
    string SuggestedOperationalAction,
    string ApplicableReportingPeriod,
    DateTime GeneratedAtUtc,
    string RuleVersion,
    bool IsDemonstrationRule);

public sealed record PredictionHistoryRow(
    string Id,
    string PredictionKind,
    string ModelName,
    string ArtifactVersion,
    string ForecastHorizon,
    string ForecastPeriodLabel,
    string RuleVersion,
    bool IsDemonstration,
    DateTime PredictedAtUtc,
    string SummaryText);

public sealed record ModelRegistryRow(
    string Id,
    string ModelKey,
    string ModelName,
    string Algorithm,
    string TargetVariable,
    string FeatureSchemaVersion,
    string ArtifactVersion,
    string DatasetSource,
    string DatasetVersion,
    string ValidationStatus,
    bool IsActive,
    DateTime TrainedAtUtc,
    string TrainedByName,
    int TrainingRecordCount,
    int TestingRecordCount,
    int? RandomSeed,
    string BaselineSummary,
    string KnownLimitations,
    bool ArtifactIntegrityValid,
    string ArtifactIntegrityMessage);

public sealed class OperationalPredictionStatus
{
    public bool HasValidatedPriorityModel { get; init; }
    public bool HasValidatedAssistanceModel { get; init; }
    public string PriorityStatusMessage { get; init; } = AnalyticsConstants.InsufficientValidatedDataMessage;
    public string AssistanceStatusMessage { get; init; } = AnalyticsConstants.InsufficientValidatedDataMessage;
}

public sealed class AnalyticsDashboardBundle
{
    public DataReadinessAssessment Readiness { get; init; } = new();
    public OperationalPredictionStatus OperationalStatus { get; init; } = new();
    public ClassificationEvaluation? DemoClassification { get; init; }
    public ClassificationEvaluation? ExternalBenchmark { get; init; }
    public RegressionEvaluation? Forecast { get; init; }
    public List<MonthlyDemandObservation> MonthlyHistory { get; init; } = new();
    public List<RecommendationItem> Recommendations { get; init; } = new();
    public List<ModelRegistryRow> ModelRegistry { get; init; } = new();
    public List<PredictionHistoryRow> PredictionHistory { get; init; } = new();
}
