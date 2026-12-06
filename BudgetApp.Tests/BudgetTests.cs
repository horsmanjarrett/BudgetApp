namespace BudgetApp.Tests;

public class BudgetTests
{
    static readonly Period October = new(new(2026, 10, 1), new(2026, 10, 31), "October 2026");
    static readonly DateOnly TenthOfOctober = new(2026, 10, 10);
    static readonly PeriodCalendar Calendar = new(new PaySchedule(PayFrequency.BiWeekly, new(2026, 1, 2), false));

    static CategoryBudget Budget(decimal amount, BudgetPeriod period = BudgetPeriod.Monthly, string name = "Groceries", int categoryId = 1) =>
        new() { CategoryId = categoryId, Amount = amount, Period = period, Category = new Category { Id = categoryId, Name = name } };

    static TxRow Spend(DateOnly date, decimal amount, int categoryId = 1) =>
        new(0, date, "shop", 1, "Chequing", -amount, categoryId, "Groceries", CategoryKind.Expense, "SHOP");

    [Theory]
    [InlineData(100, BudgetStatus.OnTrack)]
    [InlineData(200, BudgetStatus.OnTrack)]   // on pace to go over, but only 40% spent
    [InlineData(375, BudgetStatus.Close)]     // 75% is close by default
    [InlineData(500, BudgetStatus.Over)]      // 100% is over by default
    [InlineData(520, BudgetStatus.Over)]
    public void Day_to_day_spending_is_projected_from_the_pace_so_far(decimal spent, BudgetStatus status)
    {
        var line = Budgets.Line(Budget(500), October, 500, spent, TenthOfOctober, billLike: false, usual: 0);
        Assert.Equal(status, line.Status);
        Assert.Equal(Math.Round(spent * 31 / 10, 2), line.Projected);
    }

    [Theory]
    [InlineData(240, BudgetStatus.OnTrack)]
    [InlineData(250, BudgetStatus.Close)]     // close from 50%
    [InlineData(449, BudgetStatus.Close)]
    [InlineData(450, BudgetStatus.Over)]      // over from 90%
    public void A_budget_can_set_its_own_close_and_over_percents(decimal spent, BudgetStatus status)
    {
        var b = Budget(500);
        (b.CloseAtPercent, b.OverAtPercent) = (50, 90);
        Assert.Equal(status, Budgets.Line(b, October, 500, spent, TenthOfOctober, billLike: false, usual: 0).Status);
    }

    [Fact]
    public void A_bill_is_projected_from_its_usual_amount_not_the_pace()
    {
        var line = Budgets.Line(Budget(1650, name: "Mortgage"), October, 1650, 1644, new(2026, 10, 2), billLike: true, usual: 1644);
        Assert.Equal((1644m, BudgetStatus.OnTrack), (line.Projected, line.Status));   // 99% used, but the bill is paid for the month
    }

    [Fact]
    public void A_close_percent_set_on_a_bill_still_counts()
    {
        var b = Budget(1650, name: "Mortgage");
        b.CloseAtPercent = 90;
        Assert.Equal(BudgetStatus.Close, Budgets.Line(b, October, 1650, 1644, new(2026, 10, 2), billLike: true, usual: 1644).Status);
    }

    [Fact]
    public void A_past_period_projects_exactly_what_was_spent()
    {
        var line = Budgets.Line(Budget(500), October, 500, 450, new(2026, 11, 5), billLike: false, usual: 0);
        Assert.Equal((450m, 50m), (line.Projected, line.Remaining));
    }

    [Fact]
    public void History_averages_the_three_months_before_and_spots_bills()
    {
        var rows = new List<TxRow>();
        for (var m = 7; m <= 9; m++)
        {
            rows.Add(Spend(new(2026, m, 1), 1644, categoryId: 2));                        // one mortgage payment a month
            for (var week = 0; week < 4; week++) rows.Add(Spend(new(2026, m, 1 + 7 * week), 150));
        }
        rows.Add(Spend(new(2026, 10, 3), 999));   // this month doesn't count
        rows.Add(Spend(new(2026, 6, 3), 999));    // nor does four months ago

        var history = Budgets.History(rows, new(2026, 10, 1));

        Assert.Equal((600m, false), history[1]);
        Assert.Equal((1644m, true), history[2]);
    }

    [Fact]
    public void Budgets_are_prorated_by_days_between_pay_periods_and_months()
    {
        Assert.Equal(620m, Budgets.Scale(Budget(280, BudgetPeriod.PayPeriod), October, Calendar));   // 14 days' budget over 31 days
        Assert.Equal(500m, Budgets.Scale(Budget(500), October, Calendar));
        Assert.Equal(Math.Round(500 * 14 / (365.25m / 12), 2), Budgets.Scale(Budget(500), Calendar.Pay.PeriodFor(TenthOfOctober), Calendar));
    }

    [Fact]
    public void Monthly_budgets_are_left_out_of_short_periods_rather_than_split()
    {
        var pay = Calendar.Pay.PeriodFor(TenthOfOctober);
        var result = Budgets.Compare([Budget(500), Budget(280, BudgetPeriod.PayPeriod, "Gas", 3)], [Spend(TenthOfOctober, 40, 3)], [], pay, Calendar, calendarMonth: false, TenthOfOctober);

        Assert.Equal(["Groceries"], result.MonthlySkipped);
        var gas = Assert.Single(result.Lines);
        Assert.Equal(("Gas", 40m), (gas.Name, gas.Spent));
    }

    [Fact]
    public void Worst_budgets_come_first()
    {
        var lines = new[] { (BudgetStatus.OnTrack, 50m), (BudgetStatus.Over, 120m), (BudgetStatus.Close, 95m), (BudgetStatus.OnTrack, 80m) }
            .Select((x, i) => new BudgetLine(i, $"c{i}", BudgetPeriod.Monthly, October, 100, x.Item2, x.Item2, false, x.Item1));
        Assert.Equal([1, 2, 3, 0], lines.WorstFirst().Select(l => l.CategoryId));
    }
}
