using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using UNAFinal.Core.Common;
using UNAFinal.Core.Data;
using UNAFinal.Core.Domain;
using UNAFinal.Core.Services;

namespace UNAFinal.Core.Analytics;

public sealed class AnalyticsStorageOptions
{
    public string ArtifactDirectory { get; set; } = Path.Combine(AppContext.BaseDirectory, "ml-artifacts");
    public DatasetOrigin CurrentDatasetOrigin { get; set; } = DatasetOrigin.UnaDemonstration;
}

/// <summary>
/// Orchestrates Phase 5 predictive analytics, model artifact storage/validation, baseline comparison,
/// external CSV benchmarking, and advisory recommendations while maintaining strict RBAC, anti-leakage,
/// anti-PII, and non-automation safeguards.
/// </summary>
public sealed class PredictiveAnalyticsService
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = false };

    private readonly IDbContextFactory<UnaDbContext> _factory;
    private readonly AccessService _access;
    private readonly DashboardService _dashboards;
    private readonly IClock _clock;
    private readonly AnalyticsStorageOptions _storageOptions;
    private readonly RecommendationThresholdsConfig _thresholds;
    private readonly DatasetExtractionService _extractor = new();
    private readonly RuleBasedRecommendationEngine _rules = new();

    public PredictiveAnalyticsService(
        IDbContextFactory<UnaDbContext> factory,
        AccessService access,
        DashboardService dashboards,
        IClock clock,
        AnalyticsStorageOptions? storageOptions = null,
        RecommendationThresholdsConfig? thresholds = null)
    {
        _factory = factory;
        _access = access;
        _dashboards = dashboards;
        _clock = clock;
        _storageOptions = storageOptions ?? new AnalyticsStorageOptions();
        _thresholds = thresholds ?? new RecommendationThresholdsConfig();
    }

    public RecommendationThresholdsConfig Thresholds => _thresholds;

    public async Task<ServiceResult<DataReadinessAssessment>> AssessDataReadinessAsync()
    {
        await using var db = await _factory.CreateDbContextAsync();
        var actor = await _access.ActorAsync(db);
        if (actor is null) return ServiceResult<DataReadinessAssessment>.From(AccessService.NotSignedIn());
        if (actor.Role != UserRole.Administrator) return ServiceResult<DataReadinessAssessment>.From(AccessService.AdminOnly());

        var assessment = await _extractor.AssessReadinessAsync(db, _clock);
        return ServiceResult<DataReadinessAssessment>.Ok(assessment);
    }

    public async Task<ServiceResult<AnalyticsDashboardBundle>> LoadDashboardBundleAsync(
        MonthlyDemandMetric forecastMetric = MonthlyDemandMetric.UniqueClientsServed,
        int forecastHorizonMonths = 1)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var actor = await _access.ActorAsync(db);
        if (actor is null) return ServiceResult<AnalyticsDashboardBundle>.From(AccessService.NotSignedIn());
        if (actor.Role != UserRole.Administrator) return ServiceResult<AnalyticsDashboardBundle>.From(AccessService.AdminOnly());

        var readiness = await _extractor.AssessReadinessAsync(db, _clock, _storageOptions.CurrentDatasetOrigin);
        var dashRes = await _dashboards.GetDecisionSupportAsync();
        if (!dashRes.Success)
            return ServiceResult<AnalyticsDashboardBundle>.Fail(dashRes.Code, dashRes.Errors);

        var history = await _extractor.ExtractMonthlyDemandSeriesAsync(db, _clock, excludeIncompleteCurrentMonth: true);
        var completedCount = history.Count(h => !h.IsCurrentIncompleteMonth && !h.IsMissingGapMonth);
        var (forecastStatus, forecastSource) = ResolveForecastStatusAndSource(completedCount);
        var forecast = LinearRegressionForecaster.EvaluateAndForecast(
            history,
            forecastMetric,
            forecastHorizonMonths,
            forecastSource,
            forecastStatus,
            _clock.UtcNow,
            _clock.Today,
            readiness.MissingGapMonthsCount);

        // Load previously trained & persisted artifacts WITHOUT triggering training on page load
        var artifacts = await db.MlModelArtifacts.AsNoTracking()
            .OrderByDescending(a => a.IsActive)
            .ThenByDescending(a => a.TrainedAtUtc)
            .ToListAsync();

        var registryRows = artifacts.Select(ToRegistryRow).ToList();

        var activeDemoCls = artifacts.FirstOrDefault(a =>
            a.Algorithm.StartsWith("RandomForest", StringComparison.OrdinalIgnoreCase)
            && ModelValidationStatuses.IsDemonstration(EffectiveStatus(a))
            && IsArtifactIntegrityOk(a).Valid);
        var demoEval = activeDemoCls is not null
            ? TryDeserialize<ClassificationEvaluation>(activeDemoCls.EvaluationMetricsJson)
            : null;

        var activeExternalCls = artifacts.FirstOrDefault(a =>
            a.Algorithm.StartsWith("RandomForest", StringComparison.OrdinalIgnoreCase)
            && ModelValidationStatuses.IsBenchmark(EffectiveStatus(a))
            && IsArtifactIntegrityOk(a).Valid);
        var externalEval = activeExternalCls is not null
            ? TryDeserialize<ClassificationEvaluation>(activeExternalCls.EvaluationMetricsJson)
            : null;

        var hasValidatedPriority = artifacts.Any(a =>
            a.IsActive && a.TargetVariable == nameof(ClassificationTarget.CasePriority)
            && ModelValidationStatuses.IsOperationallyValidated(EffectiveStatus(a))
            && IsArtifactIntegrityOk(a).Valid);
        var hasValidatedAssistance = artifacts.Any(a =>
            a.IsActive && a.TargetVariable == nameof(ClassificationTarget.AssistanceCategory)
            && ModelValidationStatuses.IsOperationallyValidated(EffectiveStatus(a))
            && IsArtifactIntegrityOk(a).Valid);

        var opStatus = new OperationalPredictionStatus
        {
            HasValidatedPriorityModel = hasValidatedPriority,
            HasValidatedAssistanceModel = hasValidatedAssistance,
            PriorityStatusMessage = hasValidatedPriority
                ? "Validated operational priority model loaded (advisory support only)."
                : AnalyticsConstants.InsufficientValidatedDataMessage,
            AssistanceStatusMessage = hasValidatedAssistance
                ? "Validated operational assistance-category model loaded (advisory support only)."
                : AnalyticsConstants.InsufficientValidatedDataMessage
        };

        var currentPeriodLabel = $"{PhTime.FromUtc(_clock.UtcNow):MMMM yyyy}";
        var recs = _rules.Generate(dashRes.Value, forecast, readiness, _thresholds, _clock.UtcNow, currentPeriodLabel);

        var predRows = await (from p in db.AnalyticsPredictions.AsNoTracking()
                              join m in db.MlModelArtifacts.AsNoTracking() on p.ModelArtifactId equals m.Id
                              orderby p.PredictedAtUtc descending, p.Id descending
                              select new PredictionHistoryRow(
                                  p.Id,
                                  p.PredictionKind,
                                  m.ModelName,
                                  p.ArtifactVersion,
                                  p.ForecastHorizon,
                                  p.ForecastPeriodLabel,
                                  p.RecommendationRuleVersion,
                                  p.IsDemonstration,
                                  p.PredictedAtUtc,
                                  p.OutputSummaryJson))
            .Take(24)
            .ToListAsync();

        return ServiceResult<AnalyticsDashboardBundle>.Ok(new AnalyticsDashboardBundle
        {
            Readiness = readiness,
            OperationalStatus = opStatus,
            DemoClassification = demoEval,
            ExternalBenchmark = externalEval,
            Forecast = forecast,
            MonthlyHistory = history,
            Recommendations = recs,
            ModelRegistry = registryRows,
            PredictionHistory = predRows
        });
    }

    public async Task<ServiceResult<ClassificationEvaluation>> TrainAndEvaluateRandomForestAsync(
        ClassificationTarget target,
        int seed = 2025,
        int numTrees = 25,
        int maxDepth = 8,
        bool includeIntakeWorkflowInputs = true)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var actor = await _access.ActorAsync(db);
        if (actor is null) return ServiceResult<ClassificationEvaluation>.From(AccessService.NotSignedIn());
        if (actor.Role != UserRole.Administrator) return ServiceResult<ClassificationEvaluation>.From(AccessService.AdminOnly());

        if (target == ClassificationTarget.CasePriority)
        {
            return ServiceResult<ClassificationEvaluation>.Fail(ErrorCode.InvalidState,
                $"{AnalyticsConstants.InsufficientValidatedDataMessage} No verified Case Priority (High/Medium/Low) training labels exist in UNA; synthetic threshold labeling is prohibited.");
        }

        var observations = await _extractor.ExtractClassificationObservationsAsync(db, target);
        if (observations.Count < 15)
        {
            return ServiceResult<ClassificationEvaluation>.Fail(ErrorCode.InvalidState,
                $"{AnalyticsConstants.InsufficientValidatedDataMessage} Found {observations.Count} sanitized observation(s); at least 15 required for train/test evaluation.");
        }

        return await TrainRandomForestInternalAsync(
            db, actor, observations, target.ToString(),
            datasetSource: _storageOptions.CurrentDatasetOrigin == DatasetOrigin.AuthorizedHistoricalCbss
                ? "Authorized Historical CBSS Dataset"
                : "UNA Fictional Demonstration Dataset (Sanitized)",
            validationStatus: _storageOptions.CurrentDatasetOrigin == DatasetOrigin.AuthorizedHistoricalCbss
                ? ModelValidationStatuses.PendingValidation
                : ModelValidationStatuses.DemonstrationOnly,
            modelKey: $"rf-{target}-demo",
            modelName: "Random Forest (Assistance Category — Research Demo)",
            seed: seed,
            numTrees: numTrees,
            maxDepth: maxDepth,
            includeIntakeWorkflowInputs: includeIntakeWorkflowInputs);
    }

    /// <summary>
    /// Allows authorized testing/evaluation of Random Forest CasePriority ONLY when an external/research labeled
    /// SanitizedCaseObservation list (e.g. deterministic unit test dataset or authorized historical dataset) is explicitly supplied.
    /// Never synthesizes missing labels or reads raw operational tables for priority labels.
    /// </summary>
    public async Task<ServiceResult<ClassificationEvaluation>> EvaluateLabeledObservationsAsync(
        IReadOnlyList<SanitizedCaseObservation> labeledObservations,
        string targetVariable,
        string datasetSource,
        string validationStatus,
        string modelKey,
        string modelName,
        int seed = 2025,
        int numTrees = 25,
        int maxDepth = 8,
        bool includeIntakeWorkflowInputs = true)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var actor = await _access.ActorAsync(db);
        if (actor is null) return ServiceResult<ClassificationEvaluation>.From(AccessService.NotSignedIn());
        if (actor.Role != UserRole.Administrator) return ServiceResult<ClassificationEvaluation>.From(AccessService.AdminOnly());

        if (labeledObservations.Count < 10)
        {
            return ServiceResult<ClassificationEvaluation>.Fail(ErrorCode.InvalidState,
                AnalyticsConstants.InsufficientValidatedDataMessage);
        }

        return await TrainRandomForestInternalAsync(
            db, actor, labeledObservations, targetVariable, datasetSource, validationStatus,
            modelKey, modelName, seed, numTrees, maxDepth, includeIntakeWorkflowInputs);
    }

    private async Task<ServiceResult<ClassificationEvaluation>> TrainRandomForestInternalAsync(
        UnaDbContext db,
        User actor,
        IReadOnlyList<SanitizedCaseObservation> observations,
        string targetVariable,
        string datasetSource,
        string validationStatus,
        string modelKey,
        string modelName,
        int seed,
        int numTrees,
        int maxDepth,
        bool includeIntakeWorkflowInputs)
    {
        var split = DataPreprocessingPipeline.SplitByClientGroup(observations, 0.80, seed);
        if (split.Train.Count < 5 || split.Test.Count < 2)
        {
            return ServiceResult<ClassificationEvaluation>.Fail(ErrorCode.InvalidState,
                AnalyticsConstants.InsufficientValidatedDataMessage);
        }

        var classes = split.Train.Select(o => o.TargetLabel)
            .Concat(split.Test.Select(o => o.TargetLabel))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToList();
        if (classes.Count < 2)
        {
            return ServiceResult<ClassificationEvaluation>.Fail(ErrorCode.InvalidState,
                $"{AnalyticsConstants.InsufficientValidatedDataMessage} Target variable '{targetVariable}' has fewer than 2 classes.");
        }

        // Fit encoders & missing-value medians STRICTLY on training partition
        var schema = DataPreprocessingPipeline.FitUnaSchema(split.Train, includeIntakeWorkflowInputs);
        var trainDs = DataPreprocessingPipeline.TransformUna(split.Train, schema, classes);
        var testDs = DataPreprocessingPipeline.TransformUna(split.Test, schema, classes);

        var opts = new RandomForestClassifierEngine.TrainOptions(numTrees, maxDepth, MinSamplesSplit: 4, Seed: seed);
        var trees = RandomForestClassifierEngine.Train(trainDs.X, trainDs.Y, classes.Count, opts);
        var preds = RandomForestClassifierEngine.PredictAll(trees, testDs.X, classes.Count);

        var eval = RandomForestClassifierEngine.Evaluate(
            modelName: modelName,
            targetVariable: targetVariable,
            datasetSource: datasetSource,
            validationStatus: validationStatus,
            seed: seed,
            options: opts,
            yTrain: trainDs.Y,
            yTest: testDs.Y,
            yPredRf: preds,
            classLabels: classes,
            uniqueTrainClients: split.UniqueTrainClients,
            uniqueTestClients: split.UniqueTestClients,
            zeroClientOverlap: split.ZeroClientOverlap,
            testGroupTags: testDs.GroupTags,
            additionalLimitations: new[]
            {
                $"Client-grouped split ({split.UniqueTrainClients} train / {split.UniqueTestClients} test clients); PII and post-intake outcomes strictly excluded.",
                $"Train duplicate feature signatures: {trainDs.DuplicateFeatureRowsCount}; Validation status: {validationStatus}."
            },
            evaluatedAtUtc: _clock.UtcNow);

        var payload = new RandomForestArtifactPayload
        {
            SchemaVersion = AnalyticsConstants.CurrentFeatureSchemaVersion,
            TargetVariable = targetVariable,
            Seed = seed,
            NumTrees = numTrees,
            MaxDepth = maxDepth,
            MinSamplesSplit = opts.MinSamplesSplit,
            ClassLabels = classes,
            UnaSchema = schema,
            Trees = trees
        };

        var payloadJson = JsonSerializer.Serialize(payload, JsonOpts);
        var checksum = ComputeSha256(payloadJson);
        var versionNumber = await NextVersionAsync(db, modelKey);
        var artifactFile = TryWriteArtifactFile(modelKey, versionNumber, payloadJson);

        await DeactivateModelKeyAsync(db, modelKey);

        var artifact = new MlModelArtifact
        {
            ModelKey = modelKey,
            ModelName = modelName,
            Algorithm = "RandomForestClassifier",
            TargetVariable = targetVariable,
            FeatureSchemaVersion = AnalyticsConstants.CurrentFeatureSchemaVersion,
            ArtifactVersion = versionNumber,
            DatasetSource = datasetSource,
            DatasetVersion = $"obs-{observations.Count}-{_clock.Today:yyyyMMdd}",
            ValidationStatus = validationStatus,
            IsActive = true,
            TrainedAtUtc = _clock.UtcNow,
            TrainedByUserId = actor.Id,
            TrainedByName = actor.Name,
            TrainingRecordCount = split.Train.Count,
            TestingRecordCount = split.Test.Count,
            RandomSeed = seed,
            ParametersJson = JsonSerializer.Serialize(opts, JsonOpts),
            BaselineSummary = $"Majority='{eval.MajorityBaselineClass}' (Acc={eval.MajorityBaselineAccuracy:P1}, MacroF1={eval.MajorityBaselineMacroF1:P1}) vs RF (Acc={eval.Accuracy:P1}, MacroF1={eval.MacroF1:P1})",
            EvaluationMetricsJson = JsonSerializer.Serialize(eval, JsonOpts),
            KnownLimitations = string.Join(" ", eval.Limitations),
            ArtifactFilePath = artifactFile,
            ArtifactChecksum = checksum,
            SerializedPayloadJson = payloadJson
        };
        db.MlModelArtifacts.Add(artifact);
        await db.SaveChangesAsync();

        db.AnalyticsPredictions.Add(new AnalyticsPredictionLog
        {
            ModelArtifactId = artifact.Id,
            PredictionKind = "ClassificationEvaluation",
            ForecastHorizon = "N/A",
            ForecastPeriodLabel = $"{_clock.Today:MMM yyyy}",
            PredictedAtUtc = _clock.UtcNow,
            ArtifactVersion = artifact.ArtifactVersion,
            FeatureSchemaVersion = artifact.FeatureSchemaVersion,
            RecommendationRuleVersion = _thresholds.RuleVersion,
            IsDemonstration = !ModelValidationStatuses.IsOperationallyValidated(validationStatus),
            GeneratedByUserId = actor.Id,
            OutputSummaryJson = $"RF Acc={eval.Accuracy:P1}, MacroF1={eval.MacroF1:P1} vs Majority Acc={eval.MajorityBaselineAccuracy:P1}"
        });

        AuditLog.Add(db, _clock, actor, AuditActions.ModelTrained, "MlModelArtifact", artifact.Id.ToString(),
            $"Trained {artifact.ModelName} ({artifact.ArtifactVersion}, Status={artifact.ValidationStatus}) for target {targetVariable}: RF Acc={eval.Accuracy:P1}, Baseline Acc={eval.MajorityBaselineAccuracy:P1}.",
            null, null, artifact.ValidationStatus);
        await db.SaveChangesAsync();

        return ServiceResult<ClassificationEvaluation>.Ok(eval);
    }

    public async Task<ServiceResult<RegressionEvaluation>> TrainAndSaveForecastModelAsync(
        MonthlyDemandMetric metric = MonthlyDemandMetric.UniqueClientsServed,
        int requestedHorizonMonths = 1)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var actor = await _access.ActorAsync(db);
        if (actor is null) return ServiceResult<RegressionEvaluation>.From(AccessService.NotSignedIn());
        if (actor.Role != UserRole.Administrator) return ServiceResult<RegressionEvaluation>.From(AccessService.AdminOnly());

        var readiness = await _extractor.AssessReadinessAsync(db, _clock, _storageOptions.CurrentDatasetOrigin);
        var history = await _extractor.ExtractMonthlyDemandSeriesAsync(db, _clock, excludeIncompleteCurrentMonth: true);
        var completedCount = history.Count(h => !h.IsCurrentIncompleteMonth && !h.IsMissingGapMonth);
        var (validationStatus, source) = ResolveForecastStatusAndSource(completedCount);

        var eval = LinearRegressionForecaster.EvaluateAndForecast(
            history, metric, requestedHorizonMonths, source, validationStatus, _clock.UtcNow, _clock.Today, readiness.MissingGapMonthsCount);

        if (eval.TotalHistoricalMonths < 3)
            return ServiceResult<RegressionEvaluation>.Fail(ErrorCode.InvalidState, eval.HorizonStatusMessage ?? AnalyticsConstants.InsufficientValidatedDataMessage);

        var completed = history.Where(h => !h.IsCurrentIncompleteMonth && !h.IsMissingGapMonth).ToList();
        var payload = new LinearRegressionArtifactPayload
        {
            SchemaVersion = AnalyticsConstants.ForecastingSchemaVersion,
            Metric = metric,
            Intercept = eval.Intercept,
            Slope = eval.Slope,
            BaselineMean = eval.BaselineMean,
            TrainingMonthsCount = eval.TotalHistoricalMonths,
            LastTrainingMonthStart = completed.Count > 0 ? new DateTime(completed[^1].Year, completed[^1].Month, 1) : null
        };

        var modelKey = $"lr-{metric}";
        var payloadJson = JsonSerializer.Serialize(payload, JsonOpts);
        var checksum = ComputeSha256(payloadJson);
        var version = await NextVersionAsync(db, modelKey);
        var filePath = TryWriteArtifactFile(modelKey, version, payloadJson);

        await DeactivateModelKeyAsync(db, modelKey);

        var artifact = new MlModelArtifact
        {
            ModelKey = modelKey,
            ModelName = $"Linear Regression Forecaster ({eval.MetricLabel})",
            Algorithm = "LinearRegression",
            TargetVariable = metric.ToString(),
            FeatureSchemaVersion = AnalyticsConstants.ForecastingSchemaVersion,
            ArtifactVersion = version,
            DatasetSource = source,
            DatasetVersion = $"months-{eval.TotalHistoricalMonths}-{_clock.Today:yyyyMMdd}",
            ValidationStatus = validationStatus,
            IsActive = true,
            TrainedAtUtc = _clock.UtcNow,
            TrainedByUserId = actor.Id,
            TrainedByName = actor.Name,
            TrainingRecordCount = eval.TrainObservations,
            TestingRecordCount = eval.TestObservations,
            RandomSeed = null,
            ParametersJson = JsonSerializer.Serialize(new { eval.Intercept, eval.Slope, HorizonMonths = requestedHorizonMonths }, JsonOpts),
            BaselineSummary = $"Historical Avg={eval.BaselineMean:0.##} (MAE={eval.BaselineMae:0.##}, RMSE={eval.BaselineRmse:0.##}) vs OLS MAE={eval.ModelMae:0.##}, RMSE={eval.ModelRmse:0.##}",
            EvaluationMetricsJson = JsonSerializer.Serialize(eval, JsonOpts),
            KnownLimitations = string.Join(" ", eval.Limitations),
            ArtifactFilePath = filePath,
            ArtifactChecksum = checksum,
            SerializedPayloadJson = payloadJson
        };
        db.MlModelArtifacts.Add(artifact);
        await db.SaveChangesAsync();

        var firstForecast = eval.Points.FirstOrDefault(p => p.IsForecast);
        db.AnalyticsPredictions.Add(new AnalyticsPredictionLog
        {
            ModelArtifactId = artifact.Id,
            PredictionKind = "DemandForecast",
            ForecastHorizon = $"Next {requestedHorizonMonths} Month(s)",
            ForecastPeriodLabel = firstForecast?.PeriodLabel ?? $"{_clock.Today:MMM yyyy}",
            PredictedAtUtc = _clock.UtcNow,
            ArtifactVersion = version,
            FeatureSchemaVersion = AnalyticsConstants.ForecastingSchemaVersion,
            RecommendationRuleVersion = _thresholds.RuleVersion,
            IsDemonstration = !ModelValidationStatuses.IsOperationallyValidated(validationStatus),
            GeneratedByUserId = actor.Id,
            OutputSummaryJson = firstForecast is not null
                ? $"Predicted={firstForecast.DisplayPrediction:0.##} (Raw={firstForecast.RawLinearPrediction:0.##}); MAE={eval.ModelMae:0.##} vs BaseMAE={eval.BaselineMae:0.##}"
                : eval.HorizonStatusMessage ?? "No forecast emitted"
        });

        AuditLog.Add(db, _clock, actor, AuditActions.ForecastGenerated, "MlModelArtifact", artifact.Id.ToString(),
            $"Trained & logged Linear Regression forecast ({metric}, {version}, MAE={eval.ModelMae:0.##} vs Baseline {eval.BaselineMae:0.##}).",
            null, null, validationStatus);
        await db.SaveChangesAsync();

        return ServiceResult<RegressionEvaluation>.Ok(eval);
    }

    public async Task<ServiceResult<ExternalBenchmarkResult>> RunExternalBenchmarkAsync(
        ExternalBenchmarkRequest request,
        string? inlineCsvOverride = null)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var actor = await _access.ActorAsync(db);
        if (actor is null) return ServiceResult<ExternalBenchmarkResult>.From(AccessService.NotSignedIn());
        if (actor.Role != UserRole.Administrator) return ServiceResult<ExternalBenchmarkResult>.From(AccessService.AdminOnly());

        var result = inlineCsvOverride is not null
            ? ExternalDatasetBenchmarkService.EvaluateCsvContent(inlineCsvOverride, request)
            : ExternalDatasetBenchmarkService.EvaluateCsvFile(request);

        if (result.Evaluation is not { } eval)
            return ServiceResult<ExternalBenchmarkResult>.Ok(result);

        var modelKey = "rf-external-benchmark";
        var evalJson = JsonSerializer.Serialize(eval, JsonOpts);
        var version = await NextVersionAsync(db, modelKey);
        var payloadJson = JsonSerializer.Serialize(result.Metadata, JsonOpts);
        var checksum = ComputeSha256(payloadJson);

        await DeactivateModelKeyAsync(db, modelKey);
        var artifact = new MlModelArtifact
        {
            ModelKey = modelKey,
            ModelName = eval.ModelName,
            Algorithm = "RandomForestClassifier",
            TargetVariable = eval.TargetVariable,
            FeatureSchemaVersion = AnalyticsConstants.ExternalCsvSchemaVersion,
            ArtifactVersion = version,
            DatasetSource = eval.DatasetSource,
            DatasetVersion = $"rows-{result.Metadata.TotalRowsParsed}",
            ValidationStatus = ModelValidationStatuses.BenchmarkOnly,
            IsActive = true,
            TrainedAtUtc = _clock.UtcNow,
            TrainedByUserId = actor.Id,
            TrainedByName = actor.Name,
            TrainingRecordCount = eval.TrainingRecords,
            TestingRecordCount = eval.TestingRecords,
            RandomSeed = eval.Seed,
            ParametersJson = eval.ParametersSummary,
            BaselineSummary = $"Majority='{eval.MajorityBaselineClass}' ({eval.MajorityBaselineAccuracy:P1}) vs RF ({eval.Accuracy:P1})",
            EvaluationMetricsJson = evalJson,
            KnownLimitations = string.Join(" ", eval.Limitations),
            ArtifactFilePath = "",
            ArtifactChecksum = checksum,
            SerializedPayloadJson = payloadJson
        };
        db.MlModelArtifacts.Add(artifact);
        await db.SaveChangesAsync();

        AuditLog.Add(db, _clock, actor, AuditActions.ExternalDatasetImported, "MlModelArtifact", artifact.Id.ToString(),
            $"Benchmarked external CSV dataset '{request.DatasetTitle}' ({eval.TotalRecords} rows): RF Acc={eval.Accuracy:P1}, Majority={eval.MajorityBaselineAccuracy:P1}.",
            null, null, ModelValidationStatuses.BenchmarkOnly);
        await db.SaveChangesAsync();

        return ServiceResult<ExternalBenchmarkResult>.Ok(result);
    }

    /// <summary>
    /// Explicitly promotes an intact, evaluated model trained on an authorized historical CBSS dataset
    /// to Operationally Validated after human governance review. Blocks fictional demonstration &amp; benchmark models.
    /// </summary>
    public async Task<ServiceResult> ApproveOperationalValidationAsync(string artifactId, string reviewNotes)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var actor = await _access.ActorAsync(db);
        if (actor is null) return AccessService.NotSignedIn();
        if (actor.Role != UserRole.Administrator) return AccessService.AdminOnly();

        if (string.IsNullOrWhiteSpace(reviewNotes))
            return ServiceResult.Fail(ErrorCode.Validation, "Validation review notes are required before operational approval.");

        var target = await db.MlModelArtifacts.FirstOrDefaultAsync(a => a.Id == artifactId);
        if (target is null) return ServiceResult.Fail(ErrorCode.NotFound, "Model artifact not found.");

        if (_storageOptions.CurrentDatasetOrigin != DatasetOrigin.AuthorizedHistoricalCbss
            || ModelValidationStatuses.IsDemonstration(target.ValidationStatus)
            || ModelValidationStatuses.IsBenchmark(target.ValidationStatus)
            || target.DatasetSource.Contains("Fictional", StringComparison.OrdinalIgnoreCase)
            || target.DatasetSource.Contains("Demonstration", StringComparison.OrdinalIgnoreCase)
            || target.DatasetSource.Contains("External", StringComparison.OrdinalIgnoreCase))
        {
            return ServiceResult.Fail(ErrorCode.InvalidState,
                "Fictional demonstration and external benchmark models cannot be promoted to Operationally Validated.");
        }

        if (target.TestingRecordCount <= 0)
            return ServiceResult.Fail(ErrorCode.InvalidState, "Model artifact lacks documented test-set evaluation metrics.");

        var integrity = IsArtifactIntegrityOk(target);
        if (!integrity.Valid)
            return ServiceResult.Fail(ErrorCode.InvalidState, integrity.Message);

        await DeactivateModelKeyAsync(db, target.ModelKey);
        var prev = target.ValidationStatus;
        target.ValidationStatus = ModelValidationStatuses.OperationallyValidated;
        target.IsActive = true;

        AuditLog.Add(db, _clock, actor, AuditActions.ModelActivated, "MlModelArtifact", target.Id.ToString(),
            $"Approved operational validation for {target.ModelName} v{target.ArtifactVersion}: {reviewNotes.Trim()}",
            null, prev, ModelValidationStatuses.OperationallyValidated);
        await db.SaveChangesAsync();
        return ServiceResult.Ok();
    }

    public async Task<ServiceResult> ActivateArtifactAsync(string artifactId)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var actor = await _access.ActorAsync(db);
        if (actor is null) return AccessService.NotSignedIn();
        if (actor.Role != UserRole.Administrator) return AccessService.AdminOnly();

        var target = await db.MlModelArtifacts.FirstOrDefaultAsync(a => a.Id == artifactId);
        if (target is null) return ServiceResult.Fail(ErrorCode.NotFound, "Model artifact not found.");

        var integrity = IsArtifactIntegrityOk(target);
        if (!integrity.Valid)
            return ServiceResult.Fail(ErrorCode.InvalidState, integrity.Message);

        await DeactivateModelKeyAsync(db, target.ModelKey);
        var effectiveStatus = EffectiveStatus(target);
        if (!string.Equals(target.ValidationStatus, effectiveStatus, StringComparison.Ordinal))
            target.ValidationStatus = effectiveStatus;
        target.IsActive = true;

        AuditLog.Add(db, _clock, actor, AuditActions.ModelActivated, "MlModelArtifact", target.Id.ToString(),
            $"Activated {target.ModelName} v{target.ArtifactVersion} (ValidationStatus={effectiveStatus}).",
            null, null, effectiveStatus);
        await db.SaveChangesAsync();
        return ServiceResult.Ok();
    }

    /// <summary>
    /// Performs read-only inference by loading a saved artifact from storage (never retrains during inference!).
    /// Rejects incompatible schema versions, missing files, or tampered checksums cleanly.
    /// Does not modify any client priority, queue, eligibility, or database case state.
    /// </summary>
    public async Task<ServiceResult<(string PredictedLabel, IReadOnlyDictionary<string, double> Probabilities, bool IsDemonstration)>> InferWithSavedArtifactAsync(
        string artifactId,
        SanitizedCaseObservation sanitizedInput)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var actor = await _access.ActorAsync(db);
        if (actor is null)
            return ServiceResult<(string, IReadOnlyDictionary<string, double>, bool)>.From(AccessService.NotSignedIn());
        if (actor.Role != UserRole.Administrator)
            return ServiceResult<(string, IReadOnlyDictionary<string, double>, bool)>.From(AccessService.AdminOnly());

        var artifact = await db.MlModelArtifacts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == artifactId);
        if (artifact is null)
            return ServiceResult<(string, IReadOnlyDictionary<string, double>, bool)>.Fail(ErrorCode.NotFound, "Saved model artifact not found.");

        var integrity = IsArtifactIntegrityOk(artifact);
        if (!integrity.Valid)
            return ServiceResult<(string, IReadOnlyDictionary<string, double>, bool)>.Fail(ErrorCode.InvalidState, integrity.Message);

        if (artifact.Algorithm != "RandomForestClassifier")
            return ServiceResult<(string, IReadOnlyDictionary<string, double>, bool)>.Fail(ErrorCode.Validation, "Selected artifact is not a Random Forest classification model.");

        RandomForestArtifactPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<RandomForestArtifactPayload>(artifact.SerializedPayloadJson);
        }
        catch (JsonException)
        {
            return ServiceResult<(string, IReadOnlyDictionary<string, double>, bool)>.Fail(ErrorCode.InvalidState, "Saved model payload is corrupted or unreadable.");
        }

        if (payload is null || payload.UnaSchema is null || payload.Trees.Count == 0
            || !string.Equals(payload.SchemaVersion, AnalyticsConstants.CurrentFeatureSchemaVersion, StringComparison.Ordinal))
        {
            return ServiceResult<(string, IReadOnlyDictionary<string, double>, bool)>.Fail(ErrorCode.InvalidState,
                $"Model artifact schema '{payload?.SchemaVersion ?? "(missing)"}' is incompatible with expected schema '{AnalyticsConstants.CurrentFeatureSchemaVersion}'.");
        }

        var vec = DataPreprocessingPipeline.TransformSingleUna(sanitizedInput, payload.UnaSchema);
        var probs = RandomForestClassifierEngine.PredictProbabilities(payload.Trees, vec, payload.ClassLabels.Count);
        var bestIdx = 0;
        for (var i = 1; i < probs.Length; i++)
            if (probs[i] > probs[bestIdx]) bestIdx = i;

        var probDict = new Dictionary<string, double>(StringComparer.Ordinal);
        for (var i = 0; i < payload.ClassLabels.Count; i++)
            probDict[payload.ClassLabels[i]] = Math.Round(probs[i], 4);

        var effectiveStatus = EffectiveStatus(artifact);
        return ServiceResult<(string, IReadOnlyDictionary<string, double>, bool)>.Ok((
            payload.ClassLabels[bestIdx],
            probDict,
            !ModelValidationStatuses.IsOperationallyValidated(effectiveStatus)));
    }

    private (string Status, string Source) ResolveForecastStatusAndSource(int completedMonthsCount)
    {
        if (completedMonthsCount < 3)
            return (ModelValidationStatuses.InsufficientData,
                _storageOptions.CurrentDatasetOrigin == DatasetOrigin.AuthorizedHistoricalCbss
                    ? "Authorized Historical CBSS Dataset"
                    : "UNA Fictional Demonstration Dataset (Synthetic Prototype)");

        if (_storageOptions.CurrentDatasetOrigin == DatasetOrigin.AuthorizedHistoricalCbss)
            return (ModelValidationStatuses.PendingValidation, "Authorized Historical CBSS Dataset");

        return (ModelValidationStatuses.DemonstrationOnly, "UNA Fictional Demonstration Dataset (Synthetic Prototype)");
    }

    private string EffectiveStatus(MlModelArtifact a) =>
        ModelValidationStatuses.EffectiveStatus(a.ValidationStatus, a.DatasetSource, _storageOptions.CurrentDatasetOrigin, a.TestingRecordCount);

    private static (bool Valid, string Message) IsArtifactIntegrityOk(MlModelArtifact a)
    {
        var expectedSchema = a.Algorithm switch
        {
            "LinearRegression" => AnalyticsConstants.ForecastingSchemaVersion,
            _ when ModelValidationStatuses.IsBenchmark(a.ValidationStatus) => AnalyticsConstants.ExternalCsvSchemaVersion,
            _ => AnalyticsConstants.CurrentFeatureSchemaVersion
        };

        if (!string.Equals(a.FeatureSchemaVersion, expectedSchema, StringComparison.Ordinal))
            return (false, $"Incompatible feature schema '{a.FeatureSchemaVersion}'; expected '{expectedSchema}'.");

        if (string.IsNullOrWhiteSpace(a.SerializedPayloadJson) || ComputeSha256(a.SerializedPayloadJson) != a.ArtifactChecksum)
            return (false, "Artifact checksum validation failed or payload is empty.");

        if (!string.IsNullOrWhiteSpace(a.ArtifactFilePath))
        {
            if (!File.Exists(a.ArtifactFilePath))
                return (false, $"Referenced artifact file is missing: {a.ArtifactFilePath}");
            try
            {
                var fileContent = File.ReadAllText(a.ArtifactFilePath, Encoding.UTF8);
                if (ComputeSha256(fileContent) != a.ArtifactChecksum)
                    return (false, "Artifact disk file hash does not match registered checksum.");
            }
            catch (Exception ex)
            {
                return (false, $"Unable to read artifact disk file: {ex.Message}");
            }
        }

        return (true, "Artifact integrity and schema verified.");
    }

    private ModelRegistryRow ToRegistryRow(MlModelArtifact a)
    {
        var (ok, msg) = IsArtifactIntegrityOk(a);
        return new ModelRegistryRow(
            a.Id, a.ModelKey, a.ModelName, a.Algorithm, a.TargetVariable,
            a.FeatureSchemaVersion, a.ArtifactVersion, a.DatasetSource, a.DatasetVersion,
            EffectiveStatus(a), a.IsActive, a.TrainedAtUtc, a.TrainedByName,
            a.TrainingRecordCount, a.TestingRecordCount, a.RandomSeed,
            a.BaselineSummary, a.KnownLimitations, ok, msg);
    }

    private string TryWriteArtifactFile(string modelKey, string version, string payloadJson)
    {
        try
        {
            Directory.CreateDirectory(_storageOptions.ArtifactDirectory);
            var safeKey = new string(modelKey.Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_').ToArray());
            var path = Path.Combine(_storageOptions.ArtifactDirectory, $"{safeKey}-{version}.json");
            File.WriteAllText(path, payloadJson, Encoding.UTF8);
            return path;
        }
        catch
        {
            return "";
        }
    }

    private static async Task DeactivateModelKeyAsync(UnaDbContext db, string modelKey)
    {
        var existing = await db.MlModelArtifacts.Where(a => a.ModelKey == modelKey && a.IsActive).ToListAsync();
        foreach (var item in existing) item.IsActive = false;
    }

    private static async Task<string> NextVersionAsync(UnaDbContext db, string modelKey)
    {
        var count = await db.MlModelArtifacts.CountAsync(a => a.ModelKey == modelKey);
        return $"1.{count}.0";
    }

    private static string ComputeSha256(string content)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(content));
        return Convert.ToHexString(bytes);
    }

    private static T? TryDeserialize<T>(string json) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(json); }
        catch { return null; }
    }
}
