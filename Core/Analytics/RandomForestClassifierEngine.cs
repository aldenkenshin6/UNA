namespace UNAFinal.Core.Analytics;

/// <summary>
/// Pure deterministic CART Gini-impurity Random Forest classifier and Majority Classifier baseline (Phases 5D &amp; 5E).
/// Computes real confusion matrices, per-class precision/recall/F1, macro-F1, and group error summaries.
/// </summary>
public static class RandomForestClassifierEngine
{
    public sealed record TrainOptions(int NumTrees = 25, int MaxDepth = 8, int MinSamplesSplit = 4, int Seed = 2025);

    public static List<DecisionTreeNode> Train(
        double[][] xTrain,
        int[] yTrain,
        int numClasses,
        TrainOptions options)
    {
        if (xTrain.Length == 0 || xTrain.Length != yTrain.Length || numClasses <= 0)
            throw new ArgumentException("Training dataset cannot be empty.");

        var numFeatures = xTrain[0].Length;
        var maxFeatures = Math.Max(1, (int)Math.Round(Math.Sqrt(numFeatures)));
        var masterRng = new Random(options.Seed);
        var trees = new List<DecisionTreeNode>(options.NumTrees);

        for (var t = 0; t < options.NumTrees; t++)
        {
            var treeRng = new Random(masterRng.Next());
            var bootstrapIdx = new int[xTrain.Length];
            for (var i = 0; i < xTrain.Length; i++)
                bootstrapIdx[i] = treeRng.Next(xTrain.Length);

            var root = BuildNode(xTrain, yTrain, bootstrapIdx, numClasses, numFeatures, maxFeatures, depth: 0, options, treeRng);
            trees.Add(root);
        }

        return trees;
    }

    public static int PredictSingle(IReadOnlyList<DecisionTreeNode> trees, double[] features, int numClasses)
    {
        var probs = PredictProbabilities(trees, features, numClasses);
        var bestIdx = 0;
        var bestScore = probs[0];
        for (var c = 1; c < probs.Length; c++)
        {
            if (probs[c] > bestScore)
            {
                bestScore = probs[c];
                bestIdx = c;
            }
        }
        return bestIdx;
    }

    public static double[] PredictProbabilities(IReadOnlyList<DecisionTreeNode> trees, double[] features, int numClasses)
    {
        if (trees.Count == 0)
            throw new InvalidOperationException("Random Forest model contains no decision trees.");

        var sum = new double[numClasses];
        foreach (var tree in trees)
        {
            var leafProbs = EvaluateTree(tree, features, numClasses);
            for (var c = 0; c < numClasses; c++)
                sum[c] += leafProbs[c];
        }
        for (var c = 0; c < numClasses; c++)
            sum[c] /= trees.Count;
        return sum;
    }

    public static int[] PredictAll(IReadOnlyList<DecisionTreeNode> trees, double[][] xTest, int numClasses)
    {
        var preds = new int[xTest.Length];
        for (var i = 0; i < xTest.Length; i++)
            preds[i] = PredictSingle(trees, xTest[i], numClasses);
        return preds;
    }

    public static int TrainMajorityClass(int[] yTrain, int numClasses)
    {
        var counts = new int[numClasses];
        foreach (var label in yTrain)
            if (label >= 0 && label < numClasses) counts[label]++;

        var best = 0;
        for (var c = 1; c < numClasses; c++)
            if (counts[c] > counts[best]) best = c;
        return best;
    }

    public static ClassificationEvaluation Evaluate(
        string modelName,
        string targetVariable,
        string datasetSource,
        string validationStatus,
        int seed,
        TrainOptions options,
        int[] yTrain,
        int[] yTest,
        int[] yPredRf,
        IReadOnlyList<string> classLabels,
        int uniqueTrainClients,
        int uniqueTestClients,
        bool zeroClientOverlap,
        IReadOnlyList<string>? testGroupTags = null,
        IReadOnlyList<string>? additionalLimitations = null,
        DateTime? evaluatedAtUtc = null)
    {
        var numClasses = classLabels.Count;
        var majorityClassIdx = TrainMajorityClass(yTrain, numClasses);
        var yPredBaseline = Enumerable.Repeat(majorityClassIdx, yTest.Length).ToArray();

        var (rfAcc, rfMacroF1, rfWeightedF1, rfPerClass, rfMatrix) = ComputeMetrics(yTest, yPredRf, classLabels);
        var (baseAcc, baseMacroF1, _, _, _) = ComputeMetrics(yTest, yPredBaseline, classLabels);

        var trainDist = BuildClassDistribution(yTrain, classLabels);
        var testDist = BuildClassDistribution(yTest, classLabels);

        var groupErrors = new List<GroupErrorMetric>();
        if (testGroupTags is not null && testGroupTags.Count == yTest.Length)
        {
            var grouped = Enumerable.Range(0, yTest.Length)
                .Where(i => !string.IsNullOrWhiteSpace(testGroupTags[i]))
                .GroupBy(i => testGroupTags[i])
                .OrderBy(g => g.Key);
            foreach (var g in grouped)
            {
                var idxs = g.ToList();
                var correct = idxs.Count(i => yTest[i] == yPredRf[i]);
                var acc = idxs.Count > 0 ? Math.Round(correct / (double)idxs.Count, 4) : 0.0;
                groupErrors.Add(new GroupErrorMetric(g.Key, idxs.Count, acc, Math.Round(1.0 - acc, 4)));
            }
        }

        var limitations = new List<string>();
        if (additionalLimitations is not null) limitations.AddRange(additionalLimitations);
        if (!zeroClientOverlap)
            limitations.Add("Warning: Some client IDs overlapped between train and test splits.");
        if (rfAcc <= baseAcc)
            limitations.Add($"Random Forest accuracy ({rfAcc:P1}) does not outperform Majority Classifier baseline ({baseAcc:P1}) on this dataset.");

        return new ClassificationEvaluation
        {
            ModelName = modelName,
            Algorithm = "RandomForestClassifier (CART Gini + Bootstrap Bagging)",
            TargetVariable = targetVariable,
            DatasetSource = datasetSource,
            ValidationStatus = validationStatus,
            Seed = seed,
            ParametersSummary = $"Trees={options.NumTrees}, MaxDepth={options.MaxDepth}, MinSamplesSplit={options.MinSamplesSplit}",
            TotalRecords = yTrain.Length + yTest.Length,
            TrainingRecords = yTrain.Length,
            TestingRecords = yTest.Length,
            UniqueTrainClients = uniqueTrainClients,
            UniqueTestClients = uniqueTestClients,
            ZeroClientOverlapBetweenTrainAndTest = zeroClientOverlap,
            Accuracy = rfAcc,
            MacroF1 = rfMacroF1,
            WeightedF1 = rfWeightedF1,
            MajorityBaselineClass = classLabels[majorityClassIdx],
            MajorityBaselineAccuracy = baseAcc,
            MajorityBaselineMacroF1 = baseMacroF1,
            ClassMetrics = rfPerClass,
            ClassDistributionTrain = trainDist,
            ClassDistributionTest = testDist,
            ConfusionMatrix = rfMatrix,
            GroupErrors = groupErrors,
            Limitations = limitations,
            EvaluatedAtUtc = evaluatedAtUtc ?? DateTime.UtcNow
        };
    }

    public static (double Accuracy, double MacroF1, double WeightedF1, List<ClassMetricRow> PerClass, ConfusionMatrixData Confusion) ComputeMetrics(
        int[] yTrue,
        int[] yPred,
        IReadOnlyList<string> classLabels)
    {
        var k = classLabels.Count;
        var matrix = Enumerable.Range(0, k).Select(_ => Enumerable.Repeat(0, k).ToList()).ToList();

        var valid = 0;
        var correct = 0;
        for (var i = 0; i < yTrue.Length; i++)
        {
            if (yTrue[i] < 0 || yTrue[i] >= k || yPred[i] < 0 || yPred[i] >= k) continue;
            valid++;
            matrix[yTrue[i]][yPred[i]]++;
            if (yTrue[i] == yPred[i]) correct++;
        }

        var accuracy = valid > 0 ? Math.Round(correct / (double)valid, 4) : 0.0;
        var perClass = new List<ClassMetricRow>(k);
        var macroSum = 0.0;
        var weightedSum = 0.0;
        var classesWithSupport = 0;

        for (var c = 0; c < k; c++)
        {
            var tp = matrix[c][c];
            var fn = 0;
            var fp = 0;
            for (var other = 0; other < k; other++)
            {
                if (other != c)
                {
                    fn += matrix[c][other];
                    fp += matrix[other][c];
                }
            }
            var support = tp + fn;
            var prec = tp + fp > 0 ? tp / (double)(tp + fp) : 0.0;
            var rec = support > 0 ? tp / (double)support : 0.0;
            var f1 = prec + rec > 0 ? 2 * prec * rec / (prec + rec) : 0.0;

            perClass.Add(new ClassMetricRow(
                classLabels[c],
                Math.Round(prec, 4),
                Math.Round(rec, 4),
                Math.Round(f1, 4),
                support));

            if (support > 0)
            {
                macroSum += f1;
                weightedSum += f1 * support;
                classesWithSupport++;
            }
        }

        var macroF1 = classesWithSupport > 0 ? Math.Round(macroSum / classesWithSupport, 4) : 0.0;
        var weightedF1 = valid > 0 ? Math.Round(weightedSum / valid, 4) : 0.0;

        return (accuracy, macroF1, weightedF1, perClass, new ConfusionMatrixData
        {
            Classes = classLabels.ToList(),
            Matrix = matrix
        });
    }

    private static Dictionary<string, int> BuildClassDistribution(int[] y, IReadOnlyList<string> labels)
    {
        var dict = labels.ToDictionary(l => l, _ => 0, StringComparer.Ordinal);
        foreach (var idx in y)
            if (idx >= 0 && idx < labels.Count)
                dict[labels[idx]]++;
        return dict;
    }

    private static DecisionTreeNode BuildNode(
        double[][] x,
        int[] y,
        int[] indices,
        int numClasses,
        int numFeatures,
        int maxFeatures,
        int depth,
        TrainOptions options,
        Random rng)
    {
        var counts = new int[numClasses];
        foreach (var idx in indices)
            if (y[idx] >= 0 && y[idx] < numClasses) counts[y[idx]]++;

        var probs = new double[numClasses];
        var total = indices.Length;
        var bestClass = 0;
        for (var c = 0; c < numClasses; c++)
        {
            probs[c] = total > 0 ? counts[c] / (double)total : 0.0;
            if (counts[c] > counts[bestClass]) bestClass = c;
        }

        var isPure = total > 0 && counts[bestClass] == total;
        if (isPure || depth >= options.MaxDepth || total < options.MinSamplesSplit)
        {
            return new DecisionTreeNode
            {
                PredictedClassIndex = bestClass,
                ClassProbabilities = probs
            };
        }

        // Sample candidate features without replacement
        var featurePool = Enumerable.Range(0, numFeatures).ToArray();
        for (var i = 0; i < maxFeatures && i < numFeatures; i++)
        {
            var j = i + rng.Next(numFeatures - i);
            (featurePool[i], featurePool[j]) = (featurePool[j], featurePool[i]);
        }

        var bestGini = GiniImpurity(counts, total);
        var bestFeature = -1;
        var bestThreshold = 0.0;

        for (var fi = 0; fi < Math.Min(maxFeatures, numFeatures); fi++)
        {
            var fIdx = featurePool[fi];
            var sorted = indices.OrderBy(idx => x[idx][fIdx]).ToArray();
            var leftCounts = new int[numClasses];
            var rightCounts = (int[])counts.Clone();
            var leftTotal = 0;
            var rightTotal = total;

            for (var s = 0; s < sorted.Length - 1; s++)
            {
                var rowIdx = sorted[s];
                var cls = y[rowIdx];
                if (cls >= 0 && cls < numClasses)
                {
                    leftCounts[cls]++;
                    rightCounts[cls]--;
                }
                leftTotal++;
                rightTotal--;

                var v1 = x[rowIdx][fIdx];
                var v2 = x[sorted[s + 1]][fIdx];
                if (Math.Abs(v1 - v2) < 1e-12) continue;

                var weightedGini = (leftTotal * GiniImpurity(leftCounts, leftTotal) + rightTotal * GiniImpurity(rightCounts, rightTotal)) / total;
                if (weightedGini < bestGini - 1e-10)
                {
                    bestGini = weightedGini;
                    bestFeature = fIdx;
                    bestThreshold = (v1 + v2) / 2.0;
                }
            }
        }

        if (bestFeature < 0)
        {
            return new DecisionTreeNode
            {
                PredictedClassIndex = bestClass,
                ClassProbabilities = probs
            };
        }

        var leftIdx = indices.Where(i => x[i][bestFeature] <= bestThreshold).ToArray();
        var rightIdx = indices.Where(i => x[i][bestFeature] > bestThreshold).ToArray();
        if (leftIdx.Length == 0 || rightIdx.Length == 0)
        {
            return new DecisionTreeNode
            {
                PredictedClassIndex = bestClass,
                ClassProbabilities = probs
            };
        }

        return new DecisionTreeNode
        {
            FeatureIndex = bestFeature,
            Threshold = bestThreshold,
            Left = BuildNode(x, y, leftIdx, numClasses, numFeatures, maxFeatures, depth + 1, options, rng),
            Right = BuildNode(x, y, rightIdx, numClasses, numFeatures, maxFeatures, depth + 1, options, rng)
        };
    }

    private static double[] EvaluateTree(DecisionTreeNode node, double[] features, int numClasses)
    {
        var cur = node;
        while (cur.FeatureIndex is { } fIdx && cur.Left is not null && cur.Right is not null)
        {
            var val = fIdx < features.Length ? features[fIdx] : 0.0;
            cur = val <= cur.Threshold ? cur.Left : cur.Right;
        }
        return cur.ClassProbabilities ?? new double[numClasses];
    }

    private static double GiniImpurity(int[] counts, int total)
    {
        if (total <= 0) return 0.0;
        var sumSq = 0.0;
        for (var i = 0; i < counts.Length; i++)
        {
            var p = counts[i] / (double)total;
            sumSq += p * p;
        }
        return 1.0 - sumSq;
    }
}
