namespace BudgetApp.Tests;

public class HistoryTests
{
    static TxRow Spend(DateOnly d, decimal amount, string category, int categoryId, string merchant = "", int account = 1) =>
        new(Random.Shared.Next(), d, merchant, account, "Chequing", -amount, categoryId, category, CategoryKind.Expense, merchant);
    static TxRow Pay(DateOnly d, decimal amount, string merchant = "EMPLOYER") =>
        new(Random.Shared.Next(), d, merchant, 1, "Chequing", amount, 9, "Paycheque", CategoryKind.Income, merchant);
    static Period Month(int y, int m) => new(new DateOnly(y, m, 1), new DateOnly(y, m, DateTime.DaysInMonth(y, m)), $"{y}-{m}");

    [Fact]
    public void Year_over_year_compares_the_same_dates_a_year_apart()
    {
        TxRow[] rows =
        [
            Spend(new(2025, 3, 5), 100, "Groceries", 1), Spend(new(2026, 3, 5), 114, "Groceries", 1),
            Spend(new(2025, 3, 9), 50, "Dining", 2), Spend(new(2026, 3, 9), 80, "Dining", 2),
            Spend(new(2026, 3, 20), 40, "Kids", 3),
            Spend(new(2025, 6, 1), 999, "Groceries", 1), // outside the range
        ];
        var lines = History.YearOverYear(rows, new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 31));
        Assert.Equal(["Kids", "Dining", "Groceries"], lines.Select(l => l.Name)); // biggest change first
        var g = lines.Single(l => l.Name == "Groceries");
        Assert.Equal((114m, 100m, 0.14), (g.ThisPeriod, g.LastPeriod, Math.Round(g.ChangePct!.Value, 2)));
        Assert.Null(lines.Single(l => l.Name == "Kids").ChangePct); // new this year
    }

    [Fact]
    public void Fixed_vs_flexible_splits_recurring_bills_from_the_rest()
    {
        var d = new DateOnly(2026, 4, 10);
        TxRow[] rows = [Pay(d, 4000), Spend(d, 1500, "Mortgage", 1, "RBC MTG"), Spend(d, 120, "Utilities", 2, "ENBRIDGE"), Spend(d, 600, "Groceries", 3, "NO FRILLS")];
        var m = Assert.Single(History.FixedVsFlexible(rows, [Month(2026, 4)], new HashSet<(int, string)> { (1, "RBC MTG"), (1, "ENBRIDGE") }));
        Assert.Equal((4000m, 1620m, 600m, 0.405), (m.Income, m.Fixed, m.Flexible, Math.Round(m.FixedShare!.Value, 3)));
    }

    [Fact]
    public void Bill_history_finds_price_changes_but_not_for_bills_that_always_vary()
    {
        TxRow Charge(int month, decimal amount, string merchant) => Spend(new DateOnly(2026, month, 9), amount, "Subscriptions", 1, merchant);
        TxRow[] rows = [Charge(1, 18.99m, "NETFLIX"), Charge(2, 18.99m, "NETFLIX"), Charge(3, 20.99m, "NETFLIX"), Charge(4, 20.99m, "NETFLIX"),
                        Charge(1, 120, "ENBRIDGE"), Charge(2, 140, "ENBRIDGE"), Charge(3, 90, "ENBRIDGE")];
        RecurringItem[] bills =
        [
            new() { Id = 1, Name = "Netflix", AccountId = 1, MerchantKey = "NETFLIX", Status = RecurringStatus.Confirmed },
            new() { Id = 2, Name = "Enbridge", AccountId = 1, MerchantKey = "ENBRIDGE", Variable = true, Status = RecurringStatus.Confirmed },
        ];
        var h = History.BillPrices(rows, bills, new DateOnly(2026, 4, 30));
        var netflix = h.Single(b => b.Name == "Netflix");
        Assert.Equal(new PriceChange(new DateOnly(2026, 3, 9), 18.99m, 20.99m), Assert.Single(netflix.Changes));
        Assert.Equal((18.99m, 20.99m, 79.96m), (netflix.First, netflix.Latest, netflix.LastYear));
        Assert.Empty(h.Single(b => b.Name == "Enbridge").Changes);
    }

    [Fact]
    public void Portfolio_history_tracks_money_put_in_and_market_value()
    {
        StockTrade[] trades =
        [
            new() { Id = 1, Symbol = "XEQT.TO", TradeDate = new(2026, 1, 10), Side = TradeSide.Buy, Quantity = 10, Price = 30, Fees = 5 },
            new() { Id = 2, Symbol = "XEQT.TO", TradeDate = new(2026, 3, 10), Side = TradeSide.Sell, Quantity = 4, Price = 35, Fees = 5 },
        ];
        decimal? Close(string s, DateOnly d) => d.Month switch { 1 => 31, 2 => 33, _ => null };
        var points = History.PortfolioHistory(trades, [new(2026, 1, 31), new(2026, 2, 28), new(2026, 3, 31)], Close);
        Assert.Equal([(305m, 310m), (305m, 330m), (170m, 210m)], points.Select(p => (p.PutIn, p.Value)));
    }

    [Fact]
    public void Seasonal_averages_each_calendar_month_over_the_years_covered()
    {
        var months = Enumerable.Range(0, 24).Select(i => Month(2024 + i / 12, i % 12 + 1)).ToList();
        var rows = new List<TxRow>
        {
            Spend(new(2024, 1, 15), 200, "Utilities", 1), Spend(new(2025, 1, 15), 300, "Utilities", 1), // Januaries
            Spend(new(2024, 7, 15), 50, "Utilities", 1), // one July, none the next
        };
        var line = Assert.Single(History.Seasonal(rows, months));
        Assert.Equal(250m, line.ByMonth[0]);
        Assert.Equal(25m, line.ByMonth[6]);
        Assert.Equal(0m, line.ByMonth[3]);
    }

    [Fact]
    public void Budget_track_record_counts_over_close_and_under_months()
    {
        var cal = new PeriodCalendar(new PaySchedule(PayFrequency.BiWeekly, new DateOnly(2026, 1, 2), true));
        var months = Enumerable.Range(1, 5).Select(m => Month(2026, m)).ToList();
        decimal[] spent = [500, 950, 1200, 700, 880];
        var rows = spent.Select((s, i) => Spend(new DateOnly(2026, i + 1, 10), s, "Groceries", 1)).ToList();
        var budget = new CategoryBudget { CategoryId = 1, Amount = 1000, Period = BudgetPeriod.Monthly, Category = new Category { Name = "Groceries" } };

        var r = Assert.Single(History.BudgetTrackRecord(rows, [budget], months, cal));
        Assert.Equal((1, 2, 2), (r.Over, r.Close, r.Under)); // 880 and 950 are past the default 75%
        Assert.Equal(880m, r.Typical);
        Assert.Equal(1000m, r.Suggested); // 80th percentile of 500, 700, 880, 950, 1200 is 1000
    }

    [Fact]
    public void Turnaround_dates_each_expense_by_the_payment_that_finished_paying_it()
    {
        OwedItem E(int day, decimal amount) => new(day, new DateOnly(2026, 5, day), "", 1, "Work", amount, amount);
        PaymentItem P(int month, int day, decimal amount) => new(0, new DateOnly(2026, month, day), "", amount);
        var paid = History.Turnaround([E(1, 100), E(10, 50), E(20, 80)], [P(5, 25, 120), P(6, 4, 30)]);
        Assert.Equal([(1, 24), (10, 25)], paid.Select(p => (p.Expense.Date.Day, p.Days))); // the third is still owed
    }

    [Fact]
    public void Percentiles_interpolate()
    {
        Assert.Equal(14m, History.Percentile([10, 20, 30, 40, 11, 12, 14], 0.5m)); // the middle of 7
        Assert.Equal(25m, History.Percentile([10, 20, 30, 40], 0.5m));             // halfway between 20 and 30
    }
}
