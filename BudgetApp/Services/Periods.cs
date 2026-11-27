using System.Globalization;
using BudgetApp.Data;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Services;

public enum PeriodType { PayPeriod, BiWeekly, Monthly, Annually, Custom }

public enum PayFrequency { Weekly, BiWeekly, SemiMonthly, Monthly }

public record Period(DateOnly Start, DateOnly End, string Label)
{
    public bool Contains(DateOnly d) => d >= Start && d <= End;
    public int Days => End.DayNumber - Start.DayNumber + 1;
}

/// <summary>When you get paid: a frequency plus one known payday. Drives "per pay period" reports.</summary>
public record PaySchedule(PayFrequency Frequency, DateOnly Anchor, bool Detected)
{
    const string FreqKey = "PayFrequency", AnchorKey = "PayAnchor";
    static readonly CultureInfo Ca = CultureInfo.GetCultureInfo("en-CA");

    /// <summary>The saved schedule, or one detected from your most frequent paycheque deposits.</summary>
    public static async Task<PaySchedule> LoadAsync(BudgetDb db)
    {
        var s = await db.Settings.Where(x => x.Key == FreqKey || x.Key == AnchorKey).ToDictionaryAsync(x => x.Key, x => x.Value);
        if (s.TryGetValue(FreqKey, out var f) && Enum.TryParse<PayFrequency>(f, out var freq)
            && s.TryGetValue(AnchorKey, out var a) && DateOnly.TryParse(a, CultureInfo.InvariantCulture, out var anchor))
            return new(freq, anchor, false);
        return await DetectAsync(db);
    }

    public async Task SaveAsync(BudgetDb db)
    {
        foreach (var (k, v) in new[] { (FreqKey, Frequency.ToString()), (AnchorKey, Anchor.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) })
        {
            var row = await db.Settings.FindAsync(k);
            if (row is null) db.Settings.Add(new Setting { Key = k, Value = v }); else row.Value = v;
        }
        await db.SaveChangesAsync();
    }

    static async Task<PaySchedule> DetectAsync(BudgetDb db)
    {
        var pays = await db.Transactions
            .Where(t => t.Amount > 0 && t.Category != null && t.Category.Role == CategoryRole.Paycheque)
            .Select(t => new { t.Date, t.MerchantKey }).ToListAsync();
        // Two earners can be paid on different days; follow whichever employer pays most often.
        var dates = pays.GroupBy(p => p.MerchantKey).OrderByDescending(g => g.Count()).FirstOrDefault()?
            .Select(p => p.Date).Distinct().Order().ToList() ?? [];
        if (dates.Count < 2) return new(PayFrequency.BiWeekly, new DateOnly(2026, 1, 2), true);

        var gaps = dates.Zip(dates.Skip(1), (a, b) => b.DayNumber - a.DayNumber).Order().ToList();
        var median = gaps[gaps.Count / 2];
        var freq = median switch
        {
            <= 9 => PayFrequency.Weekly,
            <= 20 when gaps.Count(g => g == 14) * 2 > gaps.Count => PayFrequency.BiWeekly,
            <= 20 => PayFrequency.SemiMonthly,
            _ => PayFrequency.Monthly,
        };
        return new(freq, dates[^1], true);
    }

    /// <summary>The pay period containing a date: from one payday up to the day before the next.</summary>
    public Period PeriodFor(DateOnly d)
    {
        DateOnly start, next;
        switch (Frequency)
        {
            case PayFrequency.Weekly:
            case PayFrequency.BiWeekly:
                var len = Frequency == PayFrequency.Weekly ? 7 : 14;
                start = Anchor.AddDays(FloorDiv(d.DayNumber - Anchor.DayNumber, len) * len);
                next = start.AddDays(len);
                break;
            case PayFrequency.SemiMonthly:
                start = d.Day >= 15 ? new DateOnly(d.Year, d.Month, 15) : new DateOnly(d.Year, d.Month, 1);
                next = d.Day >= 15 ? start.AddMonths(1).AddDays(-14) : start.AddDays(14);
                break;
            default:
                var months = (d.Year - Anchor.Year) * 12 + d.Month - Anchor.Month;
                start = Anchor.AddMonths(months);
                if (start > d) start = Anchor.AddMonths(--months);
                next = Anchor.AddMonths(months + 1);
                break;
        }
        var end = next.AddDays(-1);
        return new(start, end, $"Pay {start.ToString("MMM d", Ca)} – {end.ToString(start.Year == end.Year ? "MMM d" : "MMM d, yyyy", Ca)}");
    }

    static int FloorDiv(int a, int b) => (int)Math.Floor(a / (double)b);

    public static string Label(PayFrequency f) => f switch
    {
        PayFrequency.BiWeekly => "Every 2 weeks",
        PayFrequency.SemiMonthly => "Twice a month (1st & 15th)",
        _ => f.ToString(),
    };
}

/// <summary>Turns a period type and a date into concrete date ranges, and steps between them.</summary>
public class PeriodCalendar(PaySchedule pay)
{
    static readonly CultureInfo Ca = CultureInfo.GetCultureInfo("en-CA");
    public PaySchedule Pay => pay;

    public Period Containing(PeriodType type, DateOnly d)
    {
        switch (type)
        {
            case PeriodType.PayPeriod:
                return pay.PeriodFor(d);
            case PeriodType.BiWeekly:
                // Two-week blocks lined up with a payday, whatever the actual pay frequency is.
                var start = pay.Anchor.AddDays((int)Math.Floor((d.DayNumber - pay.Anchor.DayNumber) / 14.0) * 14);
                var end = start.AddDays(13);
                return new(start, end, $"{start.ToString("MMM d", Ca)} – {end.ToString("MMM d, yyyy", Ca)}");
            case PeriodType.Annually:
                return new(new DateOnly(d.Year, 1, 1), new DateOnly(d.Year, 12, 31), d.Year.ToString());
            default:
                var m = new DateOnly(d.Year, d.Month, 1);
                return new(m, m.AddMonths(1).AddDays(-1), m.ToString("MMMM yyyy", Ca));
        }
    }

    public Period Shift(PeriodType type, Period p, int steps)
    {
        for (; steps > 0; steps--) p = Containing(type, p.End.AddDays(1));
        for (; steps < 0; steps++) p = Containing(type, p.Start.AddDays(-1));
        return p;
    }

    /// <summary>Consecutive periods of a type that cover from..to (the first and last may extend past them).</summary>
    public List<Period> Buckets(PeriodType type, DateOnly from, DateOnly to)
    {
        var result = new List<Period>();
        for (var p = Containing(type, from); p.Start <= to && result.Count < 600; p = Containing(type, p.End.AddDays(1)))
            result.Add(p);
        return result;
    }
}
