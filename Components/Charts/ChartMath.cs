using System.Globalization;

namespace BudgetApp.Components.Charts;

/// <summary>Small helpers shared by the SVG charts.</summary>
public static class ChartMath
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static readonly CultureInfo Ca = CultureInfo.GetCultureInfo("en-CA");

    /// <summary>Number formatted for SVG attributes (always "." decimals).</summary>
    public static string F(double v) => Math.Round(v, 2).ToString(Inv);
    public static string F(decimal v) => F((double)v);

    /// <summary>Round tick values covering min..max, e.g. 0, 2,000, 4,000.</summary>
    public static List<double> NiceTicks(double min, double max, int count = 5)
    {
        if (max <= min) { max = min + 1; }
        var raw = (max - min) / Math.Max(1, count - 1);
        var mag = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        var step = new[] { 1, 2, 2.5, 5, 10 }.Select(m => m * mag).First(s => s >= raw);
        var start = Math.Floor(min / step) * step;
        var ticks = new List<double>();
        for (var v = start; v < max + step * 0.999; v += step) ticks.Add(Math.Round(v, 6));
        return ticks;
    }

    /// <summary>Compact axis money: $1.2k, $350k, $1.4M.</summary>
    public static string ShortMoney(double v)
    {
        var a = Math.Abs(v);
        var sign = v < 0 ? "-" : "";
        return a switch
        {
            >= 1_000_000 => $"{sign}${(a / 1_000_000).ToString(a >= 10_000_000 ? "0" : "0.#", Ca)}M",
            >= 1_000 => $"{sign}${(a / 1_000).ToString(a >= 10_000 ? "0" : "0.#", Ca)}k",
            _ => $"{sign}${a.ToString("0", Ca)}",
        };
    }

    public static string Date(DateOnly d, string format) => d.ToString(format, Ca);

    /// <summary>
    /// A chart column's hover box, for its data-tip attribute: a title and label/value rows (a row with an empty value
    /// shows the label alone, e.g. "+ 3 more"). chart-tips.js draws one shared box from it, so charts with hundreds of
    /// columns don't each carry a hidden box.
    /// </summary>
    public static string Tip(string title, IEnumerable<(string Label, string Value)> rows) =>
        System.Text.Json.JsonSerializer.Serialize(new { t = title, r = rows.Select(r => new[] { r.Label, r.Value }) });
}

/// <summary>One day on the balance chart.</summary>
public record BalanceDay(DateOnly Date, decimal Balance, decimal In, decimal Out);

/// <summary>One bar on the savings trend chart. Biggest is that period's largest one-off expense, when known.</summary>
public record SavingsBucket(string Label, string ShortLabel, decimal In, decimal Out, decimal ToSavings, OneOff? Biggest = null)
{
    public decimal Net => In - Out;
    public double? Rate => In > 0 ? (double)(Net / In) : null;
}

/// <summary>A line on a time chart; Values line up with the chart's X dates (null = no point).</summary>
public record LineSeries(string Name, string Color, IReadOnlyList<decimal?> Values, bool Dashed = false);

/// <summary>A single expense that isn't a regular bill, e.g. a flight or a new washer.</summary>
public record OneOff(string Name, decimal Amount, DateOnly Date);
