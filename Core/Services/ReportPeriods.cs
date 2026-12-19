using System.Globalization;
using UNAFinal.Core.Domain;

namespace UNAFinal.Core.Services;

public static class ReportPeriods
{
    private static readonly string[] MonthNames = CultureInfo.InvariantCulture.DateTimeFormat.MonthNames
        .Take(12).ToArray();

    /// <summary>Periods offered by default (September 2025 back to January 2025, then quarters).</summary>
    public static readonly string[] Standard =
    {
        "September 2025", "August 2025", "July 2025", "June 2025", "May 2025", "April 2025",
        "March 2025", "February 2025", "January 2025", "Q3 2025", "Q2 2025", "Q1 2025"
    };

    public static string MonthLabel(DateTime d) => $"{MonthNames[d.Month - 1]} {d.Year}";
    public static string QuarterLabel(DateTime d) => $"Q{(d.Month - 1) / 3 + 1} {d.Year}";

    /// <summary>Parses "September 2025" (monthly) or "Q3 2025" (quarterly). Range is [start, endExclusive).</summary>
    public static bool TryParse(string? period, out ReportType type, out DateTime start, out DateTime endExclusive)
    {
        type = ReportType.Monthly; start = default; endExclusive = default;
        if (string.IsNullOrWhiteSpace(period)) return false;
        var parts = period.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || !int.TryParse(parts[1], out var year) || year < 2000 || year > 2200) return false;

        if (parts[0].Length == 2 && (parts[0][0] == 'Q' || parts[0][0] == 'q') && parts[0][1] is >= '1' and <= '4')
        {
            var q = parts[0][1] - '0';
            type = ReportType.Quarterly;
            start = new DateTime(year, (q - 1) * 3 + 1, 1);
            endExclusive = start.AddMonths(3);
            return true;
        }

        var idx = Array.FindIndex(MonthNames, m => string.Equals(m, parts[0], StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return false;
        type = ReportType.Monthly;
        start = new DateTime(year, idx + 1, 1);
        endExclusive = start.AddMonths(1);
        return true;
    }

    public static string? Normalize(string? period)
    {
        if (!TryParse(period, out var type, out var start, out _)) return null;
        return type == ReportType.Quarterly ? QuarterLabel(start) : MonthLabel(start);
    }

    public static bool IsValid(string? period, DateTime today) =>
        TryParse(period, out _, out var start, out _) && start <= today;

    public static ReportType? TypeOf(string? period) =>
        TryParse(period, out var t, out _, out _) ? t : null;

    public static List<string> List(DateTime today)
    {
        var anchorStart = new DateTime(2025, 1, 1);
        var currentMonth = new DateTime(today.Year, today.Month, 1);
        if (currentMonth < anchorStart) currentMonth = anchorStart;

        var months = new List<string>();
        for (var m = currentMonth; m >= anchorStart; m = m.AddMonths(-1))
            months.Add(MonthLabel(m));

        var quarters = new List<string>();
        var currentQuarterMonth = ((today.Month - 1) / 3) * 3 + 1;
        var currentQuarterStart = new DateTime(today.Year, currentQuarterMonth, 1);
        if (currentQuarterStart < anchorStart) currentQuarterStart = anchorStart;
        for (var q = currentQuarterStart; q >= anchorStart; q = q.AddMonths(-3))
            quarters.Add(QuarterLabel(q));

        return months.Concat(quarters).Distinct().ToList();
    }

    public static (DateTime Start, int TypeOrder) SortKey(string period) =>
        TryParse(period, out var t, out var s, out _) ? (s, t == ReportType.Monthly ? 1 : 0) : (DateTime.MinValue, 0);
}
