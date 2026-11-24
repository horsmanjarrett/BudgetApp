using BudgetApp.Data;
using BudgetApp.Services;

namespace BudgetApp.Components.Reports;

/// <summary>What the Reports page is showing: the period, and which accounts, categories and people are included.</summary>
public sealed class ReportFilter(PeriodCalendar calendar, DateOnly minDate)
{
    public PeriodCalendar Calendar { get; private set; } = calendar;
    public DateOnly MinDate { get; } = minDate;
    public PeriodType Type { get; private set; } = PeriodType.Monthly;
    public Period Period { get; private set; } = calendar.Containing(PeriodType.Monthly, Clock.Today);
    public DateOnly? CustomFrom { get; set; }
    public DateOnly? CustomTo { get; set; }

    public HashSet<int> Accounts { get; } = [];
    /// <summary>Category ids; 0 stands for uncategorized.</summary>
    public HashSet<int> Categories { get; } = [];
    public HashSet<Owner> Owners { get; } = [Owner.Joint, Owner.PersonA, Owner.PersonB];

    /// <summary>Custom dates are kept between the month of the first transaction and a year from today.</summary>
    public DateOnly Earliest => new(MinDate.Year, MinDate.Month, 1);
    public DateOnly Latest => Clock.Today.AddYears(1);

    /// <summary>
    /// The range shown, earliest first. Custom dates are clamped to <see cref="Earliest"/>..<see cref="Latest"/>: while a date
    /// is being typed the browser reports partial years (0002, 0020, 0202…), and a range reaching back to year 2 would mean
    /// hundreds of thousands of days to chart.
    /// </summary>
    public (DateOnly From, DateOnly To) Range
    {
        get
        {
            if (Type != PeriodType.Custom) return (Period.Start, Period.End);
            var from = Clamp(CustomFrom ?? MinDate);
            var to = Clamp(CustomTo ?? Clock.Today);
            return to < from ? (to, from) : (from, to);
        }
    }

    DateOnly Clamp(DateOnly d) => d < Earliest ? Earliest : d > Latest ? Latest : d;

    public string RangeLabel => Type == PeriodType.Custom ? $"{Range.From:MMM d, yyyy} – {Range.To:MMM d, yyyy}" : Period.Label;

    /// <summary>Budgets only compare against a single period, not a custom range.</summary>
    public bool IsSinglePeriod => Type != PeriodType.Custom;

    public bool Matches(TxRow r) => Accounts.Contains(r.AccountId) && Categories.Contains(r.CategoryId ?? 0) && Owners.Contains(r.Owner);

    /// <summary>Switches period type, landing on the period containing today (or, for custom, keeping the current range).</summary>
    public void SetType(PeriodType type)
    {
        if (type == PeriodType.Custom && Type != PeriodType.Custom)
            (CustomFrom, CustomTo) = Range;
        Type = type;
        if (type != PeriodType.Custom) Period = Calendar.Containing(type, Clock.Today);
    }

    public void Step(int n) => Period = Calendar.Shift(Type, Period, n);

    public void SetPaySchedule(PaySchedule pay)
    {
        Calendar = new PeriodCalendar(pay);
        SetType(Type);
    }

    public static void Set<T>(HashSet<T> set, IEnumerable<T> items, bool on)
    {
        foreach (var i in items) { if (on) set.Add(i); else set.Remove(i); }
    }
}
