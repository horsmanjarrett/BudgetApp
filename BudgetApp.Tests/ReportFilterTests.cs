using BudgetApp.Components.Reports;

namespace BudgetApp.Tests;

public class ReportFilterTests
{
    static ReportFilter Custom(DateOnly firstTransaction)
    {
        var f = new ReportFilter(new PeriodCalendar(new PaySchedule(PayFrequency.BiWeekly, new DateOnly(2026, 1, 2), true)), firstTransaction);
        f.SetType(PeriodType.Custom);
        return f;
    }

    [Fact]
    public void Half_typed_years_are_clamped_to_the_data_instead_of_reaching_back_to_year_2()
    {
        var f = Custom(new DateOnly(2025, 8, 14));
        f.CustomFrom = new DateOnly(2, 1, 1);     // what the browser reports after typing the first digit of the year
        f.CustomTo = new DateOnly(9999, 12, 31);
        Assert.Equal(new DateOnly(2025, 8, 1), f.Range.From);
        Assert.Equal(Clock.Today.AddYears(1), f.Range.To);
    }

    [Fact]
    public void Normal_custom_ranges_are_left_alone_and_reversed_ones_are_put_in_order()
    {
        var f = Custom(new DateOnly(2024, 1, 5));
        (f.CustomFrom, f.CustomTo) = (new DateOnly(2025, 12, 31), new DateOnly(2025, 1, 1));
        Assert.Equal((new DateOnly(2025, 1, 1), new DateOnly(2025, 12, 31)), f.Range);
    }
}
