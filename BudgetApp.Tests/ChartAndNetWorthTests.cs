using System.Text.Json;
using BudgetApp.Components.Charts;

namespace BudgetApp.Tests;

public class ChartAndNetWorthTests
{
    [Fact]
    public void Axis_ticks_land_on_round_numbers()
    {
        Assert.Equal([0, 250, 500, 750, 1000], ChartMath.NiceTicks(0, 950));
        Assert.Equal([-2000, 0, 2000, 4000, 6000], ChartMath.NiceTicks(-1500, 5200));
    }

    [Theory]
    [InlineData(350, "$350")]
    [InlineData(1234, "$1.2k")]
    [InlineData(15000, "$15k")]
    [InlineData(2_500_000, "$2.5M")]
    [InlineData(-4200, "-$4.2k")]
    public void Axis_money_is_short(double value, string text) => Assert.Equal(text, ChartMath.ShortMoney(value));

    [Fact]
    public void Svg_numbers_always_use_a_dot()
    {
        var culture = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("fr-CA");
            Assert.Equal("1234.57", ChartMath.F(1234.5678));
        }
        finally { Thread.CurrentThread.CurrentCulture = culture; }
    }

    [Fact]
    public void Hover_box_data_survives_quotes_and_symbols()
    {
        var json = ChartMath.Tip("Sat \"Nov\" 28 · forecast", [("Projected", "$7,752.46"), ("+ 3 more", "")]);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("Sat \"Nov\" 28 · forecast", doc.RootElement.GetProperty("t").GetString());
        Assert.Equal([["Projected", "$7,752.46"], ["+ 3 more", ""]],
            doc.RootElement.GetProperty("r").EnumerateArray().Select(r => r.EnumerateArray().Select(c => c.GetString()!).ToArray()));
    }

    static readonly Account Anchored = new() { Id = 1, Name = "Chequing", KnownBalance = 1000, KnownBalanceDate = new(2026, 10, 1) };

    static TxRow Row(int accountId, DateOnly date, decimal amount) =>
        new(0, date, "x", accountId, "a", amount, null, null, null, "X");

    [Fact]
    public void A_balance_is_anchored_on_the_known_statement_balance()
    {
        TxRow[] rows = [Row(1, new(2026, 9, 20), -100), Row(1, new(2026, 10, 5), 50), Row(1, new(2026, 10, 20), -30), Row(2, new(2026, 10, 5), 999)];

        Assert.Equal(1100m, Reporting.BalanceOn(rows, Anchored, new(2026, 9, 15)));
        Assert.Equal(1050m, Reporting.BalanceOn(rows, Anchored, new(2026, 10, 10)));
        Assert.Equal(1020m, Reporting.BalanceOn(rows, Anchored, new(2026, 10, 31)));
        foreach (var day in new DateOnly[] { new(2026, 9, 15), new(2026, 10, 10), new(2026, 10, 31) })
            Assert.Equal(Reporting.DailyBalances(rows, [Anchored], day, day)[0].Balance, Reporting.BalanceOn(rows, Anchored, day));

        var unanchored = new Account { Id = 2 };
        Assert.Equal(999m, Reporting.BalanceOn(rows, unanchored, new(2026, 10, 31)));
    }

    [Fact]
    public async Task Net_worth_adds_accounts_and_property_and_subtracts_cards()
    {
        using var test = new TestDb();
        var chequing = test.Add(new Account { Name = "Chequing", KnownBalance = 1000, KnownBalanceDate = new(2026, 10, 1) });
        var visa = test.Add(new Account { Name = "VISA", Role = AccountRole.CreditCard });
        test.Add(new Account { Name = "Old savings", IncludeInNetWorth = false, KnownBalance = 5000, KnownBalanceDate = new(2026, 1, 1) });
        test.Txn(chequing, new(2026, 10, 5), 50, "DEPOSIT");
        test.Txn(visa, new(2026, 10, 6), -200, "AMAZON");
        test.Add(new ManualAsset { Name = "House", Values = [new() { Date = new(2026, 1, 1), Value = 400_000 }, new() { Date = new(2026, 9, 1), Value = 410_000 }] });

        await using var db = test.New();
        var worth = await NetWorthCalculator.LoadAsync(db);
        var items = worth.ItemsOn(new(2026, 10, 31));

        Assert.Equal([("Chequing", false, 1050m), ("VISA", true, 200m), ("House", false, 410_000m)], items.Select(i => (i.Name, i.IsLiability, i.Value)));
        var point = worth.PointOn(new(2026, 10, 31));
        Assert.Equal(1050m + 410_000m - 200m, point.Assets - point.Liabilities);
        Assert.Equal(new DateOnly(2026, 10, 5), worth.FirstDate());   // when the first transaction lets every part have a value

        // Rows the caller already has give the same answer without loading them again.
        var rows = await Reporting.LoadRowsAsync(db, null, null);
        Assert.Equal(items, (await NetWorthCalculator.LoadAsync(db, rows)).ItemsOn(new(2026, 10, 31)));
    }
}
