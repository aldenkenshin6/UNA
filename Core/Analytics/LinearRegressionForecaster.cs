namespace UNAFinal.Core.Analytics;

/// <summary>
/// Phase 5F &amp; 5G Ordinary Least Squares Linear Regression forecaster and Historical Average baseline.
/// Equation: Predicted Demand = Intercept + Slope * TimePeriod
/// Enforces chronological evaluation, rolling validation, R-squared edge guards, coverage horizon gates,
/// and flags invalid or negative raw predictions transparently.
/// </summary>
public static class LinearRegressionForecaster
{
    public static string MetricLabel(MonthlyDemandMetric metric) => metric switch
    {
        MonthlyDemandMetric.UniqueClientsServed => "Unique Clients Served / Month",
        MonthlyDemandMetric.TotalIntakeVisits => "Total Intake Visits / Month",
        MonthlyDemandMetric.ServiceRequests => "Service Requests / Month",
        MonthlyDemandMetric.AssistanceTransactions => "Assistance Transactions / Month",
        _ => metric.ToString()
    };

    public static double ExtractValue(MonthlyDemandObservation obs, MonthlyDemandMetric metric) => metric switch
    {
        MonthlyDemandMetric.UniqueClientsServed => obs.UniqueClientsServed,
        MonthlyDemandMetric.TotalIntakeVisits => obs.TotalIntakeVisits,
        MonthlyDemandMetric.ServiceRequests => obs.ServiceRequests,
        MonthlyDemandMetric.AssistanceTransactions => obs.AssistanceTransactions,
        _ => obs.UniqueClientsServed
    };

    public static int SupportedMaxHorizon(int completedMonthsCount) => completedMonthsCount switch
    {
        >= 12 => 6,
        >= 6 => 3,
        >= 3 => 1,
        _ => 0
    };

    public static (double Intercept, double Slope) FitOls(IReadOnlyList<double> t, IReadOnlyList<double> y)
    {
        if (t.Count == 0 || t.Count != y.Count)
            throw new ArgumentException("Time and target arrays must have identical non-zero length.");
        if (t.Count == 1)
            return (y[0], 0.0);

        var meanT = t.Average();
        var meanY = y.Average();
        var sxx = 0.0;
        var sxy = 0.0;
        for (var i = 0; i < t.Count; i++)
        {
            var dt = t[i] - meanT;
            sxx += dt * dt;
            sxy += dt * (y[i] - meanY);
        }

        if (Math.Abs(sxx) < 1e-12)
            return (meanY, 0.0);

        var slope = sxy / sxx;
        var intercept = meanY - slope * meanT;
        return (intercept, slope);
    }

    public static (double Mae, double Rmse, double? R2) EvaluateMetrics(IReadOnlyList<double> actual, IReadOnlyList<double> predicted)
    {
        if (actual.Count == 0 || actual.Count != predicted.Count)
            return (0.0, 0.0, null);

        var absErrSum = 0.0;
        var sqErrSum = 0.0;
        var meanActual = actual.Average();
        var ssTot = 0.0;

        for (var i = 0; i < actual.Count; i++)
        {
            var err = actual[i] - predicted[i];
            absErrSum += Math.Abs(err);
            sqErrSum += err * err;
            var diff = actual[i] - meanActual;
            ssTot += diff * diff;
        }

        var mae = Math.Round(absErrSum / actual.Count, 4);
        var rmse = Math.Round(Math.Sqrt(sqErrSum / actual.Count), 4);
        // R-squared is mathematically undefined when SS_tot == 0 (all test observations constant)
        double? r2 = ssTot > 1e-12 ? Math.Round(1.0 - (sqErrSum / ssTot), 4) : null;
        return (mae, rmse, r2);
    }

    public static RegressionEvaluation EvaluateAndForecast(
        IReadOnlyList<MonthlyDemandObservation> history,
        MonthlyDemandMetric metric,
        int requestedHorizonMonths,
        string datasetSource,
        string validationStatus,
        DateTime? evaluatedAtUtc = null,
        DateTime? referenceToday = null,
        int missingGapMonthsCount = 0)
    {
        var completed = history.Where(h => !h.IsCurrentIncompleteMonth && !h.IsMissingGapMonth).ToList();
        var totalCompleted = completed.Count;
        var gapMonths = Math.Max(missingGapMonthsCount, history.Count(h => h.IsMissingGapMonth && !h.IsCurrentIncompleteMonth));
        var maxHorizon = SupportedMaxHorizon(totalCompleted);
        var horizonEnabled = requestedHorizonMonths > 0 && requestedHorizonMonths <= maxHorizon;
        var metricLabel = MetricLabel(metric);

        var coverageRange = completed.Count > 0 ? $"{completed[0].PeriodLabel} – {completed[^1].PeriodLabel}" : "None";
        var monthsBehind = 0;
        var isOutdated = false;
        var outdatedNotice = "";
        if (completed.Count > 0 && referenceToday is { } today)
        {
            var curMonthStart = new DateTime(today.Year, today.Month, 1);
            var lastCompletedStart = new DateTime(completed[^1].Year, completed[^1].Month, 1);
            monthsBehind = Math.Max(0, (curMonthStart.Year - lastCompletedStart.Year) * 12 + curMonthStart.Month - lastCompletedStart.Month);
            isOutdated = monthsBehind >= 2;
            if (isOutdated)
                outdatedNotice = $"Historical coverage ends at {completed[^1].PeriodLabel} ({monthsBehind} month(s) behind {today:MMM yyyy}).";
        }
        if (gapMonths > 0)
            outdatedNotice = string.IsNullOrWhiteSpace(outdatedNotice)
                ? $"Contains {gapMonths} missing gap month(s) with no recorded activity."
                : $"{outdatedNotice} Contains {gapMonths} missing gap month(s).";

        if (totalCompleted < 3)
        {
            return new RegressionEvaluation
            {
                Metric = metric,
                MetricLabel = metricLabel,
                DatasetSource = datasetSource,
                ValidationStatus = ModelValidationStatuses.InsufficientData,
                TotalHistoricalMonths = totalCompleted,
                HistoricalCoverageRange = coverageRange,
                MissingGapMonthsCount = gapMonths,
                IsHistoricalDataOutdated = isOutdated,
                MonthsBehindCurrentDate = monthsBehind,
                OutdatedDataNotice = outdatedNotice,
                RequestedHorizonMonths = requestedHorizonMonths,
                SupportedMaxHorizonMonths = maxHorizon,
                ForecastHorizonEnabled = false,
                HorizonStatusMessage = $"Insufficient historical coverage ({totalCompleted} completed months; minimum 3 required for 1-month forecasting).",
                Limitations = new List<string>
                {
                    AnalyticsConstants.InsufficientValidatedDataMessage,
                    "Fewer than 3 chronological historical months are available for Linear Regression evaluation."
                },
                EvaluatedAtUtc = evaluatedAtUtc ?? DateTime.UtcNow
            };
        }

        // Chronological split (NEVER shuffled randomly): earlier ~75% train, later ~25% test
        var trainCount = Math.Clamp((int)Math.Floor(totalCompleted * 0.75), 2, totalCompleted - 1);
        var testCount = totalCompleted - trainCount;

        var tAll = Enumerable.Range(1, totalCompleted).Select(i => (double)i).ToArray();
        var yAll = completed.Select(o => ExtractValue(o, metric)).ToArray();

        var tTrain = tAll.Take(trainCount).ToArray();
        var yTrain = yAll.Take(trainCount).ToArray();
        var tTest = tAll.Skip(trainCount).ToArray();
        var yTest = yAll.Skip(trainCount).ToArray();

        var (trainIntercept, trainSlope) = FitOls(tTrain, yTrain);
        var baselineMean = yTrain.Average();

        var yPredTest = tTest.Select(t => trainIntercept + trainSlope * t).ToArray();
        var yBaseTest = Enumerable.Repeat(baselineMean, testCount).ToArray();

        var (modelMae, modelRmse, modelR2) = EvaluateMetrics(yTest, yPredTest);
        var (baseMae, baseRmse, _) = EvaluateMetrics(yTest, yBaseTest);

        // Expanding-window rolling one-step-ahead forecast evaluation when >= 5 months exist
        int rollingFolds = 0;
        double? rollingModelMae = null;
        double? rollingBaseMae = null;
        if (totalCompleted >= 5)
        {
            var rModelErr = new List<double>();
            var rBaseErr = new List<double>();
            for (var k = 3; k < totalCompleted; k++)
            {
                var (ri, rs) = FitOls(tAll.Take(k).ToArray(), yAll.Take(k).ToArray());
                var rPred = ri + rs * tAll[k];
                var rBase = yAll.Take(k).Average();
                rModelErr.Add(Math.Abs(yAll[k] - rPred));
                rBaseErr.Add(Math.Abs(yAll[k] - rBase));
                rollingFolds++;
            }
            if (rollingFolds > 0)
            {
                rollingModelMae = Math.Round(rModelErr.Average(), 4);
                rollingBaseMae = Math.Round(rBaseErr.Average(), 4);
            }
        }

        // Fit model over complete observed history for future projection ONLY when horizon is supported
        var (fullIntercept, fullSlope) = FitOls(tAll, yAll);
        var fullBaseline = Math.Round(yAll.Average(), 2);

        var points = new List<ForecastPoint>(totalCompleted + (horizonEnabled ? requestedHorizonMonths : 0));
        for (var i = 0; i < totalCompleted; i++)
        {
            var obs = completed[i];
            var raw = Math.Round(fullIntercept + fullSlope * tAll[i], 2);
            var neg = raw < 0;
            points.Add(new ForecastPoint(
                obs.PeriodLabel,
                i + 1,
                yAll[i],
                Math.Round(baselineMean, 2),
                raw,
                Math.Max(0.0, raw),
                IsForecast: false,
                HasNegativeRawEstimate: neg,
                FlagReason: neg ? "Linear fit produced a negative raw estimate (flagged)." : null));
        }

        var limitations = new List<string>();
        if (!horizonEnabled)
        {
            limitations.Add($"Requested horizon (+{requestedHorizonMonths} mo) exceeds supported coverage for {totalCompleted} completed month(s); max enabled horizon is {maxHorizon} month(s).");
        }
        else
        {
            var lastMonth = new DateTime(completed[^1].Year, completed[^1].Month, 1);
            for (var h = 1; h <= requestedHorizonMonths; h++)
            {
                var futureDate = lastMonth.AddMonths(h);
                var futureT = totalCompleted + h;
                var raw = Math.Round(fullIntercept + fullSlope * futureT, 2);
                var neg = raw < 0;
                points.Add(new ForecastPoint(
                    futureDate.ToString("MMM yyyy"),
                    futureT,
                    ActualValue: null,
                    HistoricalBaselineValue: fullBaseline,
                    RawLinearPrediction: raw,
                    DisplayPrediction: Math.Max(0.0, raw),
                    IsForecast: true,
                    HasNegativeRawEstimate: neg,
                    FlagReason: neg ? "Linear extrapolation went below zero; raw value preserved and clamped only for volume display." : null));
            }
        }

        if (modelR2 is null)
            limitations.Add("Test-period R-squared is undefined because held-out monthly actual values have zero variance.");
        if (modelMae >= baseMae)
            limitations.Add($"Linear Regression MAE ({modelMae:0.##}) did not improve over the Historical Average baseline ({baseMae:0.##}) on the held-out chronological split.");
        if (totalCompleted < 12)
            limitations.Add($"Sample covers {totalCompleted} completed month(s); multi-year seasonality is not yet captured.");
        if (!string.IsNullOrWhiteSpace(outdatedNotice))
            limitations.Add(outdatedNotice);

        var horizonMsg = horizonEnabled
            ? $"Forecast horizon enabled (+{requestedHorizonMonths} mo) using {coverageRange} ({totalCompleted} completed month(s))."
            : $"Forecast horizon (+{requestedHorizonMonths} mo) disabled: requires {(requestedHorizonMonths <= 3 ? 6 : 12)} completed historical months (currently {totalCompleted}).";

        return new RegressionEvaluation
        {
            Metric = metric,
            MetricLabel = metricLabel,
            DatasetSource = datasetSource,
            ValidationStatus = validationStatus,
            Intercept = Math.Round(fullIntercept, 4),
            Slope = Math.Round(fullSlope, 4),
            R2 = modelR2,
            TotalHistoricalMonths = totalCompleted,
            HistoricalCoverageRange = coverageRange,
            MissingGapMonthsCount = gapMonths,
            IsHistoricalDataOutdated = isOutdated,
            MonthsBehindCurrentDate = monthsBehind,
            OutdatedDataNotice = outdatedNotice,
            TrainObservations = trainCount,
            TestObservations = testCount,
            ModelMae = modelMae,
            ModelRmse = modelRmse,
            BaselineMean = Math.Round(baselineMean, 2),
            BaselineMae = baseMae,
            BaselineRmse = baseRmse,
            RollingFoldCount = rollingFolds,
            RollingModelMae = rollingModelMae,
            RollingBaselineMae = rollingBaseMae,
            RequestedHorizonMonths = requestedHorizonMonths,
            SupportedMaxHorizonMonths = maxHorizon,
            ForecastHorizonEnabled = horizonEnabled,
            HorizonStatusMessage = horizonMsg,
            Points = points,
            Limitations = limitations,
            EvaluatedAtUtc = evaluatedAtUtc ?? DateTime.UtcNow
        };
    }
}
