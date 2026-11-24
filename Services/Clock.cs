namespace BudgetApp.Services;

/// <summary>Today's date and date ranges used across pages. Pages import it with <c>@using static</c>, so they just write <c>Today</c>.</summary>
public static class Clock
{
    public static DateOnly Today => DateOnly.FromDateTime(DateTime.Today);

    public static DateOnly MonthStart(DateOnly d) => new(d.Year, d.Month, 1);

    /// <summary>The last day of each month from <paramref name="from"/>'s month up to <paramref name="to"/>, ending with <paramref name="to"/> itself.</summary>
    public static List<DateOnly> MonthEnds(DateOnly from, DateOnly to)
    {
        var list = new List<DateOnly>();
        for (var d = MonthStart(from).AddMonths(1).AddDays(-1); d < to; d = MonthStart(d.AddDays(1)).AddMonths(1).AddDays(-1)) list.Add(d);
        list.Add(to);
        return list;
    }
}
