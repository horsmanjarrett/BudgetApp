using System.Globalization;
using BudgetApp.Data;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Services;

/// <summary>Where a recurring item stands today: the due date it hasn't shown up for yet (if late), and the next one.</summary>
public record RecurringOutlook(DateOnly? Missed, DateOnly Next, bool PriceChanged);

/// <summary>Finds bills, paycheques and subscriptions that repeat on a schedule, and works out when they're next due.</summary>
public static class Recurring
{
    static readonly CultureInfo Ca = CultureInfo.GetCultureInfo("en-CA");

    // Bills whose amount swings a lot from one time to the next; for these only the schedule has to be regular.
    static bool Varies(CategoryRole? role) => role is CategoryRole.Utilities or CategoryRole.CardPayment;

    public static string Label(RecurrenceCadence c) => c switch
    {
        RecurrenceCadence.BiWeekly => "Every 2 weeks",
        RecurrenceCadence.SemiMonthly => "Twice a month",
        RecurrenceCadence.Annual => "Yearly",
        _ => c.ToString(),
    };

    public static int PeriodDays(RecurrenceCadence c) => c switch
    {
        RecurrenceCadence.Weekly => 7,
        RecurrenceCadence.BiWeekly => 14,
        RecurrenceCadence.SemiMonthly => 15,
        RecurrenceCadence.Monthly => 30,
        _ => 365,
    };

    /// <summary>How late a charge can be (weekends, holidays) before it counts as missed.</summary>
    public static int Grace(RecurrenceCadence c) => c switch
    {
        RecurrenceCadence.Weekly => 2,
        RecurrenceCadence.BiWeekly or RecurrenceCadence.SemiMonthly => 3,
        RecurrenceCadence.Monthly => 5,
        _ => 10,
    };

    /// <summary>Monthly amount equivalent, for totals ("about $X a month").</summary>
    public static decimal PerMonth(RecurringItem r) => r.Cadence switch
    {
        RecurrenceCadence.Weekly => r.Amount * 52 / 12,
        RecurrenceCadence.BiWeekly => r.Amount * 26 / 12,
        RecurrenceCadence.SemiMonthly => r.Amount * 2,
        RecurrenceCadence.Monthly => r.Amount,
        _ => r.Amount / 12,
    };

    /// <summary>Due dates from..to (inclusive). The schedule runs both ways from the anchor date.</summary>
    public static IEnumerable<DateOnly> DueDates(RecurringItem r, DateOnly from, DateOnly to)
    {
        var a = r.AnchorDate;
        switch (r.Cadence)
        {
            case RecurrenceCadence.Weekly:
            case RecurrenceCadence.BiWeekly:
                var n = r.Cadence == RecurrenceCadence.Weekly ? 7 : 14;
                var k = (int)Math.Ceiling((from.DayNumber - a.DayNumber) / (double)n);
                for (var d = a.AddDays(k * n); d <= to; d = d.AddDays(n)) yield return d;
                break;
            case RecurrenceCadence.Annual:
                for (var y = from.Year - 1; y <= to.Year; y++)
                {
                    var d = DayIn(y, a.Month, a.Day);
                    if (d >= from && d <= to) yield return d;
                }
                break;
            default:
                // A due date on the last day of a month means "end of month", so Feb 28 is followed by Mar 31.
                var day = a.Day == DateTime.DaysInMonth(a.Year, a.Month) ? 31 : a.Day;
                int[] days = r.Cadence == RecurrenceCadence.SemiMonthly && r.SecondDay is { } s ? [day, s] : [day];
                for (var m = new DateOnly(from.Year, from.Month, 1).AddMonths(-1); m <= to; m = m.AddMonths(1))
                    foreach (var d in days.Select(x => DayIn(m.Year, m.Month, x)).Distinct().Order())
                        if (d >= from && d <= to) yield return d;
                break;
        }
    }

    static DateOnly DayIn(int year, int month, int day) => new(year, month, Math.Min(day, DateTime.DaysInMonth(year, month)));

    public static DateOnly NextAfter(RecurringItem r, DateOnly d) =>
        DueDates(r, d.AddDays(1), d.AddDays(400)).FirstOrDefault(d.AddDays(PeriodDays(r.Cadence)));

    public static RecurringOutlook Outlook(RecurringItem r, DateOnly today)
    {
        var grace = Grace(r.Cadence);
        // First due date clearly after the last charge, so an early or late charge still counts for its own due date.
        var first = NextAfter(r, r.LastSeen.AddDays(grace));
        DateOnly? missed = first.AddDays(grace) < today ? first : null;
        var next = missed is null ? first : NextAfter(r, today.AddDays(-1));
        return new(missed, next, PriceChanged(r));
    }

    /// <summary>The last charge differs from the one before it, on a bill that's normally the same every time.</summary>
    public static bool PriceChanged(RecurringItem r) =>
        !r.Variable && r.PreviousAmount is { } p && Math.Abs(r.LastAmount - p) >= Math.Max(0.5m, Math.Abs(p) * 0.01m);

    /// <summary>
    /// Re-scans the last 25 months of transactions (two years, so yearly bills show up twice): adds newly found recurring items as suggestions and refreshes
    /// when existing ones were last seen. Amounts and schedules you've edited are left alone. Returns how many were added.
    /// </summary>
    public static async Task<int> RefreshAsync(BudgetDb db, DateOnly today)
    {
        var since = today.AddMonths(-25);
        var txns = await db.Transactions.Where(t => t.Date >= since && t.Date <= today && t.MerchantKey != "")
            .Select(t => new { t.AccountId, t.MerchantKey, t.Date, t.Amount, t.CategoryId, CategoryName = t.Category!.Name, Role = (CategoryRole?)t.Category!.Role })
            .ToListAsync();
        var items = (await db.RecurringItems.ToListAsync()).ToDictionary(r => (r.AccountId, r.MerchantKey, r.MoneyIn));
        var added = 0;

        foreach (var g in txns.GroupBy(t => (t.AccountId, t.MerchantKey, MoneyIn: t.Amount > 0)))
        {
            // Two charges on one day (e.g. a split bill) count as one occurrence.
            var occ = g.GroupBy(t => t.Date).Select(d => (Date: d.Key, Amount: d.Sum(t => t.Amount))).OrderBy(o => o.Date).ToList();
            var category = g.Where(t => t.CategoryId != null).GroupBy(t => (t.CategoryId, t.CategoryName, t.Role))
                .OrderByDescending(c => c.Count()).Select(c => c.Key).FirstOrDefault();
            var found = Detect(occ, today, Varies(category.Role));
            items.TryGetValue(g.Key, out var item);
            if (found is null && item is null) continue;

            if (item is null)
            {
                item = new RecurringItem
                {
                    AccountId = g.Key.AccountId, MerchantKey = g.Key.MerchantKey, MoneyIn = g.Key.MoneyIn,
                    Name = Ca.TextInfo.ToTitleCase(g.Key.MerchantKey.ToLowerInvariant()),
                    Status = RecurringStatus.Suggested,
                };
                db.RecurringItems.Add(item);
                items[g.Key] = item;
                added++;
            }
            item.CategoryId ??= category.CategoryId;
            item.LastSeen = occ[^1].Date;
            item.LastAmount = occ[^1].Amount;
            item.PreviousAmount = occ.Count > 1 ? occ[^2].Amount : null;
            item.Occurrences = occ.Count;
            if (found is { } f && !item.UserEdited)
                (item.Cadence, item.AnchorDate, item.SecondDay, item.Amount, item.Variable) = f;
            // Not looked at yet: guess. A regular schedule from the same business is taken as a real bill or paycheque.
            if (!item.Reviewed && found is { } g2)
                item.Status = LooksLikeBill(g2.Item1, item.MoneyIn, category.Role) ? RecurringStatus.Confirmed : RecurringStatus.Suggested;
            else if (!item.Reviewed && item.Status == RecurringStatus.Confirmed && found is null)
                item.Status = RecurringStatus.Suggested; // a guess that stopped repeating
        }
        await db.SaveChangesAsync();
        return added;
    }

    /// <summary>
    /// The scan's guess for an item you haven't reviewed: anything on a regular schedule counts, except weekly spending
    /// (a weekly coffee or grocery run isn't a bill) unless it's pay or a bill category.
    /// </summary>
    public static bool LooksLikeBill(RecurrenceCadence cadence, bool moneyIn, CategoryRole? role) =>
        cadence != RecurrenceCadence.Weekly || moneyIn || role is CategoryRole.Paycheque or CategoryRole.Utilities or CategoryRole.Mortgage or CategoryRole.CardPayment;

    /// <summary>A regular schedule and similar amounts in a merchant's charges, or null if there isn't one (or it stopped).</summary>
    static (RecurrenceCadence, DateOnly, int?, decimal, bool)? Detect(List<(DateOnly Date, decimal Amount)> all, DateOnly today, bool amountsVary)
    {
        if (all.Count < 2) return null;
        // Judge on recent behaviour, so a change of pay schedule or a new bill date is picked up.
        var occ = all.TakeLast(13).ToList();
        var gaps = occ.Zip(occ.Skip(1), (a, b) => b.Date.DayNumber - a.Date.DayNumber).ToList();
        double Fit(int lo, int hi) => gaps.Count(g => g >= lo && g <= hi) / (double)gaps.Count;

        (RecurrenceCadence Cadence, double Fit, int MinCount)[] candidates =
        [
            (RecurrenceCadence.Weekly, Fit(6, 8), 4),
            (RecurrenceCadence.BiWeekly, Fit(13, 15), 3),
            (RecurrenceCadence.SemiMonthly, Fit(12, 19), 4),
            (RecurrenceCadence.Monthly, Fit(26, 35), 3),
            (RecurrenceCadence.Annual, Fit(350, 380), 2),
        ];
        // Biweekly gaps also fit semi-monthly; prefer biweekly when nearly every gap is two weeks.
        var best = candidates.Where(c => occ.Count >= c.MinCount && c.Fit >= 0.75)
            .OrderByDescending(c => c.Cadence == RecurrenceCadence.BiWeekly && c.Fit >= 0.8 ? 2 : c.Fit).FirstOrDefault();
        if (best.Fit == 0) return null;
        var cadence = best.Cadence;

        var last = occ[^1];
        if (last.Date.DayNumber < today.DayNumber - 2 * PeriodDays(cadence) - Grace(cadence)) return null; // stopped

        // Amounts: most of the recent ones near the typical amount, unless this kind of bill always varies.
        var recent = occ.TakeLast(6).Select(o => Math.Abs(o.Amount)).ToList();
        var median = recent.Order().ElementAt(recent.Count / 2);
        if (!amountsVary && recent.Count(a => Math.Abs(a - median) <= median * 0.25m) < Math.Ceiling(recent.Count * 0.75)) return null;

        // Same amount every time before the last charge = a fixed bill; the latest charge is the current price.
        var before = occ.SkipLast(1).TakeLast(3).Select(o => o.Amount).ToList();
        var isFixed = before.Count >= Math.Min(2, occ.Count - 1) && before.All(a => Math.Abs(a - before[^1]) <= Math.Abs(before[^1]) * 0.01m);
        var amount = isFixed ? last.Amount : Math.Round(occ.TakeLast(3).Average(o => o.Amount), 2);

        var anchor = last.Date;
        int? second = null;
        if (cadence is RecurrenceCadence.Monthly or RecurrenceCadence.SemiMonthly)
        {
            // Use the usual day of the month rather than the last date, which may have moved for a weekend.
            static int Usual(IEnumerable<int> days)
            {
                var d = days.Order().ToList();
                var m = d.Count == 0 ? 1 : d[d.Count / 2];
                return m >= 28 ? 31 : m;
            }
            var early = Usual(occ.Select(o => o.Date.Day).Where(d => d <= 15));
            var late = Usual(occ.Select(o => o.Date.Day).Where(d => d > 15));
            var day = cadence == RecurrenceCadence.SemiMonthly ? (last.Date.Day <= 15 ? early : late) : Usual(occ.Select(o => o.Date.Day));
            anchor = DayIn(last.Date.Year, last.Date.Month, day);
            if (cadence == RecurrenceCadence.SemiMonthly) second = last.Date.Day <= 15 ? late : early;
        }
        return (cadence, anchor, second, amount, !isFixed);
    }
}
