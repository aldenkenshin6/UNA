using System.Globalization;

namespace UNAFinal.Core.Analytics;

public sealed record EncodedDataset(
    double[][] X,
    int[] Y,
    List<string> ClassLabels,
    List<string> FeatureNames,
    IReadOnlyList<string> GroupTags,
    int DuplicateFeatureRowsCount);

public sealed record GroupedSplitResult(
    List<SanitizedCaseObservation> Train,
    List<SanitizedCaseObservation> Test,
    int UniqueTrainClients,
    int UniqueTestClients,
    bool ZeroClientOverlap);

/// <summary>
/// Phase 5C preprocessing pipeline:
/// - Client-grouped train/test split preventing multi-visit leakage.
/// - Fits all encoders, vocabularies, and missing-value medians strictly on training observations.
/// - Preserves missing income distinctly from zero income via explicit indicator features.
/// </summary>
public static class DataPreprocessingPipeline
{
    public static GroupedSplitResult SplitByClientGroup(
        IReadOnlyList<SanitizedCaseObservation> observations,
        double trainFraction = 0.80,
        int seed = 2025)
    {
        if (observations.Count == 0)
            return new GroupedSplitResult(new(), new(), 0, 0, true);

        var clientGroups = observations
            .GroupBy(o => o.GroupKeyClientId)
            .OrderBy(g => g.Key)
            .Select(g => g.ToList())
            .ToList();

        var rng = new Random(seed);
        for (var i = clientGroups.Count - 1; i > 0; i--)
        {
            var j = rng.Next(i + 1);
            (clientGroups[i], clientGroups[j]) = (clientGroups[j], clientGroups[i]);
        }

        var trainGroupTarget = Math.Clamp((int)Math.Round(clientGroups.Count * trainFraction), 1, Math.Max(1, clientGroups.Count - 1));
        if (clientGroups.Count == 1)
            trainGroupTarget = 1;

        var train = new List<SanitizedCaseObservation>();
        var test = new List<SanitizedCaseObservation>();
        var trainClients = new HashSet<string>(StringComparer.Ordinal);
        var testClients = new HashSet<string>(StringComparer.Ordinal);

        for (var i = 0; i < clientGroups.Count; i++)
        {
            var grp = clientGroups[i];
            if (i < trainGroupTarget)
            {
                train.AddRange(grp);
                trainClients.Add(grp[0].GroupKeyClientId);
            }
            else
            {
                test.AddRange(grp);
                testClients.Add(grp[0].GroupKeyClientId);
            }
        }

        var overlap = trainClients.Overlaps(testClients);
        return new GroupedSplitResult(train, test, trainClients.Count, testClients.Count, !overlap);
    }

    public static FittedFeatureSchema FitUnaSchema(
        IReadOnlyList<SanitizedCaseObservation> trainRows,
        bool includeIntakeWorkflowInputs = true)
    {
        var ages = trainRows.Where(r => r.Age is >= 0 and <= 120).Select(r => (double)r.Age!.Value).OrderBy(x => x).ToList();
        var ageMedian = ages.Count > 0 ? Median(ages) : 35.0;

        var monthlyIncomes = trainRows.Where(r => r.MonthlyIncome is not null).Select(r => (double)r.MonthlyIncome!.Value).OrderBy(x => x).ToList();
        double? monthlyMedian = monthlyIncomes.Count > 0 ? Median(monthlyIncomes) : null;

        var combinedIncomes = trainRows.Where(r => r.CombinedFamilyIncome is not null).Select(r => (double)r.CombinedFamilyIncome!.Value).OrderBy(x => x).ToList();
        double? combinedMedian = combinedIncomes.Count > 0 ? Median(combinedIncomes) : null;

        var sectors = trainRows.Select(r => r.Sector).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToList();
        var brackets = trainRows.Select(r => r.IncomeLevelBucket).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToList();
        var programs = includeIntakeWorkflowInputs
            ? trainRows.Select(r => r.Program).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToList()
            : new List<string>();
        var locations = includeIntakeWorkflowInputs
            ? trainRows.Select(r => r.ServiceLocation).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToList()
            : new List<string>();
        var modes = includeIntakeWorkflowInputs
            ? trainRows.Select(r => r.ModeOfVisit).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToList()
            : new List<string>();

        var featureNames = new List<string>
        {
            "AgeImputed",
            "IsAgeMissing",
            "BirthdateUnknown",
            "MonthlyIncomeImputed",
            "IsMonthlyIncomeMissing",
            "IsMonthlyIncomeZero",
            "CombinedIncomeImputed",
            "IsCombinedIncomeMissing",
            "PreviousVisitCount",
            "HasSeparateBeneficiary",
            "HadRecentCrisisFlag",
            "TransactionMonth"
        };
        foreach (var s in sectors) featureNames.Add($"Sector:{s}");
        featureNames.Add("Sector:__Other");
        foreach (var b in brackets) featureNames.Add($"IncomeBucket:{b}");
        if (includeIntakeWorkflowInputs)
        {
            foreach (var p in programs) featureNames.Add($"Program:{p}");
            featureNames.Add("Program:__Other");
            foreach (var l in locations) featureNames.Add($"Location:{l}");
            featureNames.Add("Location:__Other");
            foreach (var m in modes) featureNames.Add($"Mode:{m}");
            featureNames.Add("Mode:__Other");
        }

        return new FittedFeatureSchema
        {
            SchemaVersion = AnalyticsConstants.CurrentFeatureSchemaVersion,
            IncludeIntakeWorkflowInputs = includeIntakeWorkflowInputs,
            AgeMedian = ageMedian,
            IncomeMedian = monthlyMedian,
            CombinedIncomeMedian = combinedMedian,
            SectorCategories = sectors,
            IncomeBrackets = brackets,
            ProgramCategories = programs,
            ServiceLocationCategories = locations,
            ModeCategories = modes,
            FeatureNames = featureNames
        };
    }

    public static EncodedDataset TransformUna(
        IReadOnlyList<SanitizedCaseObservation> rows,
        FittedFeatureSchema schema,
        IReadOnlyList<string> classLabels)
    {
        var classToIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < classLabels.Count; i++) classToIndex[classLabels[i]] = i;

        var x = new double[rows.Count][];
        var y = new int[rows.Count];
        var groups = new string[rows.Count];
        var seenVectors = new HashSet<string>(StringComparer.Ordinal);
        var dupCount = 0;

        for (var r = 0; r < rows.Count; r++)
        {
            var obs = rows[r];
            var vec = TransformSingleUna(obs, schema);
            x[r] = vec;
            y[r] = classToIndex.TryGetValue(obs.TargetLabel, out var ci) ? ci : -1;
            groups[r] = obs.GroupSex;

            var sig = string.Join('|', vec.Select(v => v.ToString("0.###", CultureInfo.InvariantCulture))) + $"=>{y[r]}";
            if (!seenVectors.Add(sig)) dupCount++;
        }

        return new EncodedDataset(x, y, classLabels.ToList(), schema.FeatureNames, groups, dupCount);
    }

    public static double[] TransformSingleUna(SanitizedCaseObservation obs, FittedFeatureSchema schema)
    {
        var v = new List<double>(schema.FeatureNames.Count)
        {
            obs.Age is >= 0 and <= 120 ? obs.Age.Value : schema.AgeMedian,
            obs.Age is >= 0 and <= 120 ? 0.0 : 1.0,
            obs.BirthdateUnknown ? 1.0 : 0.0,
            obs.MonthlyIncome is { } mi ? (double)mi : (schema.IncomeMedian ?? 0.0),
            obs.MonthlyIncome is null ? 1.0 : 0.0,
            obs.MonthlyIncome is { } miZero && miZero == 0m ? 1.0 : 0.0,
            obs.CombinedFamilyIncome is { } ci ? (double)ci : (schema.CombinedIncomeMedian ?? 0.0),
            obs.CombinedFamilyIncome is null ? 1.0 : 0.0,
            obs.PreviousVisitCount,
            obs.HasSeparateBeneficiary ? 1.0 : 0.0,
            obs.HadRecentCrisis == true ? 1.0 : (obs.HadRecentCrisis == false ? 0.0 : -1.0),
            obs.TransactionMonth
        };

        AppendOneHotWithOther(v, schema.SectorCategories, obs.Sector);
        foreach (var b in schema.IncomeBrackets)
            v.Add(string.Equals(obs.IncomeLevelBucket, b, StringComparison.Ordinal) ? 1.0 : 0.0);

        if (schema.IncludeIntakeWorkflowInputs)
        {
            AppendOneHotWithOther(v, schema.ProgramCategories, obs.Program);
            AppendOneHotWithOther(v, schema.ServiceLocationCategories, obs.ServiceLocation);
            AppendOneHotWithOther(v, schema.ModeCategories, obs.ModeOfVisit);
        }

        return v.ToArray();
    }

    public static GenericTabularSchema FitGenericSchema(
        IReadOnlyList<Dictionary<string, string>> trainRows,
        IReadOnlyList<string> featureColumns)
    {
        var numericCols = new List<string>();
        var categoricalCols = new List<string>();
        var medians = new Dictionary<string, double>(StringComparer.Ordinal);
        var vocabs = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var featureNames = new List<string>();

        foreach (var col in featureColumns)
        {
            var nonEmpty = trainRows.Select(r => r.TryGetValue(col, out var val) ? val.Trim() : "")
                .Where(s => s.Length > 0)
                .ToList();
            var parsedNums = new List<double>();
            var allNumeric = nonEmpty.Count > 0;
            foreach (var item in nonEmpty)
            {
                if (double.TryParse(item, NumberStyles.Any, CultureInfo.InvariantCulture, out var num))
                    parsedNums.Add(num);
                else
                {
                    allNumeric = false;
                    break;
                }
            }

            if (allNumeric)
            {
                numericCols.Add(col);
                parsedNums.Sort();
                medians[col] = Median(parsedNums);
                featureNames.Add($"{col}_Value");
                featureNames.Add($"{col}_Missing");
            }
            else
            {
                categoricalCols.Add(col);
                var topCats = nonEmpty.GroupBy(x => x, StringComparer.Ordinal)
                    .OrderByDescending(g => g.Count())
                    .ThenBy(g => g.Key, StringComparer.Ordinal)
                    .Take(25)
                    .Select(g => g.Key)
                    .ToList();
                vocabs[col] = topCats;
                foreach (var c in topCats) featureNames.Add($"{col}:{c}");
                featureNames.Add($"{col}:__OtherOrMissing");
            }
        }

        return new GenericTabularSchema
        {
            SchemaVersion = AnalyticsConstants.ExternalCsvSchemaVersion,
            NumericColumns = numericCols,
            CategoricalColumns = categoricalCols,
            NumericMedians = medians,
            CategoricalVocabularies = vocabs,
            FeatureNames = featureNames
        };
    }

    public static EncodedDataset TransformGeneric(
        IReadOnlyList<Dictionary<string, string>> rows,
        string targetColumn,
        GenericTabularSchema schema,
        IReadOnlyList<string> classLabels)
    {
        var classToIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < classLabels.Count; i++) classToIndex[classLabels[i]] = i;

        var x = new double[rows.Count][];
        var y = new int[rows.Count];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var dupCount = 0;

        for (var r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            var vec = new List<double>(schema.FeatureNames.Count);
            foreach (var col in schema.NumericColumns)
            {
                var raw = row.TryGetValue(col, out var s) ? s.Trim() : "";
                if (double.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var num))
                {
                    vec.Add(num);
                    vec.Add(0.0);
                }
                else
                {
                    vec.Add(schema.NumericMedians.GetValueOrDefault(col));
                    vec.Add(1.0);
                }
            }
            foreach (var col in schema.CategoricalColumns)
            {
                var raw = row.TryGetValue(col, out var s) ? s.Trim() : "";
                AppendOneHotWithOther(vec, schema.CategoricalVocabularies[col], raw);
            }

            var arr = vec.ToArray();
            x[r] = arr;
            var tVal = row.TryGetValue(targetColumn, out var tv) ? tv.Trim() : "";
            y[r] = classToIndex.TryGetValue(tVal, out var ci) ? ci : -1;

            var sig = string.Join('|', arr.Select(v => v.ToString("0.###", CultureInfo.InvariantCulture))) + $"=>{y[r]}";
            if (!seen.Add(sig)) dupCount++;
        }

        return new EncodedDataset(x, y, classLabels.ToList(), schema.FeatureNames, Array.Empty<string>(), dupCount);
    }

    private static void AppendOneHotWithOther(List<double> target, IReadOnlyList<string> vocab, string value)
    {
        var matched = false;
        foreach (var cat in vocab)
        {
            var isEq = string.Equals(value, cat, StringComparison.Ordinal);
            target.Add(isEq ? 1.0 : 0.0);
            if (isEq) matched = true;
        }
        target.Add(matched ? 0.0 : 1.0);
    }

    private static double Median(List<double> sorted)
    {
        if (sorted.Count == 0) return 0.0;
        var mid = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2.0;
    }
}
