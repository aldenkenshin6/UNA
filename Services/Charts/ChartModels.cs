namespace UNAFinal.Services.Charts;

public enum ChartKind
{
    Bar,
    Line,
    Doughnut,
    Pie
}

/// <summary>One data series. Color is optional; the JS module falls back to the DSWD palette.</summary>
public sealed record ChartDataset(
    string Label,
    IReadOnlyList<double> Data,
    string? Color = null,
    bool Dashed = false,
    bool FillArea = true,
    IReadOnlyList<double?>? SparseData = null)
{
    public bool HasAnyValue => SparseData is not null
        ? SparseData.Any(v => v is not null && v.Value != 0)
        : Data.Any(v => v != 0);

    public string DisplayAt(int index) => SparseData is not null
        ? (index < SparseData.Count && SparseData[index] is { } v ? v.ToString("0.##") : "–")
        : (index < Data.Count ? Data[index].ToString("0.##") : "–");

    public string ValueStringAt(int index) => SparseData is not null
        ? (index < SparseData.Count && SparseData[index] is { } v ? v.ToString("0.##") : "no value")
        : (index < Data.Count ? Data[index].ToString("0.##") : "0");
}

/// <summary>
/// Describes a chart in a serialisable form.
/// The spec carries real values only; nothing is invented when data is missing.
/// </summary>
public sealed class ChartSpec
{
    public ChartKind Kind { get; init; } = ChartKind.Bar;
    public IReadOnlyList<string> Labels { get; init; } = Array.Empty<string>();
    public IReadOnlyList<ChartDataset> Datasets { get; init; } = Array.Empty<ChartDataset>();
    public bool Horizontal { get; init; }
    public bool Stacked { get; init; }

    /// <summary>True when at least one series has a non-zero value. Drives the empty state.</summary>
    public bool HasData =>
        Labels.Count > 0 && Datasets.Any(d => d.HasAnyValue);

    /// <summary>Stable signature used by components to detect real data changes.</summary>
    public string Signature
    {
        get
        {
            var hash = new HashCode();
            hash.Add(Kind); hash.Add(Horizontal); hash.Add(Stacked);
            foreach (var l in Labels) hash.Add(l);
            foreach (var d in Datasets)
            {
                hash.Add(d.Label); hash.Add(d.Color); hash.Add(d.Dashed); hash.Add(d.FillArea);
                if (d.SparseData is not null)
                    foreach (var sv in d.SparseData) hash.Add(sv);
                else
                    foreach (var v in d.Data) hash.Add(v);
            }
            return hash.ToHashCode().ToString();
        }
    }

    /// <summary>Shape sent to JavaScript.</summary>
    internal object ToJsPayload() => new
    {
        type = Kind switch
        {
            ChartKind.Line => "line",
            ChartKind.Doughnut => "doughnut",
            ChartKind.Pie => "pie",
            _ => "bar"
        },
        labels = Labels,
        datasets = Datasets.Select(d => new
        {
            label = d.Label,
            data = d.SparseData is not null ? (object)d.SparseData : d.Data,
            color = d.Color,
            dashed = d.Dashed,
            fillArea = d.FillArea
        }),
        horizontal = Horizontal,
        stacked = Stacked
    };
}
