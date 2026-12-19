using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using UNAFinal.Core.Analytics;
using UNAFinal.Core.Common;
using UNAFinal.Core.Data;
using UNAFinal.Core.Domain;
using UNAFinal.Core.Services;

namespace UNAFinal.Tests;

public class Phase5PredictiveAnalyticsTests
{
    private static List<SanitizedCaseObservation> BuildDeterministicClassificationObservations()
    {
        var list = new List<SanitizedCaseObservation>();
        // 30 synthetic research-mode clients cleanly separable by income + previous visits + recent crisis
        // ClientId 500..529; ClientId 500 has 3 visits to verify grouped splitting keeps all 3 together
        for (var c = 0; c < 30; c++)
        {
            var clientId = $"C{500 + c:00000}";
            var visitCountForClient = c == 0 ? 3 : 1;
            for (var v = 0; v < visitCountForClient; v++)
            {
                string label;
                decimal? income;
                bool crisis;
                string sector;

                if (c % 3 == 0)
                {
                    label = "High";
                    income = 0m;
                    crisis = true;
                    sector = Lists.Sectors[0];
                }
                else if (c % 3 == 1)
                {
                    label = "Medium";
                    income = 4500m;
                    crisis = false;
                    sector = Lists.Sectors[2];
                }
                else
                {
                    label = "Low";
                    income = 14000m;
                    crisis = false;
                    sector = Lists.Sectors[1];
                }

                list.Add(new SanitizedCaseObservation
                {
                    GroupKeyClientId = clientId,
                    ObservationId = $"IF{500 + c:00000}_{v}",
                    VisitDate = new DateTime(2025, (c % 9) + 1, 10 + v),
                    Sector = sector,
                    Age = 28 + (c % 40),
                    BirthdateUnknown = c % 5 == 0,
                    MonthlyIncome = income,
                    CombinedFamilyIncome = income,
                    PreviousVisitCount = v,
                    Program = c % 2 == 0 ? "AICS" : "AKAP",
                    ServiceLocation = "Onsite",
                    ModeOfVisit = "Walk-in",
                    HasSeparateBeneficiary = false,
                    HadRecentCrisis = crisis,
                    TransactionMonth = (c % 9) + 1,
                    IncomeLevelBucket = DatasetExtractionService.IncomeBucket(income),
                    GroupSex = c % 2 == 0 ? "Female" : "Male",
                    TargetLabel = label
                });
            }
        }
        return list;
    }

    [Fact]
    public async Task ReadinessAndExtraction_ExcludesPiiAndLeakage_RefusesFabricatedPriority_AndSeparatesMetrics()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginAdminAsync();

        var res = await host.Get<PredictiveAnalyticsService>().AssessDataReadinessAsync();
        Assert.True(res.Success, res.Message);

        var r = res.Value!;
        Assert.True(r.TotalClients >= 90);
        Assert.False(r.HasVerifiedPriorityLabels);
        Assert.Equal(0, r.VerifiedPriorityLabelCount);
        Assert.False(r.IsOperationalClassificationReady);
        Assert.Equal(AnalyticsConstants.InsufficientValidatedDataMessage, r.OperationalClassificationMessage);
        Assert.Contains("Client.FullName", r.PiiFieldsExcluded);
        Assert.Contains("Client.Pcn", r.PiiFieldsExcluded);
        Assert.Contains("Client.Status", r.LeakageFieldsExcluded);
        Assert.Contains("IntakeForm.Plan", r.LeakageFieldsExcluded);
        Assert.True(r.IncomeZeroCount > 0);
        Assert.True(r.IncomePresentCount > 0);

        // CasePriority extraction & training on UNA operational records must refuse to fabricate labels
        var prioRes = await host.Get<PredictiveAnalyticsService>()
            .TrainAndEvaluateRandomForestAsync(ClassificationTarget.CasePriority);
        Assert.False(prioRes.Success);
        Assert.Contains(AnalyticsConstants.InsufficientValidatedDataMessage, prioRes.Message);

        // Monthly series extraction keeps all 4 metrics separated and excludes incomplete current month (Oct 2025 on FakeClock 2025-10-05)
        var extractor = new DatasetExtractionService();
        await using var db = await host.DbFactory.CreateDbContextAsync();
        var series = await extractor.ExtractMonthlyDemandSeriesAsync(db, host.Clock, excludeIncompleteCurrentMonth: true);
        Assert.DoesNotContain(series, s => s.Year == 2025 && s.Month == 10);
        Assert.True(series.Count >= 9);
        Assert.All(series, s => Assert.False(s.IsCurrentIncompleteMonth));
    }

    [Fact]
    public void PreprocessingPipeline_PreventsClientGroupOverlap_PreservesZeroVsNullIncome_AndFitsStrictlyOnTrain()
    {
        var obs = BuildDeterministicClassificationObservations();
        var split = DataPreprocessingPipeline.SplitByClientGroup(obs, trainFraction: 0.80, seed: 2025);

        Assert.True(split.ZeroClientOverlap);
        var trainClients = split.Train.Select(x => x.GroupKeyClientId).ToHashSet();
        var testClients = split.Test.Select(x => x.GroupKeyClientId).ToHashSet();
        Assert.Empty(trainClients.Intersect(testClients));

        // Client C00500 had 3 visits -> all 3 MUST live exclusively in one split (no multi-visit client leakage)
        var c500InTrain = split.Train.Count(x => x.GroupKeyClientId == "C00500");
        var c500InTest = split.Test.Count(x => x.GroupKeyClientId == "C00500");
        Assert.True((c500InTrain == 3 && c500InTest == 0) || (c500InTrain == 0 && c500InTest == 3));

        // Fit strictly on train rows; extreme outlier inside Test row must NOT leak into Train AgeMedian or IncomeMedian
        var trainSample = new List<SanitizedCaseObservation>
        {
            new() { GroupKeyClientId = "C00001", Age = 30, MonthlyIncome = 0m, CombinedFamilyIncome = 0m, Sector = "S1", IncomeLevelBucket = "Zero", TargetLabel = "High" },
            new() { GroupKeyClientId = "C00002", Age = 40, MonthlyIncome = 4000m, CombinedFamilyIncome = 4000m, Sector = "S1", IncomeLevelBucket = "Below5000", TargetLabel = "Low" },
            new() { GroupKeyClientId = "C00003", Age = 50, MonthlyIncome = null, CombinedFamilyIncome = null, Sector = "S2", IncomeLevelBucket = "Missing", TargetLabel = "Medium" },
        };
        var testOutlier = new List<SanitizedCaseObservation>
        {
            new() { GroupKeyClientId = "C00099", Age = 120, MonthlyIncome = 999999m, CombinedFamilyIncome = 999999m, Sector = "UnseenSector", IncomeLevelBucket = "Missing", TargetLabel = "Medium" }
        };

        var schema = DataPreprocessingPipeline.FitUnaSchema(trainSample);
        Assert.Equal(40.0, schema.AgeMedian);
        Assert.Equal(2000.0, schema.IncomeMedian); // Median of [0, 4000] ONLY (test outlier excluded!)

        var encodedZero = DataPreprocessingPipeline.TransformSingleUna(trainSample[0], schema);
        var encodedMissing = DataPreprocessingPipeline.TransformSingleUna(trainSample[2], schema);

        var idxIncomeMissing = schema.FeatureNames.IndexOf("IsMonthlyIncomeMissing");
        var idxIncomeZero = schema.FeatureNames.IndexOf("IsMonthlyIncomeZero");
        Assert.Equal(0.0, encodedZero[idxIncomeMissing]);
        Assert.Equal(1.0, encodedZero[idxIncomeZero]);
        Assert.Equal(1.0, encodedMissing[idxIncomeMissing]);
        Assert.Equal(0.0, encodedMissing[idxIncomeZero]);

        // Unseen category in Test maps cleanly to __Other without mutating fitted schema
        var testEncoded = DataPreprocessingPipeline.TransformUna(testOutlier, schema, new[] { "High", "Low", "Medium" });
        var idxSectorOther = schema.FeatureNames.IndexOf("Sector:__Other");
        Assert.Equal(1.0, testEncoded.X[0][idxSectorOther]);
    }

    [Fact]
    public async Task RandomForestAndMajorityBaseline_ComputesTrueMetricsConfusionMatrixAndGroupErrors()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginAdminAsync();

        var analytics = host.Get<PredictiveAnalyticsService>();
        var data = BuildDeterministicClassificationObservations();

        var res = await analytics.EvaluateLabeledObservationsAsync(
            data,
            targetVariable: nameof(ClassificationTarget.CasePriority),
            datasetSource: "Deterministic Research Evaluation Dataset",
            validationStatus: ModelValidationStatuses.DemonstrationOnly,
            modelKey: "rf-research-eval",
            modelName: "Deterministic Priority Research Model",
            seed: 42,
            numTrees: 15,
            maxDepth: 6);

        Assert.True(res.Success, res.Message);
        var eval = res.Value!;

        Assert.True(eval.ZeroClientOverlapBetweenTrainAndTest);
        Assert.Equal(data.Count, eval.TotalRecords);
        Assert.True(eval.Accuracy > eval.MajorityBaselineAccuracy);
        Assert.True(eval.MacroF1 > eval.MajorityBaselineMacroF1);
        Assert.True(eval.OutperformsBaseline);
        Assert.Equal(eval.TestingRecords, eval.ConfusionMatrix.Matrix.SelectMany(row => row).Sum());
        Assert.Equal(3, eval.ClassMetrics.Count);
        Assert.Equal(2, eval.GroupErrors.Count); // Female & Male groups evaluated
    }

    [Fact]
    public void LinearRegressionForecaster_ComputesExactOlsBaselineRollingAndFlagsNegativeOrShortCoverage()
    {
        // 1. Exact linear pattern: y(t) = 10 + 5*t across 12 months => OLS Intercept=10, Slope=5, R2=1.0, MAE=0
        var history12 = Enumerable.Range(1, 12).Select(t => new MonthlyDemandObservation(
            2025, t, new DateTime(2025, t, 1).ToString("MMM yyyy"),
            UniqueClientsServed: 10 + 5 * t,
            TotalIntakeVisits: 12 + 6 * t,
            ServiceRequests: 10 + 5 * t,
            AssistanceTransactions: 5 + t,
            IsCurrentIncompleteMonth: false,
            IsMissingGapMonth: false)).ToList();

        var okEval = LinearRegressionForecaster.EvaluateAndForecast(
            history12, MonthlyDemandMetric.UniqueClientsServed, requestedHorizonMonths: 6,
            "Deterministic 12-Month Series", "DemonstrationOnly", new DateTime(2025, 12, 31));

        Assert.True(okEval.ForecastHorizonEnabled);
        Assert.Equal(6, okEval.SupportedMaxHorizonMonths);
        Assert.Equal(10.0, okEval.Intercept, 3);
        Assert.Equal(5.0, okEval.Slope, 3);
        Assert.Equal(1.0, okEval.R2);
        Assert.Equal(0.0, okEval.ModelMae);
        Assert.True(okEval.OutperformsBaseline);
        Assert.Equal(9, okEval.RollingFoldCount);
        Assert.Equal(0.0, okEval.RollingModelMae);
        Assert.Equal(12 + 6, okEval.Points.Count);
        Assert.Equal(75.0, okEval.Points[12].DisplayPrediction); // t=13 => 10 + 5*13 = 75

        // 2. Downward trend yielding negative future estimate -> RawLinearPrediction must be preserved & flagged
        var downward6 = Enumerable.Range(1, 6).Select(t => new MonthlyDemandObservation(
            2025, t, new DateTime(2025, t, 1).ToString("MMM yyyy"),
            UniqueClientsServed: Math.Max(0, 28 - 6 * t),
            TotalIntakeVisits: 10, ServiceRequests: 10, AssistanceTransactions: 0,
            IsCurrentIncompleteMonth: false, IsMissingGapMonth: false)).ToList();

        var negEval = LinearRegressionForecaster.EvaluateAndForecast(
            downward6, MonthlyDemandMetric.UniqueClientsServed, requestedHorizonMonths: 3,
            "Downward Test", "DemonstrationOnly", new DateTime(2025, 7, 1));

        Assert.True(negEval.ForecastHorizonEnabled);
        var negForecast = negEval.Points.Last(p => p.IsForecast);
        Assert.True(negForecast.HasNegativeRawEstimate);
        Assert.True(negForecast.RawLinearPrediction < 0);
        Assert.Equal(0.0, negForecast.DisplayPrediction);
        Assert.False(string.IsNullOrWhiteSpace(negForecast.FlagReason));

        // 3. Horizon gating: 5 months allows +1 mo, disables +3 mo and +6 mo cleanly
        var short5 = history12.Take(5).ToList();
        var blockedHorizon = LinearRegressionForecaster.EvaluateAndForecast(
            short5, MonthlyDemandMetric.UniqueClientsServed, requestedHorizonMonths: 3,
            "Short 5-Month Series", "DemonstrationOnly", new DateTime(2025, 6, 1));
        Assert.False(blockedHorizon.ForecastHorizonEnabled);
        Assert.Equal(1, blockedHorizon.SupportedMaxHorizonMonths);
        Assert.DoesNotContain(blockedHorizon.Points, p => p.IsForecast);

        // 4. Zero-variance test split -> R2 must be null (undefined), never NaN/Infinity
        var flat8 = Enumerable.Range(1, 8).Select(t => new MonthlyDemandObservation(
            2025, t, new DateTime(2025, t, 1).ToString("MMM yyyy"),
            UniqueClientsServed: 20, TotalIntakeVisits: 20, ServiceRequests: 20, AssistanceTransactions: 5,
            IsCurrentIncompleteMonth: false, IsMissingGapMonth: false)).ToList();
        var flatEval = LinearRegressionForecaster.EvaluateAndForecast(
            flat8, MonthlyDemandMetric.UniqueClientsServed, requestedHorizonMonths: 1,
            "Zero-Variance Series", "DemonstrationOnly");
        Assert.Null(flatEval.R2);
        Assert.False(flatEval.IsR2Defined);
    }

    [Fact]
    public async Task ExternalCsvBenchmark_HandlesMissingFileAndValidCsvIsolationWithRealEvaluation()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginAdminAsync();
        var analytics = host.Get<PredictiveAnalyticsService>();

        // 1. Missing CSV handled cleanly without crashing
        var missingRes = await analytics.RunExternalBenchmarkAsync(new ExternalBenchmarkRequest
        {
            DatasetTitle = "Support Ticket Priority 50K",
            CsvFilePath = Path.Combine(Path.GetTempPath(), $"does-not-exist-{Guid.NewGuid():N}.csv"),
            TargetColumn = "Priority"
        });
        Assert.True(missingRes.Success);
        Assert.False(missingRes.Value!.DatasetAvailable);
        Assert.Null(missingRes.Value.Evaluation);

        // 2. Valid isolated external CSV benchmark (with quoted values, missing fields, and duplicate row)
        var csv = """
            TicketId,Channel,SeverityScore,WaitMinutes,Category,Priority
            1,"Email, Support",9,120,Billing,High
            2,Chat,8,95,Technical,High
            3,Phone,2,10,General,Low
            4,Email,5,45,Billing,Medium
            5,Chat,9,110,Technical,High
            6,Phone,1,5,General,Low
            7,Email,4,,Billing,Medium
            8,Chat,8,85,Technical,High
            9,Phone,2,12,General,Low
            10,Email,5,50,Billing,Medium
            11,Chat,9,130,Technical,High
            12,Phone,1,8,General,Low
            13,Email,5,40,Billing,Medium
            14,Chat,8,90,Technical,High
            15,Phone,2,15,General,Low
            15,Phone,2,15,General,Low
            """;

        await using var dbBefore = await host.DbFactory.CreateDbContextAsync();
        var clientCountBefore = await dbBefore.Clients.CountAsync();

        var okRes = await analytics.RunExternalBenchmarkAsync(new ExternalBenchmarkRequest
        {
            DatasetTitle = "Synthetic Support Ticket Benchmark",
            SourceName = "Authorized Benchmark CSV",
            License = "CC-BY-4.0",
            TargetColumn = "Priority",
            AllowedFeatureColumns = new List<string> { "Channel", "SeverityScore", "WaitMinutes", "Category" }
        }, inlineCsvOverride: csv);

        Assert.True(okRes.Success, okRes.Message);
        var bench = okRes.Value!;
        Assert.True(bench.DatasetAvailable);
        Assert.NotNull(bench.Evaluation);
        Assert.Equal(ModelValidationStatuses.BenchmarkOnly, bench.Evaluation!.ValidationStatus);
        Assert.Equal(15, bench.Metadata.TotalRowsParsed); // exact duplicate row #15 removed
        Assert.Equal(1, bench.Metadata.DuplicateRowsDetected);
        Assert.Equal(1, bench.Metadata.MissingCountsByColumn["WaitMinutes"]);

        // Operational UNA clients table strictly untouched
        await using var dbAfter = await host.DbFactory.CreateDbContextAsync();
        Assert.Equal(clientCountBefore, await dbAfter.Clients.CountAsync());
    }

    [Fact]
    public async Task ArtifactStorage_SupportsOfflineInferenceWithoutRetraining_AndRejectsMissingOrIncompatibleSchemas()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginAdminAsync();
        var analytics = host.Get<PredictiveAnalyticsService>();

        var evalRes = await analytics.EvaluateLabeledObservationsAsync(
            BuildDeterministicClassificationObservations(),
            targetVariable: nameof(ClassificationTarget.CasePriority),
            datasetSource: "Deterministic Demo Dataset",
            validationStatus: ModelValidationStatuses.DemonstrationOnly,
            modelKey: "rf-artifact-test",
            modelName: "Offline Inference Verification Model",
            seed: 2025, numTrees: 12, maxDepth: 6);
        Assert.True(evalRes.Success, evalRes.Message);

        string savedId;
        string savedPath;
        DateTime savedTrainedAt;
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            var art = await db.MlModelArtifacts.OrderByDescending(a => a.Id).FirstAsync();
            savedId = art.Id;
            savedPath = art.ArtifactFilePath;
            savedTrainedAt = art.TrainedAtUtc;
        }

        // 1. Offline inference uses persisted model directly (no retraining occurred)
        var sampleObs = new SanitizedCaseObservation
        {
            GroupKeyClientId = "C09001",
            Sector = Lists.Sectors[0],
            Age = 35,
            MonthlyIncome = 0m,
            CombinedFamilyIncome = 0m,
            Program = "AICS",
            ServiceLocation = "Onsite",
            ModeOfVisit = "Walk-in",
            HadRecentCrisis = true,
            TransactionMonth = 5,
            IncomeLevelBucket = "Zero"
        };
        var infRes = await analytics.InferWithSavedArtifactAsync(savedId, sampleObs);
        Assert.True(infRes.Success, infRes.Message);
        Assert.True(infRes.Value.IsDemonstration);
        Assert.Equal(3, infRes.Value.Probabilities.Count);

        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            Assert.Equal(1, await db.MlModelArtifacts.CountAsync(a => a.ModelKey == "rf-artifact-test"));
            var art = await db.MlModelArtifacts.SingleAsync(a => a.Id == savedId);
            Assert.Equal(savedTrainedAt, art.TrainedAtUtc);
        }

        // 2. Delete disk artifact file -> graceful failure, no silent stale prediction
        if (!string.IsNullOrWhiteSpace(savedPath) && File.Exists(savedPath))
        {
            File.Delete(savedPath);
            var missingInf = await analytics.InferWithSavedArtifactAsync(savedId, sampleObs);
            Assert.False(missingInf.Success);
            Assert.Contains("missing", missingInf.Message, StringComparison.OrdinalIgnoreCase);
        }

        // 3. Incompatible feature schema rejected cleanly
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            var art = await db.MlModelArtifacts.SingleAsync(a => a.Id == savedId);
            art.FeatureSchemaVersion = "una-ml-v0-incompatible";
            art.ArtifactFilePath = "";
            await db.SaveChangesAsync();
        }
        var incompatInf = await analytics.InferWithSavedArtifactAsync(savedId, sampleObs);
        Assert.False(incompatInf.Success);
        Assert.Contains("Incompatible feature schema", incompatInf.Message, StringComparison.OrdinalIgnoreCase);

        var actFail = await analytics.ActivateArtifactAsync(savedId);
        Assert.False(actFail.Success);
    }

    [Fact]
    public async Task RuleRecommendationsAndSecurity_RespectThresholdsRoleGatingPiiMaskingAndZeroAutoActions()
    {
        await using var host = await TestHost.CreateAsync();

        // 1. Focal Person MUST be forbidden from administrative analytics & training endpoints
        await host.LoginRosaAsync();
        var focalBundle = await host.Get<PredictiveAnalyticsService>().LoadDashboardBundleAsync();
        Assert.False(focalBundle.Success);
        Assert.Equal(ErrorCode.Forbidden, focalBundle.Code);

        var focalTrain = await host.Get<PredictiveAnalyticsService>()
            .TrainAndEvaluateRandomForestAsync(ClassificationTarget.AssistanceCategory);
        Assert.False(focalTrain.Success);
        Assert.Equal(ErrorCode.Forbidden, focalTrain.Code);

        var focalForecast = await host.Get<PredictiveAnalyticsService>()
            .TrainAndSaveForecastModelAsync(MonthlyDemandMetric.UniqueClientsServed, 1);
        Assert.False(focalForecast.Success);
        Assert.Equal(ErrorCode.Forbidden, focalForecast.Code);

        // 2. Administrator loads DecisionSupport + Predictive bundle and verifies advisory rules & zero PII / zero mutations
        await host.LoginAdminAsync();
        await using (var dbBefore = await host.DbFactory.CreateDbContextAsync())
        {
            var statusesBefore = await dbBefore.Clients.AsNoTracking().Select(c => new { c.Id, c.Status, c.AssignedFocalPersonId }).ToListAsync();

            var analytics = host.Get<PredictiveAnalyticsService>();
            analytics.Thresholds.HighWorkloadActiveCasesThreshold = 5;
            var bundleRes = await analytics.LoadDashboardBundleAsync(MonthlyDemandMetric.UniqueClientsServed, 1);
            Assert.True(bundleRes.Success, bundleRes.Message);

            var bundle = bundleRes.Value!;
            Assert.NotEmpty(bundle.Recommendations);
            Assert.Contains(bundle.Recommendations, r => r.TriggeredRule.StartsWith("RULE-WL-01", StringComparison.Ordinal));
            Assert.All(bundle.Recommendations, r =>
            {
                Assert.False(string.IsNullOrWhiteSpace(r.RuleVersion));
                Assert.False(string.IsNullOrWhiteSpace(r.TriggeredRule));
                Assert.Contains("Advisory", r.SuggestedOperationalAction, StringComparison.OrdinalIgnoreCase);
            });

            // Forecast and Demo RF training leave all operational client statuses and assignments untouched
            await analytics.TrainAndEvaluateRandomForestAsync(ClassificationTarget.AssistanceCategory);
            await analytics.TrainAndSaveForecastModelAsync(MonthlyDemandMetric.UniqueClientsServed, 1);

            await using var dbAfter = await host.DbFactory.CreateDbContextAsync();
            var statusesAfter = await dbAfter.Clients.AsNoTracking().Select(c => new { c.Id, c.Status, c.AssignedFocalPersonId }).ToListAsync();
            Assert.Equal(statusesBefore, statusesAfter);

            // Audit trail & MlModelArtifacts contain ZERO unmasked seeded client names (e.g. "Soledad Martinez")
            var mlLogs = await dbAfter.AuditEntries.AsNoTracking()
                .Where(a => a.Action == AuditActions.ModelTrained || a.Action == AuditActions.ForecastGenerated)
                .ToListAsync();
            Assert.NotEmpty(mlLogs);
            Assert.DoesNotContain(mlLogs, l => l.Description.Contains("Soledad Martinez", StringComparison.OrdinalIgnoreCase));

            var artifacts = await dbAfter.MlModelArtifacts.AsNoTracking().ToListAsync();
            Assert.DoesNotContain(artifacts, a => a.SerializedPayloadJson.Contains("Soledad", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public async Task ModelValidationStatuses_Fictional12PlusMonths_StaysDemonstrationOnly_DetectsOutdatedHistory_AndBlocksDemoPromotion()
    {
        await using var host = await TestHost.CreateAsync();
        await host.LoginAdminAsync();

        // Add synthetic records spanning 14 months back so historical count >= 12 months while origin stays UnaDemonstration
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            var rosa = await db.Users.FirstAsync(u => u.Email == DatabaseSeeder.RosaEmail);
            for (var m = 1; m <= 5; m++)
            {
                var reg = new DateTime(2024, m, 15);
                db.Clients.Add(new Client
                {
                    Pcn = $"0991-0000-000{m}-0001",
                    FirstName = $"Proto{m}",
                    MiddleName = "R",
                    LastName = $"Case{m}",
                    FullName = $"Proto{m} R Case{m}",
                    Age = 35,
                    Sex = "Female",
                    CivilStatus = "Single",
                    Address = "Matina Crossing, Davao City, Davao del Sur, Region XI",
                    ContactNumber = "09171234567",
                    Sector = Lists.Sectors[0],
                    Concern = "Medical assistance",
                    RegisteredDate = reg,
                    AssignedFocalPersonId = rosa.Id,
                    Status = CaseStatus.InProgress,
                    CreatedAt = reg
                });
            }
            await db.SaveChangesAsync();
        }

        // Advance FakeClock 4 months past last seeded Sep 2025 activity (to Jan 2026) -> outdated warning expected
        host.Clock.UtcNow = new DateTime(2026, 1, 15, 9, 0, 0, DateTimeKind.Utc);
        var analytics = host.Get<PredictiveAnalyticsService>();
        var bundleRes = await analytics.LoadDashboardBundleAsync(MonthlyDemandMetric.UniqueClientsServed, 3);
        Assert.True(bundleRes.Success, bundleRes.Message);

        var bundle = bundleRes.Value!;
        Assert.True(bundle.Forecast!.TotalHistoricalMonths >= 12);
        // CRITICAL: Coverage >= 12 months on fictional demo dataset MUST remain Demonstration Only, NEVER Operationally Validated
        Assert.Equal(ModelValidationStatuses.DemonstrationOnly, bundle.Forecast.ValidationStatus);
        Assert.False(bundle.Readiness.IsOperationalForecastingReady);
        Assert.True(bundle.Forecast.IsHistoricalDataOutdated);
        Assert.True(bundle.Forecast.MonthsBehindCurrentDate >= 3);
        Assert.False(string.IsNullOrWhiteSpace(bundle.Forecast.OutdatedDataNotice));

        // Saving forecast artifact and attempting operational promotion MUST remain Demonstration Only / rejected
        var savedFc = await analytics.TrainAndSaveForecastModelAsync(MonthlyDemandMetric.UniqueClientsServed, 3);
        Assert.True(savedFc.Success, savedFc.Message);
        Assert.Equal(ModelValidationStatuses.DemonstrationOnly, savedFc.Value!.ValidationStatus);

        string fcId;
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            fcId = await db.MlModelArtifacts.OrderByDescending(a => a.Id).Select(a => a.Id).FirstAsync();
        }

        var promoteDemo = await analytics.ApproveOperationalValidationAsync(fcId, "Attempted approval of fictional dataset");
        Assert.False(promoteDemo.Success);
        Assert.Equal(ErrorCode.InvalidState, promoteDemo.Code);
    }

    [Fact]
    public async Task ConsolidatedDashboards_EnforceRoleScopingMaskingAndWorkloadOwnershipDistinction()
    {
        await using var host = await TestHost.CreateAsync();

        // 1. Admin Dashboard includes transferred Workload, ServiceHoursBySector, Referral trends, Demographics, and Masked Transactions
        await host.LoginAdminAsync();
        var adminDashRes = await host.Dashboards.GetAdminAsync();
        Assert.True(adminDashRes.Success, adminDashRes.Message);
        var ad = adminDashRes.Value!;

        Assert.True(ad.TotalClients >= 90);
        Assert.Equal(ad.TotalClients, ad.ActiveCases + ad.CompletedCases);
        Assert.NotEmpty(ad.Workload);
        Assert.NotEmpty(ad.ServiceHoursBySector.Labels);
        Assert.NotEmpty(ad.ConcernDistribution.Labels);
        Assert.NotEmpty(ad.SexDistribution.Labels);
        Assert.NotEmpty(ad.MonthlyCaseVolume.Labels);
        Assert.NotEmpty(ad.MonthlyReferralVolume.Labels);
        Assert.NotEmpty(ad.ReportedClientsByPeriod.Labels);
        Assert.NotEmpty(ad.QuarterlyReportedClients.Labels);
        Assert.NotEmpty(ad.RecentTransactions);
        Assert.All(ad.RecentTransactions, tx => Assert.Contains("•", tx.MaskedClientName));
        Assert.All(ad.RecentClients, cl => Assert.Contains("•", cl.MaskedName));
        Assert.DoesNotContain(ad.RecentTransactions, tx => tx.MaskedClientName.Contains("Soledad Martinez", StringComparison.OrdinalIgnoreCase));

        // 2. Focal Person Dashboard clearly separates Directly Assigned vs Additional Permitted Sector records with no unauthorized leaks
        await host.LoginRosaAsync();
        var focalDashRes = await host.Dashboards.GetFocalAsync();
        Assert.True(focalDashRes.Success, focalDashRes.Message);
        var fd = focalDashRes.Value!;

        Assert.Equal(fd.TotalClients, fd.DirectlyAssignedClients + fd.AdditionalSectorClients);
        Assert.True(fd.DirectlyAssignedClients > 0);
        Assert.True(fd.AdditionalSectorClients > 0);
        Assert.Equal(fd.ConfirmedCases + fd.ClosedCases, fd.CompletedCases);
        Assert.True(fd.SubmittedIntakes >= 0);
        Assert.True(fd.ReviewedIntakes >= 0);
        Assert.NotEmpty(fd.UpcomingFollowUps);
        Assert.NotEmpty(fd.RecentTransactions);

        var focalAllowedList = await host.Clients.ListAsync(new ClientQuery { PageSize = 500 });
        var allowedIds = focalAllowedList.Value!.Items.Select(i => i.Id).ToHashSet();
        Assert.All(fd.UpcomingFollowUps, fu => Assert.Contains(fu.ClientId, allowedIds));
        Assert.All(fd.RecentTransactions, tx => Assert.Contains(tx.ClientId, allowedIds));
    }
}
