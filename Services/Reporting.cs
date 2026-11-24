using System.Globalization;
using BudgetApp.Data;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Services;

public static class Fmt
{
    static readonly CultureInfo Ca = CultureInfo.GetCultureInfo("en-CA");
    public static string Money(decimal v) => v.ToString("C2", Ca);
    public static string Money(decimal? v) => v is null ? "—" : Money(v.Value);
    public static string Pct(double? v) => v is null || double.IsNaN(v.Value) ? "—" : v.Value.ToString("+0.0%;-0.0%;0.0%", Ca);
    public static string Pct(decimal? v) => Pct((double?)v);
    public static string Month(int year, int month) => new DateTime(year, month, 1).ToString("MMM yyyy", Ca);

    /// <summary>The value without trailing zeros (the database keeps 4 decimals), so inputs show 4.79, not 4.7900.</summary>
    public static decimal Plain(decimal v) => v / 1.0000000000000000000000000000m;

    public static string Kind(CategoryKind? k) => k switch
    {
        CategoryKind.Expense => "Spending",
        CategoryKind.Income => "Income",
        CategoryKind.Savings => "Savings",
        CategoryKind.Transfer => "Transfers",
        _ => "",
    };

    /// <summary>Income minus spending: "▲ Left over" or "▼ Under water", with matching colour and amount.</summary>
    public static string NetLabel(decimal net) => net >= 0 ? "▲ Left over" : "▼ Under water";
    public static string NetCss(decimal net) => net >= 0 ? "text-success" : "text-danger";
    public static string NetMoney(decimal net) => $"{(net >= 0 ? "▲" : "▼")} {Money(net)}";
}

public record TxRow(int Id, DateOnly Date, string Description, int AccountId, string Account, decimal Amount,
    int? CategoryId, string? CategoryName, CategoryKind? Kind, string MerchantKey, Owner Owner = Owner.Joint, TaxTag TaxTag = TaxTag.None,
    CategoryRole Role = CategoryRole.None);

public static class Reporting
{
    /// <summary>One row per transaction, or one row per split part for split transactions.</summary>
    public static async Task<List<TxRow>> LoadRowsAsync(BudgetDb db, DateOnly? from, DateOnly? to)
    {
        var q = db.Transactions.AsQueryable();
        if (from is { } f) q = q.Where(t => t.Date >= f);
        if (to is { } e) q = q.Where(t => t.Date <= e);

        var whole = await q.Where(t => !t.Splits.Any())
            .Select(t => new TxRow(t.Id, t.Date, t.Description, t.AccountId, t.Account.Name, t.Amount,
                t.CategoryId, t.Category!.Name, (CategoryKind?)t.Category!.Kind, t.MerchantKey,
                t.Owner ?? t.Account.Owner, (TaxTag?)t.Category!.TaxTag ?? TaxTag.None, (CategoryRole?)t.Category!.Role ?? CategoryRole.None))
            .ToListAsync();
        // From the split side, so it's a plain join (no SQL Server-only APPLY; the tests' SQLite database runs it too).
        var s = db.TransactionSplits.AsQueryable();
        if (from is { } sf) s = s.Where(x => x.Transaction.Date >= sf);
        if (to is { } se) s = s.Where(x => x.Transaction.Date <= se);
        var parts = await s.Select(x => new TxRow(x.TransactionId, x.Transaction.Date,
                x.Transaction.Description + " [split" + (x.Note != null ? ": " + x.Note : "") + "]",
                x.Transaction.AccountId, x.Transaction.Account.Name, x.Amount, x.CategoryId, x.Category!.Name, (CategoryKind?)x.Category!.Kind, x.Transaction.MerchantKey,
                x.Transaction.Owner ?? x.Transaction.Account.Owner, (TaxTag?)x.Category!.TaxTag ?? TaxTag.None, (CategoryRole?)x.Category!.Role ?? CategoryRole.None))
            .ToListAsync();
        return [.. whole, .. parts];
    }

    // Uncategorized money counts as income or spending by its sign; transfers and savings count as neither.
    public static decimal MoneyIn(IEnumerable<TxRow> rows) => rows.Where(IsIncome).Sum(r => r.Amount);

    public static bool IsIncome(TxRow r) => r.Kind == CategoryKind.Income || (r.Kind is null && r.Amount > 0);

    public static decimal MoneyOut(IEnumerable<TxRow> rows) => -rows.Where(IsSpending).Sum(r => r.Amount);

    /// <summary>
    /// With a credit card's own transactions included, its purchases are the spending (counted the day you buy), and paying
    /// the card off from chequing just moves money between your accounts, so the payments (both sides) are left out.
    /// Without the card included, the payment is the only sign of that spending, so it stays.
    /// </summary>
    public static List<TxRow> CountCardPurchases(IEnumerable<TxRow> rows, bool cardIncluded) =>
        cardIncluded ? rows.Where(r => r.Role != CategoryRole.CardPayment).ToList() : rows.ToList();

    public static bool IsSpending(TxRow r) => r.Kind == CategoryKind.Expense || (r.Kind is null && r.Amount < 0);

    /// <summary>False for rows in savings, TFSA or RRSP accounts: money moving around inside them isn't new saving.</summary>
    public static bool FromEveryday(TxRow r, IReadOnlyDictionary<int, Account> accounts) =>
        !(accounts.TryGetValue(r.AccountId, out var a) && AccountRoles.IsSavings(a.Role));

    /// <summary>
    /// Money moved into savings, TFSA, RRSP or investments (net of withdrawals), counted on the sending side only
    /// so a transfer seen in both the chequing and the TFSA statement isn't counted twice.
    /// </summary>
    public static decimal ToSavings(IEnumerable<TxRow> rows, IReadOnlyDictionary<int, Account> accounts) =>
        -rows.Where(r => r.Kind == CategoryKind.Savings && FromEveryday(r, accounts)).Sum(r => r.Amount);

    /// <summary>
    /// End-of-day combined balance of the given accounts for each day from..to. Uses every transaction (not just the
    /// filtered ones) and each account's known balance as an anchor; without one, an account starts at $0.
    /// </summary>
    public static List<(DateOnly Date, decimal Balance)> DailyBalances(IEnumerable<TxRow> allRows, IEnumerable<Account> accounts, DateOnly from, DateOnly to)
    {
        var total = new decimal[Math.Max(0, to.DayNumber - from.DayNumber + 1)];
        foreach (var a in accounts)
        {
            var byDay = allRows.Where(r => r.AccountId == a.Id).GroupBy(r => r.Date).ToDictionary(g => g.Key, g => g.Sum(r => r.Amount));
            // Balance(d) = known + (everything up to d) − (everything up to the known date).
            decimal UpTo(DateOnly d) => byDay.Where(kv => kv.Key <= d).Sum(kv => kv.Value);
            var offset = a.KnownBalance is { } known && a.KnownBalanceDate is { } kd ? known - UpTo(kd) : 0;
            var running = offset + UpTo(from.AddDays(-1));
            for (var i = 0; i < total.Length; i++)
            {
                running += byDay.GetValueOrDefault(from.AddDays(i));
                total[i] += running;
            }
        }
        return total.Select((b, i) => (from.AddDays(i), b)).ToList();
    }

    /// <summary>End-of-day balance of one account, anchored on its known balance when it has one.</summary>
    public static decimal BalanceOn(IEnumerable<TxRow> rows, Account a, DateOnly d)
    {
        // Same as DailyBalances for one day: known + (everything up to d) − (everything up to the known date).
        var mine = rows.Where(r => r.AccountId == a.Id).ToList();
        var upTo = mine.Where(r => r.Date <= d).Sum(r => r.Amount);
        return a.KnownBalance is { } known && a.KnownBalanceDate is { } kd ? known + upTo - mine.Where(r => r.Date <= kd).Sum(r => r.Amount) : upTo;
    }

    public static int MonthsSpanned(DateOnly from, DateOnly to) =>
        Math.Max(1, (to.Year - from.Year) * 12 + to.Month - from.Month + 1);

    /// <summary>Spending grouped by category (key = category id, "0" for uncategorized) or merchant, highest first.</summary>
    public static List<Ranked> SpendingRanked(IEnumerable<TxRow> rows, bool byMerchant) => rows.Where(IsSpending)
        .GroupBy(r => byMerchant ? (Key: r.MerchantKey, Name: r.MerchantKey.Length > 0 ? r.MerchantKey : "(no name)")
                                 : (Key: (r.CategoryId ?? 0).ToString(), Name: r.CategoryName ?? "Uncategorized"))
        .Select(g => new Ranked(g.Key.Key, g.Key.Name, -g.Sum(r => r.Amount)))
        .Where(i => i.Amount > 0).OrderByDescending(i => i.Amount).ToList();

    /// <summary>
    /// The largest expense that isn't a regular one. Leaves out recurring items (by account and merchant), the mortgage,
    /// card payments (just other purchases paid in one go), and normal-sized purchases at routine merchants
    /// (see RoutineMerchants), so a weekly grocery shop doesn't count but an unusually big one does.
    /// </summary>
    public static TxRow? BiggestOneOff(IEnumerable<TxRow> rows, IReadOnlySet<(int AccountId, string MerchantKey)> recurring,
        IReadOnlyDictionary<string, decimal> routine) =>
        rows.Where(r => IsSpending(r) && r.Role is not (CategoryRole.Mortgage or CategoryRole.CardPayment)
                        && !recurring.Contains((r.AccountId, r.MerchantKey))
                        && !(routine.TryGetValue(r.MerchantKey, out var usual) && -r.Amount <= usual * 1.5m))
            .MinBy(r => r.Amount);

    /// <summary>Merchants you spend at in at least 4 different months, with their usual (median) purchase.</summary>
    public static Dictionary<string, decimal> RoutineMerchants(IEnumerable<TxRow> rows) => rows.Where(r => IsSpending(r) && r.MerchantKey.Length > 0)
        .GroupBy(r => r.MerchantKey)
        .Where(g => g.Select(r => (r.Date.Year, r.Date.Month)).Distinct().Count() >= 4)
        .ToDictionary(g => g.Key, g =>
        {
            var amounts = g.Select(r => -r.Amount).Order().ToList();
            return amounts[amounts.Count / 2];
        });

    /// <summary>
    /// Totals per category: income first, then spending, uncategorized, savings and transfers, biggest first within each.
    /// Spending shows as a positive amount with its share of all spending; income shows its share of all income.
    /// </summary>
    public static List<CategoryTotal> CategoryTotals(IEnumerable<TxRow> rows)
    {
        var list = rows.ToList();
        var (moneyIn, moneyOut) = (MoneyIn(list), MoneyOut(list));
        return list.GroupBy(r => (Key: r.CategoryId ?? 0, Name: r.CategoryName ?? "Uncategorized", r.Kind))
            .Select(g =>
            {
                var sum = g.Sum(r => r.Amount);
                var total = g.Key.Kind == CategoryKind.Expense || (g.Key.Kind is null && sum < 0) ? -sum : sum;
                double? share = g.Key.Kind switch
                {
                    CategoryKind.Expense or null when moneyOut > 0 && sum < 0 => (double)(-sum / moneyOut),
                    CategoryKind.Income when moneyIn > 0 => (double)(sum / moneyIn),
                    _ => null,
                };
                return new CategoryTotal(g.Key.Key, g.Key.Name, g.Key.Kind, g.Count(), total, share);
            })
            .OrderBy(l => l.Kind switch { CategoryKind.Income => 0, CategoryKind.Expense => 1, null => 2, CategoryKind.Savings => 3, _ => 4 })
            .ThenByDescending(l => l.Total)
            .ToList();
    }

    /// <summary>
    /// Spending split into parts (merchants, or categories) per period, for a stacked bar chart: the biggest parts
    /// overall, the rest folded into "Other". Each part's share is of the total over all periods.
    /// </summary>
    public static Breakdown Breakdown(IEnumerable<TxRow> rows, IReadOnlyList<Period> periods, bool byMerchant, int maxParts = 6) =>
        Breakdown(rows, periods, r => byMerchant
            ? (r.MerchantKey.Length > 0 ? r.MerchantKey : "(no name)", r.MerchantKey.Length > 0 ? r.MerchantKey : "(no name)")
            : ((r.CategoryId ?? 0).ToString(), r.CategoryName ?? "Uncategorized"), maxParts: maxParts);

    /// <summary>
    /// The same, grouped any way (e.g. by person, or bills vs. everything else). With <paramref name="moneyIn"/>, income is
    /// split instead of spending. Parts keep their first-seen name for a key.
    /// </summary>
    public static Breakdown Breakdown(IEnumerable<TxRow> rows, IReadOnlyList<Period> periods, Func<TxRow, (string Key, string Name)> partOf,
        bool moneyIn = false, int maxParts = 6)
    {
        var picked = rows.Where(r => moneyIn ? IsIncome(r) : IsSpending(r)).Select(r => (Row: r, Part: partOf(r))).ToList();
        decimal Value(decimal amount) => moneyIn ? amount : -amount;
        var totals = picked.GroupBy(x => x.Part.Key)
            .Select(g => (Key: g.Key, Name: g.First().Part.Name, Total: Value(g.Sum(x => x.Row.Amount))))
            .Where(t => t.Total > 0).OrderByDescending(t => t.Total).ToList();
        var shown = totals.Count > maxParts ? totals.Take(maxParts - 1).ToList() : totals;
        var keys = shown.Select(t => t.Key).ToHashSet();
        if (totals.Count > shown.Count) shown.Add((OtherKey, "Other", totals.Skip(shown.Count).Sum(t => t.Total)));

        var grand = shown.Sum(t => t.Total);
        var parts = shown.Select(t => new BreakdownPart(t.Key, t.Name, t.Total, grand > 0 ? (double)(t.Total / grand) : 0)).ToList();
        var bars = periods.Select(p =>
        {
            var inPeriod = picked.Where(x => p.Contains(x.Row.Date)).GroupBy(x => keys.Contains(x.Part.Key) ? x.Part.Key : OtherKey)
                .ToDictionary(g => g.Key, g => Value(g.Sum(x => x.Row.Amount)));
            return new BreakdownBar(p, parts.Select(x => Math.Max(0, inPeriod.GetValueOrDefault(x.Key))).ToList());
        }).ToList();
        return new(parts, bars);
    }

    public const string OtherKey = "__other";

    public static bool InGroup(TxRow r, string key, bool byMerchant) => byMerchant ? r.MerchantKey == key : (r.CategoryId ?? 0).ToString() == key;

    /// <summary>
    /// Income and spending per person, and joint spending split by each person's share of income.
    /// Empty when nothing belongs to anyone in particular.
    /// </summary>
    public static OwnerSplit ByOwner(IEnumerable<TxRow> rows, People people, IReadOnlyDictionary<int, Account> accounts)
    {
        var owned = rows.GroupBy(r => r.Owner).ToDictionary(g => g.Key, g => g.ToList());
        if (!owned.Keys.Any(k => k != Owner.Joint)) return new([], 0, null);
        var lines = people.All.Where(p => owned.ContainsKey(p.Owner))
            .Select(p => new OwnerTotals(p.Owner, p.Name, MoneyIn(owned[p.Owner]), MoneyOut(owned[p.Owner]), ToSavings(owned[p.Owner], accounts)))
            .ToList();
        decimal Income(Owner o) => lines.FirstOrDefault(l => l.Owner == o)?.In ?? 0;
        var (a, b) = (Income(Owner.PersonA), Income(Owner.PersonB));
        var joint = lines.FirstOrDefault(l => l.Owner == Owner.Joint)?.Out ?? 0;
        return new(lines, joint, a + b > 0 && joint > 0 ? a / (a + b) : null);
    }
}

/// <summary>One part of a stacked breakdown (a merchant or category) with its total and share over the whole range.</summary>
public record BreakdownPart(string Key, string Name, decimal Total, double Share);

/// <summary>One period's bar: an amount per part, in the same order as Breakdown.Parts.</summary>
public record BreakdownBar(Period Period, IReadOnlyList<decimal> Amounts)
{
    public decimal Total => Amounts.Sum();
}

public record Breakdown(IReadOnlyList<BreakdownPart> Parts, IReadOnlyList<BreakdownBar> Bars)
{
    public decimal Total => Parts.Sum(p => p.Total);
}

/// <summary>A category's total for a range (Key 0 = uncategorized). Share is of all spending, or of all income.</summary>
public record CategoryTotal(int Key, string Name, CategoryKind? Kind, int Count, decimal Total, double? Share);

public record OwnerTotals(Owner Owner, string Name, decimal In, decimal Out, decimal ToSavings)
{
    public decimal Net => In - Out;
}

/// <summary>Per-person totals; ShareA is person A's share of the couple's income, used to split joint spending.</summary>
public record OwnerSplit(IReadOnlyList<OwnerTotals> Lines, decimal Joint, decimal? ShareA);
