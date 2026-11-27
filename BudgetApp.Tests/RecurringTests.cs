namespace BudgetApp.Tests;

public class RecurringTests
{
    static DateOnly D(int y, int m, int d) => new(y, m, d);

    static RecurringItem Bill(RecurrenceCadence cadence, DateOnly anchor, decimal amount = -100, int? secondDay = null) =>
        new() { Name = "Bill", Cadence = cadence, AnchorDate = anchor, Amount = amount, SecondDay = secondDay, LastSeen = anchor, LastAmount = amount };

    [Fact]
    public void A_bill_due_on_the_last_day_stays_on_the_last_day_of_each_month()
    {
        var dates = Recurring.DueDates(Bill(RecurrenceCadence.Monthly, D(2026, 1, 31)), D(2026, 2, 1), D(2026, 4, 30));
        Assert.Equal([D(2026, 2, 28), D(2026, 3, 31), D(2026, 4, 30)], dates);
    }

    [Fact]
    public void Due_dates_follow_each_cadence()
    {
        Assert.Equal([D(2026, 10, 1), D(2026, 10, 15)],
            Recurring.DueDates(Bill(RecurrenceCadence.SemiMonthly, D(2026, 1, 1), secondDay: 15), D(2026, 10, 1), D(2026, 10, 31)));
        Assert.Equal([D(2026, 1, 16), D(2026, 1, 30)],
            Recurring.DueDates(Bill(RecurrenceCadence.BiWeekly, D(2026, 1, 2)), D(2026, 1, 10), D(2026, 2, 10)));
        Assert.Equal([D(2026, 2, 28)],
            Recurring.DueDates(Bill(RecurrenceCadence.Annual, D(2024, 2, 29)), D(2026, 1, 1), D(2026, 12, 31)));
    }

    [Theory]
    [InlineData(RecurrenceCadence.Weekly, -120, -520)]
    [InlineData(RecurrenceCadence.SemiMonthly, -50, -100)]
    [InlineData(RecurrenceCadence.Monthly, -75, -75)]
    [InlineData(RecurrenceCadence.Annual, -120, -10)]
    public void Converts_to_a_monthly_amount(RecurrenceCadence cadence, decimal amount, decimal perMonth) =>
        Assert.Equal(perMonth, Recurring.PerMonth(Bill(cadence, D(2026, 1, 1), amount)));

    [Fact]
    public void A_bill_is_missed_only_once_its_grace_days_have_passed()
    {
        var bill = Bill(RecurrenceCadence.Monthly, D(2026, 1, 15));
        bill.LastSeen = D(2026, 9, 15);

        Assert.Equal(new RecurringOutlook(null, D(2026, 10, 15), false), Recurring.Outlook(bill, D(2026, 10, 18)));
        Assert.Equal(new RecurringOutlook(D(2026, 10, 15), D(2026, 11, 15), false), Recurring.Outlook(bill, D(2026, 10, 25)));
    }

    [Fact]
    public void A_late_charge_still_counts_for_its_own_due_date()
    {
        var bill = Bill(RecurrenceCadence.Monthly, D(2026, 1, 15));
        bill.LastSeen = D(2026, 10, 17);
        var outlook = Recurring.Outlook(bill, D(2026, 10, 25));
        Assert.Null(outlook.Missed);
        Assert.Equal(D(2026, 11, 15), outlook.Next);
    }

    [Theory]
    [InlineData(-155, -145, false, true)]
    [InlineData(-145.30, -145, false, false)]   // pennies of rounding aren't a price change
    [InlineData(-210, -145, true, false)]       // bills that always vary never "change price"
    public void Spots_price_changes_on_fixed_bills(decimal last, decimal previous, bool variable, bool changed)
    {
        var bill = Bill(RecurrenceCadence.Monthly, D(2026, 1, 1), last);
        (bill.PreviousAmount, bill.Variable) = (previous, variable);
        Assert.Equal(changed, Recurring.PriceChanged(bill));
    }
}
