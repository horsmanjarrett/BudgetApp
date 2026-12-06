using BudgetApp.Data;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Services;

/// <summary>One category's budget against what was spent in a period.</summary>
public record BudgetLine(int CategoryId, string Name, BudgetPeriod BudgetPeriod, Period Period, decimal Budget,
    decimal Spent, decimal Projected, bool BillLike, BudgetStatus Status)
{
    public decimal Remaining => Budget - Spent;
    public double Used => Budget > 0 ? (double)(Spent / Budget) : Spent > 0 ? double.PositiveInfinity : 0;
}

/// <summary>Budget vs. actual for a chosen period on Reports.</summary>
public record BudgetComparison(List<BudgetLine> Lines, bool Prorated, List<string> MonthlySkipped);

public static class Budgets
{
    /// <summary>Default percent of a budget spent that counts as "Close" and as "Over"; each budget can set its own.</summary>
    public const int DefaultCloseAt = 75, DefaultOverAt = 100;

    public static (int CloseAt, int OverAt) Thresholds(CategoryBudget b) => (b.CloseAtPercent ?? DefaultCloseAt, b.OverAtPercent ?? DefaultOverAt);

    /// <summary>
    /// Over once <paramref name="overAt"/>% of the budget is spent, close from <paramref name="closeAt"/>%. A bill paid in full
    /// (e.g. the mortgage at 99%) is done for the period, so "Close" only applies to day-to-day spending.
    /// </summary>
    public static BudgetStatus StatusFor(decimal spent, decimal budget, int closeAt, int overAt, bool billLike = false)
    {
        if (budget <= 0) return spent > 0 ? BudgetStatus.Over : BudgetStatus.OnTrack;
        var percent = spent / budget * 100;
        return percent >= overAt ? BudgetStatus.Over
            : !billLike && percent >= closeAt ? BudgetStatus.Close
            : BudgetStatus.OnTrack;
    }
    const decimal AvgMonthDays = 365.25m / 12;

    public static string Label(BudgetStatus s) => s switch
    {
        BudgetStatus.Over => "Over",
        BudgetStatus.Close => "Close",
        _ => "On track",
    };

    public static string Icon(BudgetStatus s) => s switch { BudgetStatus.Over => "▲", BudgetStatus.Close => "!", _ => "✓" };

    public static string Css(BudgetStatus s) => s switch { BudgetStatus.Over => "over", BudgetStatus.Close => "close", _ => "ok" };

    /// <summary>Spending per category (refunds subtract), only Expense categories and splits counted by part.</summary>
    public static Dictionary<int, decimal> SpentByCategory(IEnumerable<TxRow> rows) =>
        rows.Where(r => r.Kind == CategoryKind.Expense && r.CategoryId is not null)
            .GroupBy(r => r.CategoryId!.Value).ToDictionary(g => g.Key, g => -g.Sum(r => r.Amount));

    /// <summary>A budget restated for a period of another length, e.g. a monthly budget for a 14-day pay period.</summary>
    public static decimal Scale(CategoryBudget b, Period target, PeriodCalendar cal)
    {
        var own = b.Period == BudgetPeriod.PayPeriod ? cal.Pay.PeriodFor(target.Start) : cal.Containing(PeriodType.Monthly, target.Start);
        if (own.Start == target.Start && own.End == target.End) return b.Amount;
        var ownDays = b.Period == BudgetPeriod.PayPeriod ? own.Days : AvgMonthDays;
        return Math.Round(b.Amount * target.Days / ownDays, 2);
    }

    /// <summary>
    /// The current month or pay period for each budget, with spending so far and a projection to the period's end.
    /// Bill-like categories (one or two payments a month, e.g. mortgage or VISA) are projected from their usual amount
    /// rather than the daily pace, so paying the mortgage on the 1st doesn't project 30 mortgages.
    /// </summary>
    public static async Task<List<BudgetLine>> CurrentAsync(BudgetDb db, DateOnly today)
    {
        var budgets = await db.CategoryBudgets.AsNoTracking().Include(b => b.Category).ToListAsync();
        if (budgets.Count == 0) return [];
        var cal = new PeriodCalendar(await PaySchedule.LoadAsync(db));
        var month = cal.Containing(PeriodType.Monthly, today);
        var pay = cal.Pay.PeriodFor(today);
        var historyFrom = month.Start.AddMonths(-3);
        var rows = await Reporting.LoadRowsAsync(db, historyFrom < pay.Start ? historyFrom : pay.Start, month.End > pay.End ? month.End : pay.End);
        var history = History(rows, month.Start);

        return budgets.Select(b =>
        {
            var period = b.Period == BudgetPeriod.PayPeriod ? pay : month;
            var spent = SpentByCategory(rows.Where(r => period.Contains(r.Date))).GetValueOrDefault(b.CategoryId);
            var h = history.GetValueOrDefault(b.CategoryId);
            var usual = Usual(h.MonthlyAvg, b.Period == BudgetPeriod.Monthly && period == month, period);
            return Line(b, period, b.Amount, spent, today, h.BillLike, usual);
        }).WorstFirst();
    }

    /// <summary>
    /// Budget vs. actual for one period. Budgets set for a different length are prorated by days, except that monthly
    /// budgets aren't split into periods shorter than a month: a monthly bill either lands in a pay period or it doesn't.
    /// </summary>
    public static BudgetComparison Compare(IEnumerable<CategoryBudget> budgets, IEnumerable<TxRow> periodRows, IEnumerable<TxRow> historyRows,
        Period period, PeriodCalendar cal, bool calendarMonth, DateOnly today)
    {
        var spentBy = SpentByCategory(periodRows);
        var history = History(historyRows, Clock.MonthStart(period.Start));
        var shortPeriod = period.Days < 28;
        var list = budgets.ToList();
        var prorated = false;
        var lines = list.Where(b => !(shortPeriod && b.Period == BudgetPeriod.Monthly)).Select(b =>
        {
            var amount = Scale(b, period, cal);
            prorated |= amount != b.Amount;
            var h = history.GetValueOrDefault(b.CategoryId);
            return Line(b, period, amount, spentBy.GetValueOrDefault(b.CategoryId), today, h.BillLike, Usual(h.MonthlyAvg, calendarMonth, period));
        }).WorstFirst();
        var skipped = shortPeriod ? list.Where(b => b.Period == BudgetPeriod.Monthly).Select(b => b.Category.Name).Order().ToList() : [];
        return new(lines, prorated, skipped);
    }

    /// <summary>Over budget first, then close, then the most used.</summary>
    public static List<BudgetLine> WorstFirst(this IEnumerable<BudgetLine> lines) =>
        lines.OrderBy(l => l.Status switch { BudgetStatus.Over => 0, BudgetStatus.Close => 1, _ => 2 }).ThenByDescending(l => l.Used).ToList();

    public static BudgetLine Line(CategoryBudget b, Period period, decimal budget, decimal spent, DateOnly today, bool billLike, decimal usual)
    {
        decimal projected;
        if (today > period.End) projected = spent;
        else if (today < period.Start) projected = 0;
        else if (billLike) projected = Math.Max(spent, usual);
        else
        {
            var elapsed = today.DayNumber - period.Start.DayNumber + 1;
            projected = Math.Round(spent * period.Days / elapsed, 2);
        }
        var (closeAt, overAt) = Thresholds(b);
        // A close percent you set yourself applies even to a bill.
        var status = StatusFor(spent, budget, closeAt, overAt, billLike && b.CloseAtPercent is null);
        return new BudgetLine(b.CategoryId, b.Category?.Name ?? "", b.Period, period, budget, spent, projected, billLike, status);
    }

    /// <summary>A category's usual spending for a period: the monthly average itself for a calendar month, else prorated by days.</summary>
    public static decimal Usual(decimal monthlyAvg, bool calendarMonth, Period period) =>
        calendarMonth ? monthlyAvg : Math.Round(monthlyAvg * period.Days / AvgMonthDays, 2);

    /// <summary>
    /// Per Expense category over the 3 full months before <paramref name="monthStart"/>: average monthly spending,
    /// and whether it's bill-like (on average two or fewer payments a month).
    /// </summary>
    public static Dictionary<int, (decimal MonthlyAvg, bool BillLike)> History(IEnumerable<TxRow> rows, DateOnly monthStart)
    {
        var from = monthStart.AddMonths(-3);
        var past = rows.Where(r => r.Date >= from && r.Date < monthStart && r.Kind == CategoryKind.Expense && r.CategoryId is not null);
        return past.GroupBy(r => r.CategoryId!.Value).ToDictionary(g => g.Key, g =>
        (
            Math.Max(0, Math.Round(-g.Sum(r => r.Amount) / 3, 2)),
            g.Count(r => r.Amount < 0) <= 6
        ));
    }
}
