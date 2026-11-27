namespace BudgetApp.Tests;

public class PeriodTests
{
    static DateOnly D(int y, int m, int d) => new(y, m, d);

    [Theory]
    [InlineData(2026, 1, 2, 2026, 1, 2, 2026, 1, 15)]     // payday itself starts a period
    [InlineData(2026, 1, 15, 2026, 1, 2, 2026, 1, 15)]    // the day before the next payday ends it
    [InlineData(2026, 1, 16, 2026, 1, 16, 2026, 1, 29)]
    [InlineData(2026, 1, 1, 2025, 12, 19, 2026, 1, 1)]    // before the anchor date steps backwards
    public void Every_two_weeks_runs_from_payday_to_the_day_before_the_next(int y, int m, int d, int sy, int sm, int sd, int ey, int em, int ed)
    {
        var p = new PaySchedule(PayFrequency.BiWeekly, D(2026, 1, 2), false).PeriodFor(D(y, m, d));
        Assert.Equal((D(sy, sm, sd), D(ey, em, ed)), (p.Start, p.End));
    }

    [Fact]
    public void A_period_crossing_new_year_shows_the_year_on_its_end()
    {
        var p = new PaySchedule(PayFrequency.BiWeekly, D(2026, 1, 2), false).PeriodFor(D(2025, 12, 25));
        Assert.Equal("Pay Dec 19 – Jan 1, 2026", p.Label);
    }

    [Theory]
    [InlineData(10, 3, 10, 1, 10, 14)]
    [InlineData(10, 20, 10, 15, 10, 31)]
    [InlineData(2, 20, 2, 15, 2, 28)]
    public void Twice_a_month_splits_on_the_1st_and_15th(int m, int d, int sm, int sd, int em, int ed)
    {
        var p = new PaySchedule(PayFrequency.SemiMonthly, D(2026, 1, 1), false).PeriodFor(D(2026, m, d));
        Assert.Equal((D(2026, sm, sd), D(2026, em, ed)), (p.Start, p.End));
    }

    [Fact]
    public void Monthly_pay_runs_from_the_pay_date_to_the_day_before_the_next()
    {
        var p = new PaySchedule(PayFrequency.Monthly, D(2026, 1, 25), false).PeriodFor(D(2026, 3, 10));
        Assert.Equal((D(2026, 2, 25), D(2026, 3, 24)), (p.Start, p.End));
        Assert.Equal(28, p.Days);
        Assert.True(p.Contains(D(2026, 3, 1)));
        Assert.False(p.Contains(D(2026, 3, 25)));
    }

    [Fact]
    public void The_calendar_steps_between_months_and_covers_ranges()
    {
        var cal = new PeriodCalendar(new PaySchedule(PayFrequency.BiWeekly, D(2026, 1, 2), false));
        var oct = cal.Containing(PeriodType.Monthly, D(2026, 10, 29));

        Assert.Equal((D(2026, 10, 1), D(2026, 10, 31), "October 2026"), (oct.Start, oct.End, oct.Label));
        Assert.Equal(D(2026, 9, 1), cal.Shift(PeriodType.Monthly, oct, -1).Start);
        Assert.Equal(D(2027, 1, 1), cal.Shift(PeriodType.Monthly, oct, 3).Start);
        Assert.Equal(["January 2026", "February 2026", "March 2026"], cal.Buckets(PeriodType.Monthly, D(2026, 1, 15), D(2026, 3, 2)).Select(p => p.Label));
        Assert.Equal((D(2026, 1, 1), D(2026, 12, 31)), (cal.Containing(PeriodType.Annually, D(2026, 6, 1)).Start, cal.Containing(PeriodType.Annually, D(2026, 6, 1)).End));
        Assert.Equal(14, cal.Containing(PeriodType.BiWeekly, D(2026, 6, 1)).Days);
    }

    [Fact]
    public async Task The_pay_schedule_is_detected_from_paycheques_until_one_is_saved()
    {
        using var test = new TestDb();
        var chequing = test.Account();
        var pay = test.Add(new Category { Name = "Paycheque", Kind = CategoryKind.Income, Role = CategoryRole.Paycheque });
        for (var d = D(2026, 7, 3); d <= D(2026, 10, 23); d = d.AddDays(14))
            test.Txn(chequing, d, 2310, "LAKEVIEW MFG", pay.Id);

        await using (var db = test.New())
            Assert.Equal(new PaySchedule(PayFrequency.BiWeekly, D(2026, 10, 23), Detected: true), await PaySchedule.LoadAsync(db));

        await using (var db = test.New())
            await new PaySchedule(PayFrequency.SemiMonthly, D(2026, 1, 1), false).SaveAsync(db);
        await using (var db = test.New())
            Assert.Equal(new PaySchedule(PayFrequency.SemiMonthly, D(2026, 1, 1), Detected: false), await PaySchedule.LoadAsync(db));
    }
}
