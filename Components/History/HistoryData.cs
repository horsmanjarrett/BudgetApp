using BudgetApp.Data;
using BudgetApp.Services;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Components.History;

/// <summary>Everything the History reports read, loaded once when the page opens.</summary>
public sealed class HistoryData
{
    /// <summary>Every transaction as recorded (for account balances).</summary>
    public required List<TxRow> RawRows { get; init; }
    /// <summary>For money in and out: card purchases count when made, so card payments are left out (see Reporting.CountCardPurchases).</summary>
    public required List<TxRow> Rows { get; init; }
    public required List<Account> Accounts { get; init; }
    public required List<Category> Categories { get; init; }
    public required Dictionary<int, string> Colors { get; init; }
    public required List<RecurringItem> Recurring { get; init; }
    public required List<CategoryBudget> Budgets { get; init; }
    public required PeriodCalendar Calendar { get; init; }
    public required People People { get; init; }
    public required Mortgage? Mortgage { get; init; }
    public required NetWorthCalculator Worth { get; init; }
    public required List<StockTrade> Trades { get; init; }
    public required List<PayerStatus> Payers { get; init; }

    public DateOnly First => RawRows.Count == 0 ? Clock.Today : RawRows.Min(r => r.Date);

    /// <summary>Recurring bills (not paycheques), by account and merchant.</summary>
    public HashSet<(int AccountId, string MerchantKey)> BillKeys =>
        Recurring.Where(r => !r.MoneyIn && r.Status != RecurringStatus.Dismissed).Select(r => (r.AccountId, r.MerchantKey)).ToHashSet();

    /// <summary>Calendar months from the first transaction's month to this month.</summary>
    public List<Period> AllMonths => Calendar.Buckets(PeriodType.Monthly, new DateOnly(First.Year, First.Month, 1), Clock.Today);

    /// <summary>The last <paramref name="count"/> calendar months up to this one.</summary>
    public List<Period> LastMonths(int count) => AllMonths.TakeLast(count).ToList();

    public string ColorFor(int categoryId) => Colors.GetValueOrDefault(categoryId) ?? CategoryColors.Uncategorized;

    public static async Task<HistoryData> LoadAsync(BudgetDb db)
    {
        var accounts = await db.Accounts.AsNoTracking().OrderBy(a => a.Name).ToListAsync();
        var raw = await Reporting.LoadRowsAsync(db, null, null);
        var hasCard = accounts.Any(a => a.Role == AccountRole.CreditCard) && raw.Any(r => accounts.Any(a => a.Id == r.AccountId && a.Role == AccountRole.CreditCard));
        return new HistoryData
        {
            RawRows = raw,
            Rows = Reporting.CountCardPurchases(raw, hasCard),
            Accounts = accounts,
            Categories = await db.Categories.AsNoTracking().OrderBy(c => c.Name).ToListAsync(),
            Colors = await CategoryColors.LoadAsync(db),
            Recurring = await db.RecurringItems.AsNoTracking().Include(r => r.Account).ToListAsync(),
            Budgets = await db.CategoryBudgets.AsNoTracking().Include(b => b.Category).ToListAsync(),
            Calendar = new PeriodCalendar(await PaySchedule.LoadAsync(db)),
            People = await People.LoadAsync(db),
            Mortgage = await db.Mortgages.AsNoTracking().OrderBy(m => m.Id).FirstOrDefaultAsync() is { } m ? MortgageMath.Tidy(m) : null,
            Worth = await NetWorthCalculator.LoadAsync(db, raw),
            Trades = await db.StockTrades.AsNoTracking().ToListAsync(),
            Payers = await Reimbursements.StatusAsync(db),
        };
    }
}
