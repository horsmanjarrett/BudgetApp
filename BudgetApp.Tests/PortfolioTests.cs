namespace BudgetApp.Tests;

public class PortfolioTests
{
    static DateOnly D(int y, int m, int d) => new(y, m, d);
    static int _id;

    static StockTrade Trade(TradeSide side, DateOnly date, decimal qty, decimal price, decimal fees = 10, string symbol = "RY.TO") =>
        new() { Id = ++_id, Symbol = symbol, Side = side, TradeDate = date, Quantity = qty, Price = price, Fees = fees };

    static Dictionary<string, SymbolPrice> Price(decimal price, string symbol = "RY.TO") =>
        new() { [symbol] = new SymbolPrice { Symbol = symbol, Price = price, AsOf = D(2026, 10, 29) } };

    [Fact]
    public void Uses_average_cost_including_fees_and_books_gains_on_sales()
    {
        StockTrade[] trades = [Trade(TradeSide.Buy, D(2025, 1, 10), 10, 100), Trade(TradeSide.Buy, D(2025, 6, 10), 10, 120), Trade(TradeSide.Sell, D(2026, 2, 1), 5, 150)];

        var p = Assert.Single(Portfolio.Positions(trades, Price(130), D(2026, 10, 29)));

        Assert.Equal((15m, 1665m, 111m, 185m, 2220m), (p.Shares, p.Acb, p.AcbPerShare, p.Realized, p.Invested));
        Assert.Equal((1950m, 285m), (p.MarketValue, p.Unrealized));
        Assert.Equal(285m / 1665m, p.UnrealizedPct);
        Assert.NotNull(p.AnnualizedReturn);
    }

    [Fact]
    public void Selling_everything_leaves_no_cost_and_a_zero_value()
    {
        StockTrade[] trades = [Trade(TradeSide.Buy, D(2025, 1, 10), 10, 100), Trade(TradeSide.Sell, D(2026, 1, 10), 10, 90)];
        var p = Assert.Single(Portfolio.Positions(trades, Price(500), D(2026, 10, 29)));
        Assert.Equal((0m, 0m, 0m, -120m), (p.Shares, p.Acb, p.MarketValue!.Value, p.Realized));
    }

    [Fact]
    public void Without_a_price_there_is_no_market_value_and_open_positions_come_first()
    {
        StockTrade[] trades = [Trade(TradeSide.Buy, D(2025, 1, 10), 10, 100, symbol: "AAA"), Trade(TradeSide.Sell, D(2025, 2, 10), 10, 100, symbol: "AAA"),
                               Trade(TradeSide.Buy, D(2025, 1, 10), 5, 50, symbol: "ZZZ")];
        var positions = Portfolio.Positions(trades, new Dictionary<string, SymbolPrice>(), D(2026, 10, 29));
        Assert.Equal(["ZZZ", "AAA"], positions.Select(p => p.Symbol));
        Assert.Null(positions[0].MarketValue);
    }

    [Fact]
    public void Annual_return_matches_excel_xirr()
    {
        Assert.Equal(0.10, Portfolio.Xirr([(D(2025, 1, 1), -1000), (D(2026, 1, 1), 1100)])!.Value, 4);
        Assert.Null(Portfolio.Xirr([(D(2026, 1, 1), -1000), (D(2026, 2, 1), 1100)]));   // too short to annualize
        Assert.Null(Portfolio.Xirr([(D(2025, 1, 1), -1000), (D(2026, 1, 1), -100)]));   // never any money back
    }

    [Fact]
    public void A_trade_view_shows_the_move_since_it_was_made()
    {
        var old = Portfolio.View(Trade(TradeSide.Buy, D(2025, 10, 29), 1, 100), Price(200), D(2026, 10, 29));
        Assert.Equal(1m, old.ChangePct);
        Assert.Equal(1.0, old.PerYear!.Value, 2);

        var recent = Portfolio.View(Trade(TradeSide.Buy, D(2026, 10, 1), 1, 100), Price(110), D(2026, 10, 29));
        Assert.Null(recent.PerYear);
        Assert.Equal(110m, recent.Total);   // 1 share at $100 plus $10 fee
    }

    [Fact]
    public void Each_trade_counts_its_fees_in_its_cost_and_gain()
    {
        StockTrade[] trades = [Trade(TradeSide.Buy, D(2025, 1, 10), 10, 100), Trade(TradeSide.Buy, D(2025, 6, 10), 10, 120), Trade(TradeSide.Sell, D(2026, 2, 1), 5, 150)];

        var lines = Assert.Single(Portfolio.Positions(trades, Price(130), D(2026, 10, 29))).Trades;

        // Buy 10 at $100 + $10 fee: $101 a share; worth $1,300 now, so $290 up on the $1,010 it cost.
        Assert.Equal((101m, 1010m, 1300m, 290m), (lines[0].PerShare, lines[0].Total, lines[0].Value, lines[0].Gain));
        Assert.NotNull(lines[0].PerYear);
        // Sell 5 at $150 less $10: $148 a share; the 5 shares sold cost the $111 average (fees included), so $185 gained.
        Assert.Equal((148m, 740m, 185m), (lines[2].PerShare, lines[2].Total, lines[2].Gain));
        Assert.Null(lines[2].Value);
    }
}
