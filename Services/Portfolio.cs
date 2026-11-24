using BudgetApp.Data;

namespace BudgetApp.Services;

public record Position(
    string Symbol, string Currency, decimal Shares, decimal Invested, decimal Acb, decimal? Price, DateOnly? PriceAsOf,
    decimal? MarketValue, decimal? Unrealized, decimal? UnrealizedPct, decimal Realized, double? AnnualizedReturn, DateOnly FirstTrade)
{
    public decimal AcbPerShare => Shares > 0 ? Acb / Shares : 0;
}

public record TradeView(StockTrade Trade, decimal? CurrentPrice, decimal? ChangePct, double Years, double? PerYear)
{
    public decimal Total => Trade.Quantity * Trade.Price + (Trade.Side == TradeSide.Buy ? Trade.Fees : -Trade.Fees);
}

public static class Portfolio
{
    /// <summary>Positions per symbol using average cost (ACB), as CRA uses for Canadian capital gains.</summary>
    public static List<Position> Positions(IEnumerable<StockTrade> trades, IReadOnlyDictionary<string, SymbolPrice> prices, DateOnly today)
    {
        var result = new List<Position>();
        foreach (var g in trades.GroupBy(t => t.Symbol))
        {
            decimal shares = 0, acb = 0, realized = 0, invested = 0;
            var flows = new List<(DateOnly Date, double Amount)>();
            foreach (var t in g.OrderBy(t => t.TradeDate).ThenBy(t => t.Side).ThenBy(t => t.Id))
            {
                if (t.Side == TradeSide.Buy)
                {
                    var cost = t.Quantity * t.Price + t.Fees;
                    shares += t.Quantity; acb += cost; invested += cost;
                    flows.Add((t.TradeDate, -(double)cost));
                }
                else
                {
                    var proceeds = t.Quantity * t.Price - t.Fees;
                    var costOut = shares > 0 ? acb / shares * Math.Min(t.Quantity, shares) : 0;
                    realized += proceeds - costOut;
                    acb -= costOut; shares -= t.Quantity;
                    if (shares <= 0.000001m) { shares = 0; acb = 0; }
                    flows.Add((t.TradeDate, (double)proceeds));
                }
            }

            var p = prices.GetValueOrDefault(g.Key);
            decimal? mv = shares == 0 ? 0 : p is null ? null : shares * p.Price;
            decimal? unrealized = mv - acb;
            double? annual = null;
            if (mv is { } value)
            {
                if (value > 0) flows.Add((today, (double)value));
                annual = Xirr(flows);
            }

            result.Add(new Position(g.Key, g.First().Currency, shares, invested, acb, p?.Price, p?.AsOf, mv, unrealized,
                acb > 0 && unrealized is { } u ? u / acb : null, realized, annual, g.Min(t => t.TradeDate)));
        }
        return result.OrderByDescending(r => r.Shares > 0).ThenBy(r => r.Symbol).ToList();
    }

    /// <summary>How much the price has moved since each trade, overall and per year (compound).</summary>
    public static TradeView View(StockTrade t, IReadOnlyDictionary<string, SymbolPrice> prices, DateOnly today)
    {
        var years = (today.DayNumber - t.TradeDate.DayNumber) / 365.25;
        if (prices.GetValueOrDefault(t.Symbol) is not { } p || t.Price <= 0) return new(t, null, null, years, null);
        var ratio = p.Price / t.Price;
        // Annualizing anything under ~3 months exaggerates wildly, so skip it.
        double? perYear = years >= 0.25 ? Math.Pow((double)ratio, 1 / years) - 1 : null;
        return new(t, p.Price, ratio - 1, years, perYear);
    }

    /// <summary>Money-weighted annual return of dated cash flows (Excel's XIRR), or null if it can't be determined.</summary>
    public static double? Xirr(List<(DateOnly Date, double Amount)> flows)
    {
        if (flows.Count < 2 || !flows.Any(f => f.Amount < 0) || !flows.Any(f => f.Amount > 0)) return null;
        var start = flows.Min(f => f.Date.DayNumber);
        if (flows.Max(f => f.Date.DayNumber) - start < 90) return null;

        double Npv(double r) => flows.Sum(f => f.Amount / Math.Pow(1 + r, (f.Date.DayNumber - start) / 365.0));
        double lo = -0.9999, hi = 1;
        while (Npv(hi) > 0 && hi < 1e6) hi *= 2;
        if (Math.Sign(Npv(lo)) == Math.Sign(Npv(hi))) return null;
        for (int i = 0; i < 200; i++)
        {
            var mid = (lo + hi) / 2;
            if (Math.Sign(Npv(mid)) == Math.Sign(Npv(lo))) lo = mid; else hi = mid;
        }
        return (lo + hi) / 2;
    }
}
