using System.Text;

namespace UNAFinal.Core.Analytics;

public sealed class ExternalBenchmarkRequest
{
    public string CsvFilePath { get; init; } = "";
    public string DatasetTitle { get; init; } = "External Benchmark Dataset";
    public string SourceName { get; init; } = "Authorized Local CSV Benchmark";
    public string SourceUrl { get; init; } = "";
    public string License { get; init; } = "Unspecified";
    public string TargetColumn { get; init; } = "Priority";
    public List<string> AllowedFeatureColumns { get; init; } = new();
    public int MaxRows { get; init; } = 5000;
    public int Seed { get; init; } = 2025;
    public int NumTrees { get; init; } = 20;
    public int MaxDepth { get; init; } = 8;
}

/// <summary>
/// Phase 5H external CSV benchmark importer and evaluator.
/// Keeps external datasets strictly isolated from DSWD operational client tables and never labels benchmark outputs as social welfare predictions.
/// </summary>
public static class ExternalDatasetBenchmarkService
{
    public static ExternalBenchmarkResult EvaluateCsvFile(ExternalBenchmarkRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.CsvFilePath) || !File.Exists(request.CsvFilePath))
        {
            return new ExternalBenchmarkResult
            {
                DatasetAvailable = false,
                StatusMessage = string.IsNullOrWhiteSpace(request.CsvFilePath)
                    ? "External benchmark dataset file path not configured (optional external dataset dependency)."
                    : $"External benchmark file not found at '{request.CsvFilePath}'. Import pipeline is ready when an authorized CSV is provided.",
                Metadata = new ExternalCsvMetadata
                {
                    DatasetTitle = request.DatasetTitle,
                    SourceName = request.SourceName,
                    SourceUrl = request.SourceUrl,
                    License = request.License,
                    TargetColumn = request.TargetColumn
                }
            };
        }

        using var reader = new StreamReader(request.CsvFilePath, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return EvaluateCsvReader(reader, request);
    }

    public static ExternalBenchmarkResult EvaluateCsvContent(string csvContent, ExternalBenchmarkRequest request)
    {
        using var reader = new StringReader(csvContent ?? "");
        return EvaluateCsvReader(reader, request);
    }

    public static ExternalBenchmarkResult EvaluateCsvReader(TextReader reader, ExternalBenchmarkRequest request)
    {
        var header = ReadCsvRowInternal(reader, out var headerUnclosedQuote, out var headerNullByte);
        if (headerUnclosedQuote || headerNullByte)
        {
            return new ExternalBenchmarkResult
            {
                DatasetAvailable = false,
                StatusMessage = "Malformed CSV header detected (unclosed quotation marks or invalid characters).",
                Metadata = new ExternalCsvMetadata { DatasetTitle = request.DatasetTitle, SourceName = request.SourceName, SourceUrl = request.SourceUrl, License = request.License, TargetColumn = request.TargetColumn }
            };
        }
        if (header is null || header.Count == 0)
        {
            return new ExternalBenchmarkResult
            {
                DatasetAvailable = false,
                StatusMessage = "External CSV file has no header row.",
                Metadata = new ExternalCsvMetadata { DatasetTitle = request.DatasetTitle, SourceName = request.SourceName, SourceUrl = request.SourceUrl, License = request.License }
            };
        }

        var cleanHeaders = header.Select(h => h.Trim()).ToList();
        var targetIdx = cleanHeaders.FindIndex(h => string.Equals(h, request.TargetColumn, StringComparison.OrdinalIgnoreCase));
        if (targetIdx < 0)
        {
            return new ExternalBenchmarkResult
            {
                DatasetAvailable = false,
                StatusMessage = $"Target column '{request.TargetColumn}' was not found in CSV headers ({string.Join(", ", cleanHeaders)}).",
                Metadata = new ExternalCsvMetadata
                {
                    DatasetTitle = request.DatasetTitle,
                    SourceName = request.SourceName,
                    SourceUrl = request.SourceUrl,
                    License = request.License,
                    TargetColumn = request.TargetColumn,
                    AvailableColumns = cleanHeaders
                }
            };
        }

        var canonicalTarget = cleanHeaders[targetIdx];
        var requestedFeatures = request.AllowedFeatureColumns.Count > 0
            ? cleanHeaders.Where(h => request.AllowedFeatureColumns.Contains(h, StringComparer.OrdinalIgnoreCase)
                                   && !string.Equals(h, canonicalTarget, StringComparison.OrdinalIgnoreCase)).ToList()
            : cleanHeaders.Where(h => !string.Equals(h, canonicalTarget, StringComparison.OrdinalIgnoreCase)).ToList();

        if (requestedFeatures.Count == 0)
        {
            return new ExternalBenchmarkResult
            {
                DatasetAvailable = false,
                StatusMessage = "No valid feature columns remained after excluding target column.",
                Metadata = new ExternalCsvMetadata { DatasetTitle = request.DatasetTitle, TargetColumn = canonicalTarget, AvailableColumns = cleanHeaders }
            };
        }

        var parsedRows = new List<Dictionary<string, string>>();
        var missingCounts = cleanHeaders.ToDictionary(h => h, _ => 0, StringComparer.OrdinalIgnoreCase);
        var seenRowHashes = new HashSet<string>(StringComparer.Ordinal);
        var dupCount = 0;
        var malformedRowCount = 0;

        while (parsedRows.Count < Math.Max(10, request.MaxRows))
        {
            var rowValues = ReadCsvRowInternal(reader, out var rowUnclosedQuote, out var rowNullByte);
            if (rowUnclosedQuote || rowNullByte)
            {
                return new ExternalBenchmarkResult
                {
                    DatasetAvailable = false,
                    StatusMessage = "Malformed CSV row detected (unclosed quotation mark or invalid characters).",
                    Metadata = new ExternalCsvMetadata
                    {
                        DatasetTitle = request.DatasetTitle,
                        SourceName = request.SourceName,
                        SourceUrl = request.SourceUrl,
                        License = request.License,
                        TargetColumn = canonicalTarget,
                        AvailableColumns = cleanHeaders,
                        SelectedFeatureColumns = requestedFeatures
                    }
                };
            }
            if (rowValues is null) break;
            if (rowValues.All(string.IsNullOrWhiteSpace)) continue;
            if (rowValues.Count != cleanHeaders.Count)
            {
                malformedRowCount++;
                continue;
            }

            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var c = 0; c < cleanHeaders.Count; c++)
            {
                var val = c < rowValues.Count ? rowValues[c].Trim() : "";
                dict[cleanHeaders[c]] = val;
                if (string.IsNullOrWhiteSpace(val)) missingCounts[cleanHeaders[c]]++;
            }

            if (string.IsNullOrWhiteSpace(dict[canonicalTarget])) continue;

            var sig = string.Join('|', cleanHeaders.Select(h => dict[h]));
            if (!seenRowHashes.Add(sig))
            {
                dupCount++;
                continue;
            }
            parsedRows.Add(dict);
        }

        var metadata = new ExternalCsvMetadata
        {
            DatasetTitle = request.DatasetTitle,
            SourceName = request.SourceName,
            SourceUrl = request.SourceUrl,
            License = request.License,
            TargetColumn = canonicalTarget,
            AvailableColumns = cleanHeaders,
            SelectedFeatureColumns = requestedFeatures,
            TotalRowsParsed = parsedRows.Count,
            DuplicateRowsDetected = dupCount,
            MissingCountsByColumn = missingCounts
        };

        if (parsedRows.Count < 10)
        {
            var msg = malformedRowCount > 0 && parsedRows.Count == 0
                ? $"Malformed CSV format: {malformedRowCount} row(s) had mismatched column counts compared to {cleanHeaders.Count} header columns."
                : $"External dataset requires at least 10 non-duplicate labeled rows for train/test benchmarking (found {parsedRows.Count}; malformed rows skipped: {malformedRowCount}).";
            return new ExternalBenchmarkResult
            {
                DatasetAvailable = false,
                StatusMessage = msg,
                Metadata = metadata
            };
        }

        // Seeded deterministic split 80% train / 20% test
        var indices = Enumerable.Range(0, parsedRows.Count).ToArray();
        var rng = new Random(request.Seed);
        for (var i = indices.Length - 1; i > 0; i--)
        {
            var j = rng.Next(i + 1);
            (indices[i], indices[j]) = (indices[j], indices[i]);
        }

        var trainCount = Math.Clamp((int)Math.Round(parsedRows.Count * 0.8), 5, parsedRows.Count - 2);
        var trainRows = indices.Take(trainCount).Select(i => parsedRows[i]).ToList();
        var testRows = indices.Skip(trainCount).Select(i => parsedRows[i]).ToList();

        var classes = trainRows.Select(r => r[canonicalTarget])
            .Concat(testRows.Select(r => r[canonicalTarget]))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToList();

        if (classes.Count < 2)
        {
            return new ExternalBenchmarkResult
            {
                DatasetAvailable = true,
                StatusMessage = "Target column must contain at least 2 distinct classes.",
                Metadata = metadata
            };
        }

        var schema = DataPreprocessingPipeline.FitGenericSchema(trainRows, requestedFeatures);
        var trainEncoded = DataPreprocessingPipeline.TransformGeneric(trainRows, canonicalTarget, schema, classes);
        var testEncoded = DataPreprocessingPipeline.TransformGeneric(testRows, canonicalTarget, schema, classes);

        var rfOpts = new RandomForestClassifierEngine.TrainOptions(request.NumTrees, request.MaxDepth, MinSamplesSplit: 4, Seed: request.Seed);
        var trees = RandomForestClassifierEngine.Train(trainEncoded.X, trainEncoded.Y, classes.Count, rfOpts);
        var preds = RandomForestClassifierEngine.PredictAll(trees, testEncoded.X, classes.Count);

        var eval = RandomForestClassifierEngine.Evaluate(
            modelName: $"{request.DatasetTitle} (External CSV Benchmark)",
            targetVariable: canonicalTarget,
            datasetSource: $"External Benchmark: {request.SourceName} ({request.License})",
            validationStatus: ModelValidationStatuses.BenchmarkOnly,
            seed: request.Seed,
            options: rfOpts,
            yTrain: trainEncoded.Y,
            yTest: testEncoded.Y,
            yPredRf: preds,
            classLabels: classes,
            uniqueTrainClients: trainRows.Count,
            uniqueTestClients: testRows.Count,
            zeroClientOverlap: true,
            testGroupTags: null,
            additionalLimitations: new[]
            {
                "External benchmark dataset is strictly separated from DSWD CBSS operational client data and cannot be used to classify real social welfare clients.",
                $"Source: {request.SourceName} | License: {request.License} | Duplicates removed: {dupCount}"
            });

        return new ExternalBenchmarkResult
        {
            DatasetAvailable = true,
            StatusMessage = $"External CSV benchmark completed ({trainRows.Count} train / {testRows.Count} test).",
            Metadata = metadata,
            Evaluation = eval
        };
    }

    public static List<string>? ReadCsvRow(TextReader reader) =>
        ReadCsvRowInternal(reader, out _, out _);

    private static List<string>? ReadCsvRowInternal(TextReader reader, out bool unclosedQuote, out bool containsNullByte)
    {
        unclosedQuote = false;
        containsNullByte = false;
        var firstLine = reader.ReadLine();
        if (firstLine is null) return null;

        var fields = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;
        var line = firstLine;

        while (true)
        {
            if (line.IndexOf('\0') >= 0)
            {
                containsNullByte = true;
                return null;
            }
            for (var i = 0; i < line.Length; i++)
            {
                var ch = line[i];
                if (inQuotes)
                {
                    if (ch == '"')
                    {
                        if (i + 1 < line.Length && line[i + 1] == '"')
                        {
                            current.Append('"');
                            i++;
                        }
                        else
                        {
                            inQuotes = false;
                        }
                    }
                    else
                    {
                        current.Append(ch);
                    }
                }
                else
                {
                    if (ch == ',')
                    {
                        fields.Add(current.ToString());
                        current.Clear();
                    }
                    else if (ch == '"')
                    {
                        inQuotes = true;
                    }
                    else
                    {
                        current.Append(ch);
                    }
                }
            }

            if (!inQuotes) break;
            var nextLine = reader.ReadLine();
            if (nextLine is null)
            {
                unclosedQuote = true;
                return null;
            }
            current.Append('\n');
            line = nextLine;
        }

        fields.Add(current.ToString());
        return fields;
    }
}
