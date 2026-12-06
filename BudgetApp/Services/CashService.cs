using BudgetApp.Data;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Services;

/// <summary>
/// Spending paid in cash, which no bank statement shows. Each one is two transactions on the "Cash" account: the cash
/// expense (in its real category, so budgets and reports count it as spent) and a matching "Cash" money in (a transfer,
/// so it isn't counted as income). They cancel out, so the Cash account stays at $0 and no bank balance changes.
/// A cash expense can stand alone, or be the cash part of a card or bank purchase (e.g. $60 on debit plus $40 in cash).
/// </summary>
public static class CashService
{
    public const string AccountName = "Cash";
    const string CategoryName = "Cash";

    /// <summary>A cash expense to add. Amount is what was spent, as a positive number.</summary>
    public record NewCash(DateOnly Date, string Description, decimal Amount, int? CategoryId, Owner? Owner = null, int? CashForId = null);

    /// <summary>Adds the cash expense and its matching money in; returns the expense. Throws if the amount isn't above $0.</summary>
    public static async Task<Transaction> AddAsync(BudgetDb db, NewCash cash)
    {
        if (cash.Amount <= 0) throw new ArgumentException("Enter how much was paid in cash.", nameof(cash));
        var amount = Math.Round(cash.Amount, 2);
        var account = await AccountAsync(db);
        var matchCategory = await CategoryAsync(db);
        var description = cash.Description.Trim();
        var merchant = Merchant.Key(description, "");
        if (cash.CashForId is { } forId)
        {
            var bank = await db.Transactions.AsNoTracking().FirstOrDefaultAsync(t => t.Id == forId)
                       ?? throw new InvalidOperationException("That transaction no longer exists.");
            if (description.Length == 0) description = bank.Description;
            merchant = bank.MerchantKey;
        }
        if (description.Length == 0) description = "Cash";

        var now = DateTime.UtcNow;
        var expense = new Transaction
        {
            Date = cash.Date, Description = Trim(description, 400), MerchantKey = merchant, Amount = -amount, AccountId = account.Id,
            CategoryId = cash.CategoryId, CategorySource = cash.CategoryId is null ? CategorySource.None : CategorySource.Manual,
            NeedsReview = cash.CategoryId is null, Owner = cash.Owner, CashForId = cash.CashForId,
            ImportKey = "CASH-" + Guid.NewGuid().ToString("N"), ImportedAt = now,
        };
        // No merchant name on the match, so "change all from this merchant" and patterns never move it out of Cash.
        var match = new Transaction
        {
            Date = cash.Date, Description = Trim("Cash for " + description, 400), MerchantKey = "", Amount = amount, AccountId = account.Id,
            CategoryId = matchCategory.Id, CategorySource = CategorySource.Manual, Owner = cash.Owner, CashForId = cash.CashForId,
            ImportKey = "CASH-" + Guid.NewGuid().ToString("N"), ImportedAt = now,
        };
        db.Transactions.AddRange(expense, match);
        await db.SaveChangesAsync();
        (expense.CashPairId, match.CashPairId) = (match.Id, expense.Id);
        await db.SaveChangesAsync();
        return expense;
    }

    /// <summary>Removes a cash expense (or its match) together with the other half, receipts and split included.</summary>
    public static async Task DeleteAsync(BudgetDb db, int id)
    {
        var t = await db.Transactions.FirstOrDefaultAsync(x => x.Id == id);
        if (t?.CashPairId is null) throw new InvalidOperationException("Only cash transactions can be removed.");
        var ids = new[] { t.Id, t.CashPairId.Value };
        await db.TransactionSplits.Where(s => ids.Contains(s.TransactionId)).ExecuteDeleteAsync();
        await db.Attachments.Where(a => ids.Contains(a.TransactionId)).ExecuteDeleteAsync();
        await db.Transactions.Where(x => ids.Contains(x.Id)).ExecuteDeleteAsync();
    }

    /// <summary>The cash parts already added to these card or bank transactions, by transaction (expenses only).</summary>
    public static async Task<Dictionary<int, List<Transaction>>> PartsForAsync(BudgetDb db, IReadOnlyCollection<int> ids) =>
        (await db.Transactions.AsNoTracking().Include(t => t.Category)
            .Where(t => t.CashForId != null && ids.Contains(t.CashForId.Value) && t.Amount < 0).ToListAsync())
        .GroupBy(t => t.CashForId!.Value).ToDictionary(g => g.Key, g => g.ToList());

    /// <summary>The matching "Cash" money in of a cash expense, as opposed to the expense itself.</summary>
    public static bool IsMatch(Transaction t) => t.CashPairId is not null && t.Amount > 0;

    static async Task<Account> AccountAsync(BudgetDb db)
    {
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Role == AccountRole.Cash);
        if (account is not null) return account;
        var name = await db.Accounts.AnyAsync(a => a.Name == AccountName) ? "Cash spending" : AccountName;
        account = new Account { Name = name, Role = AccountRole.Cash, Owner = Owner.Joint, IncludeInNetWorth = false };
        db.Accounts.Add(account);
        await db.SaveChangesAsync();
        return account;
    }

    /// <summary>The transfer category the matching money in goes to (not income, not spending), made the first time.</summary>
    static async Task<Category> CategoryAsync(BudgetDb db)
    {
        var category = await db.Categories.FirstOrDefaultAsync(c => c.Name == CategoryName && c.Kind == CategoryKind.Transfer)
                       ?? await db.Categories.FirstOrDefaultAsync(c => c.Name == "Cash on hand" && c.Kind == CategoryKind.Transfer);
        if (category is not null) return category;
        var name = await db.Categories.AnyAsync(c => c.Name == CategoryName) ? "Cash on hand" : CategoryName;
        category = new Category { Name = name, Kind = CategoryKind.Transfer };
        db.Categories.Add(category);
        await db.SaveChangesAsync();
        return category;
    }

    static string Trim(string s, int max) => s.Length <= max ? s : s[..max];
}
