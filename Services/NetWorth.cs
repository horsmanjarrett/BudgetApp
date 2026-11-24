using BudgetApp.Data;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Services;

/// <summary>One thing you own or owe, valued on a date. Liabilities are positive amounts owed.</summary>
public record WorthItem(string Name, string Group, Owner Owner, bool IsLiability, decimal Value, string? Note = null);

public record WorthPoint(DateOnly Date, decimal Assets, decimal Liabilities)
{
    public decimal Net => Assets - Liabilities;
}

/// <summary>
/// Net worth = account balances + stocks + manual assets (house, car) − credit cards − mortgage − manual debts.
/// The mortgage comes from the Mortgage page; an imported mortgage account is skipped when one is set up there.
/// </summary>
public class NetWorthCalculator
{
    readonly List<Account> _accounts;
    readonly List<TxRow> _rows;
    readonly Mortgage? _mortgage;
    readonly Schedule? _fromTermStart, _fromStatement;
    readonly List<StockTrade> _trades;
    readonly Dictionary<string, SymbolPrice> _prices;
    readonly List<ManualAsset> _manual;
    readonly Dictionary<int, List<TxRow>> _byAccount;
    readonly DateOnly _firstTxn;

    NetWorthCalculator(List<Account> accounts, List<TxRow> rows, Mortgage? mortgage, List<StockTrade> trades,
        Dictionary<string, SymbolPrice> prices, List<ManualAsset> manual)
    {
        (_accounts, _rows, _mortgage, _trades, _prices, _manual) = (accounts, rows, mortgage, trades, prices, manual);
        // Charts ask for many dates; split the rows by account once rather than scanning them all for every account and date.
        _byAccount = rows.GroupBy(r => r.AccountId).ToDictionary(g => g.Key, g => g.ToList());
        _firstTxn = rows.Count == 0 ? DateOnly.MaxValue : rows.Min(r => r.Date);
        _fromTermStart = mortgage is null ? null : MortgageMath.Project(mortgage, fromTermStart: true);
        _fromStatement = mortgage is null ? null : MortgageMath.Project(mortgage);
    }

    /// <param name="rows">Every transaction row, when the caller already has them (saves loading them twice).</param>
    public static async Task<NetWorthCalculator> LoadAsync(BudgetDb db, List<TxRow>? rows = null) => new(
        await db.Accounts.AsNoTracking().ToListAsync(),
        rows ?? await Reporting.LoadRowsAsync(db, null, null),
        await db.Mortgages.AsNoTracking().OrderBy(m => m.Id).FirstOrDefaultAsync(),
        await db.StockTrades.AsNoTracking().ToListAsync(),
        await db.SymbolPrices.AsNoTracking().ToDictionaryAsync(p => p.Symbol),
        await db.ManualAssets.AsNoTracking().Include(a => a.Values).Where(a => !a.Archived).ToListAsync());

    public List<WorthItem> ItemsOn(DateOnly d)
    {
        var items = new List<WorthItem>();
        foreach (var a in _accounts.Where(a => a.IncludeInNetWorth))
        {
            if (a.Role == AccountRole.Mortgage && _mortgage is not null) continue;
            if (d < _firstTxn && a.KnownBalance is null) continue;
            var balance = Reporting.BalanceOn(_byAccount.GetValueOrDefault(a.Id) ?? [], a, d);
            var note = a.KnownBalance is null ? "no known balance; starts at $0" : null;
            var group = a.Role switch
            {
                AccountRole.CreditCard => "Credit cards",
                AccountRole.Mortgage => "Mortgage",
                AccountRole.Investment => "Investments",
                AccountRole.Savings => "Savings",
                _ => "Bank accounts",
            };
            // Cards and loans normally have a negative balance: that's money owed.
            if (balance < 0 || a.Role is AccountRole.CreditCard or AccountRole.Mortgage)
                items.Add(new(a.Name, group, a.Owner, true, -balance, note));
            else
                items.Add(new(a.Name, group, a.Owner, false, balance, note));
        }

        if (_mortgage is not null && _fromTermStart is not null && _fromStatement is not null && d >= _mortgage.TermStartDate)
        {
            // Use the statement balance as the anchor once we're past it.
            var s = _mortgage.KnownBalanceDate is { } kd && d >= kd ? _fromStatement : _fromTermStart;
            items.Add(new(_mortgage.Name, "Mortgage", Owner.Joint, true, Math.Round(s.BalanceOn(d), 2), "projected from your mortgage details"));
        }

        var held = _trades.Where(t => t.TradeDate <= d).ToList();
        if (held.Count > 0)
            foreach (var p in Portfolio.Positions(held, _prices, d).Where(p => p.Shares > 0))
                items.Add(new(p.Symbol, "Stocks", Owner.Joint, false, p.MarketValue ?? p.Acb,
                    p.MarketValue is null ? "no price; at cost" : $"at today's price{(p.Currency != "CAD" ? $" ({p.Currency})" : "")}"));

        foreach (var m in _manual)
            if (m.Values.Where(v => v.Date <= d).OrderBy(v => v.Date).LastOrDefault() is { } v)
                items.Add(new(m.Name, m.IsLiability ? "Other debts" : "Property & other", m.Owner, m.IsLiability, v.Value, $"as of {v.Date:MMM d, yyyy}"));

        return items;
    }

    public WorthPoint PointOn(DateOnly d, Func<WorthItem, bool>? filter = null)
    {
        var items = ItemsOn(d).Where(filter ?? (_ => true)).ToList();
        return new(d, items.Where(i => !i.IsLiability).Sum(i => i.Value), items.Where(i => i.IsLiability).Sum(i => i.Value));
    }

    /// <summary>
    /// Where the history chart starts: the first date every part has a value (accounts, mortgage, each manual item),
    /// so the line doesn't jump when, say, the house is first given a value. Older values for an item reach further back.
    /// </summary>
    public DateOnly FirstDate()
    {
        var dates = new List<DateOnly>();
        if (_rows.Count > 0) dates.Add(_firstTxn);
        if (_mortgage is not null) dates.Add(_mortgage.TermStartDate);
        dates.AddRange(_manual.Where(m => m.Values.Count > 0).Select(m => m.Values.Min(v => v.Date)));
        return dates.Count > 0 ? dates.Max() : Clock.Today;
    }
}
