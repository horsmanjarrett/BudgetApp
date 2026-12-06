using BudgetApp.Data;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Services;

/// <summary>An expense a business still owes for (all or part of it).</summary>
public record OwedItem(int TransactionId, DateOnly Date, string Description, int? CategoryId, string Category, decimal Amount, decimal StillOwed);

public record PaymentItem(int TransactionId, DateOnly Date, string Description, decimal Amount);

/// <summary>What a business has been charged for, what it has paid back, and what's still outstanding (oldest first).</summary>
public record PayerStatus(Reimburser Payer, decimal Spent, decimal Paid, IReadOnlyList<OwedItem> Outstanding, IReadOnlyList<PaymentItem> Payments,
    IReadOnlyList<OwedItem>? Expenses = null)
{
    public decimal Owed => Math.Max(0, Spent - Paid);
}

/// <summary>
/// Expenses that a business pays back. Spending is marked one transaction at a time or a whole category at a time. A
/// payment from the business is filed against what it owes, oldest first, taking those expenses' categories (split when
/// there are several). So the spending pushes a category's budget up and the payment brings it back down, and the
/// payment isn't counted as income.
/// </summary>
public static class Reimbursements
{
    public static bool Matches(Transaction t, Reimburser p) => p.MatchText.Trim() is { Length: > 0 } m
        && (t.Description.Contains(m, StringComparison.OrdinalIgnoreCase) || t.MerchantKey.Contains(m, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Pay, not a payback: a payroll deposit, or money in that's in the Paycheque category. The same employer often pays
    /// both your wages and your expense claims, so its name alone would otherwise file every paycheque as a payback.
    /// </summary>
    public static bool LooksLikePay(Transaction t, IReadOnlySet<int> paychequeCategories) =>
        t.Description.Contains("PAYROLL", StringComparison.OrdinalIgnoreCase)
        || t.MerchantKey.Contains("PAYROLL", StringComparison.OrdinalIgnoreCase)
        || (t.CategoryId is { } c && paychequeCategories.Contains(c));

    static async Task<HashSet<int>> PaychequeCategoriesAsync(BudgetDb db) =>
        (await db.Categories.Where(c => c.Role == CategoryRole.Paycheque).Select(c => c.Id).ToListAsync()).ToHashSet();

    /// <summary>
    /// Puts paycheques that were filed as paybacks automatically (before <see cref="LooksLikePay"/> existed) back in the
    /// Paycheque category, so they count as income again. Ones you marked as a payback yourself are left alone.
    /// </summary>
    public static async Task<int> UnfilePayAsync(BudgetDb db)
    {
        var pay = await db.Categories.Where(c => c.Role == CategoryRole.Paycheque).Select(c => (int?)c.Id).FirstOrDefaultAsync();
        var filed = await db.Transactions
            .Where(t => t.Amount > 0 && t.ReimburserId != null && t.CategorySource != CategorySource.Manual
                        && (t.Description.ToUpper().Contains("PAYROLL") || t.MerchantKey.ToUpper().Contains("PAYROLL")))
            .ToListAsync();
        if (filed.Count == 0) return 0;
        var ids = filed.Select(t => t.Id).ToList();
        await db.TransactionSplits.Where(s => ids.Contains(s.TransactionId)).ExecuteDeleteAsync();
        foreach (var t in filed)
        {
            (t.ReimburserId, t.NotReimbursed) = (null, false);
            t.CategoryId = pay;
            (t.CategorySource, t.NeedsReview) = pay is null ? (CategorySource.None, true) : (CategorySource.Rule, true);
        }
        await db.SaveChangesAsync();
        return filed.Count;
    }

    /// <summary>Paying back oldest first: how much of each expense is still owed after the payments so far.</summary>
    public static List<OwedItem> Outstanding(IEnumerable<OwedItem> expensesOldestFirst, decimal paid)
    {
        var left = paid;
        var owed = new List<OwedItem>();
        foreach (var e in expensesOldestFirst)
        {
            var covered = Math.Min(Math.Max(left, 0), e.Amount);
            left -= covered;
            if (e.Amount - covered > 0) owed.Add(e with { StillOwed = e.Amount - covered });
        }
        return owed;
    }

    /// <summary>
    /// How a payment divides across categories: what's owed oldest first, then anything extra to the fallback category.
    /// </summary>
    public static Dictionary<int, decimal> Allocate(IEnumerable<OwedItem> outstanding, decimal amount, int? fallbackCategory)
    {
        var parts = new Dictionary<int, decimal>();
        var left = amount;
        foreach (var o in outstanding)
        {
            if (left <= 0) break;
            if (o.CategoryId is not { } c) continue;
            var take = Math.Min(left, o.StillOwed);
            parts[c] = parts.GetValueOrDefault(c) + take;
            left -= take;
        }
        if (left > 0 && (fallbackCategory ?? parts.Keys.Cast<int?>().FirstOrDefault()) is { } f) parts[f] = parts.GetValueOrDefault(f) + left;
        return parts;
    }

    public static async Task<List<PayerStatus>> StatusAsync(BudgetDb db)
    {
        var payers = await db.Reimbursers.AsNoTracking().OrderBy(p => p.Name).ToListAsync();
        var list = new List<PayerStatus>();
        foreach (var p in payers) list.Add(await StatusAsync(db, p));
        return list;
    }

    public static async Task<decimal> TotalOwedAsync(BudgetDb db) => (await StatusAsync(db)).Sum(s => s.Owed);

    static async Task<PayerStatus> StatusAsync(BudgetDb db, Reimburser p, int? leaveOutPayment = null)
    {
        var expenses = await ExpensesAsync(db, p.Id);
        var payments = await db.Transactions.AsNoTracking()
            .Where(t => t.ReimburserId == p.Id && t.Amount > 0 && t.Id != leaveOutPayment)
            .OrderBy(t => t.Date).ThenBy(t => t.Id)
            .Select(t => new PaymentItem(t.Id, t.Date, t.Description, t.Amount)).ToListAsync();
        var paid = payments.Sum(x => x.Amount);
        return new PayerStatus(p, expenses.Sum(e => e.Amount), paid, Outstanding(expenses, paid), payments, expenses);
    }

    /// <summary>
    /// Spending this business pays back, oldest first: transactions marked for it, or in a category marked for it (unless
    /// marked "not reimbursed"). Split parts count by their own category.
    /// </summary>
    static async Task<List<OwedItem>> ExpensesAsync(BudgetDb db, int id)
    {
        var whole = await db.Transactions.AsNoTracking()
            .Where(t => t.Amount < 0 && !t.Splits.Any() && !t.NotReimbursed
                        && (t.ReimburserId == id || (t.ReimburserId == null && t.Category != null && t.Category.ReimburserId == id)))
            .Select(t => new OwedItem(t.Id, t.Date, t.Description, t.CategoryId, t.Category != null ? t.Category.Name : "Uncategorized", -t.Amount, -t.Amount))
            .ToListAsync();
        var parts = await db.TransactionSplits.AsNoTracking()
            .Where(s => s.Amount < 0 && !s.Transaction.NotReimbursed
                        && (s.Transaction.ReimburserId == id || (s.Transaction.ReimburserId == null && s.Category != null && s.Category.ReimburserId == id)))
            .Select(s => new OwedItem(s.TransactionId, s.Transaction.Date, s.Transaction.Description, s.CategoryId,
                s.Category != null ? s.Category.Name : "Uncategorized", -s.Amount, -s.Amount))
            .ToListAsync();
        return [.. whole.Concat(parts).OrderBy(e => e.Date).ThenBy(e => e.TransactionId)];
    }

    /// <summary>Files money in from a business against what it owes (see the class summary).</summary>
    public static async Task ApplyPaymentAsync(BudgetDb db, int transactionId, int payerId)
    {
        var t = await db.Transactions.FirstAsync(x => x.Id == transactionId);
        var p = await db.Reimbursers.AsNoTracking().FirstAsync(x => x.Id == payerId);
        var owed = (await StatusAsync(db, p, t.Id)).Outstanding;
        var fallback = p.CategoryId ?? await db.Categories.Where(c => c.ReimburserId == p.Id).Select(c => (int?)c.Id).FirstOrDefaultAsync();
        var parts = Allocate(owed, t.Amount, fallback);

        await db.TransactionSplits.Where(s => s.TransactionId == t.Id).ExecuteDeleteAsync();
        (t.ReimburserId, t.NotReimbursed) = (p.Id, false);
        if (parts.Count == 1)
            t.CategoryId = parts.Keys.Single();
        else if (parts.Count > 1)
        {
            t.CategoryId = null;
            db.TransactionSplits.AddRange(parts.Select(kv => new TransactionSplit { TransactionId = t.Id, CategoryId = kv.Key, Amount = kv.Value, Note = $"Paid back by {p.Name}" }));
        }
        if (parts.Count > 0) (t.CategorySource, t.NeedsReview) = (CategorySource.Rule, false);
        await db.SaveChangesAsync();
    }

    /// <summary>Finds money in from each business (by its match text) that isn't filed yet, and files it. Returns how many.</summary>
    public static async Task<int> MatchPaymentsAsync(BudgetDb db)
    {
        await UnfilePayAsync(db);
        var payers = await db.Reimbursers.AsNoTracking().Where(p => p.MatchText != "").ToListAsync();
        if (payers.Count == 0) return 0;
        var paycheques = await PaychequeCategoriesAsync(db);
        var candidates = await db.Transactions.AsNoTracking()
            .Where(t => t.Amount > 0 && t.ReimburserId == null && !t.NotReimbursed)
            .OrderBy(t => t.Date).ThenBy(t => t.Id).ToListAsync();
        var filed = 0;
        foreach (var t in candidates)
            if (!LooksLikePay(t, paycheques) && payers.FirstOrDefault(p => Matches(t, p)) is { } p)
            {
                await ApplyPaymentAsync(db, t.Id, p.Id);
                filed++;
            }
        return filed;
    }

    /// <summary>Marks a transaction: owed by (or, for money in, paid by) a business; or not reimbursed; or back to its category's default.</summary>
    public static async Task SetAsync(BudgetDb db, int transactionId, int? payerId, bool notReimbursed)
    {
        var t = await db.Transactions.FirstAsync(x => x.Id == transactionId);
        if (t.Amount > 0 && payerId is { } p)
        {
            await ApplyPaymentAsync(db, t.Id, p);
            // Your choice, so UnfilePayAsync never undoes it.
            await db.Transactions.Where(x => x.Id == t.Id && x.ReimburserId == p).ExecuteUpdateAsync(x => x.SetProperty(y => y.CategorySource, CategorySource.Manual));
            return;
        }
        if (t.Amount > 0 && t.ReimburserId is not null)
        {
            // No longer a payback: undo the filing and let you pick its category again.
            if (await db.TransactionSplits.Where(s => s.TransactionId == t.Id).ExecuteDeleteAsync() > 0) t.CategoryId = null;
            (t.CategorySource, t.NeedsReview) = (CategorySource.None, true);
        }
        (t.ReimburserId, t.NotReimbursed) = (payerId, payerId is null && notReimbursed);
        await db.SaveChangesAsync();
    }

    /// <summary>Removes a business; its marks are cleared, and payments keep the categories they were filed under.</summary>
    public static async Task DeleteAsync(BudgetDb db, int payerId)
    {
        await db.Transactions.Where(t => t.ReimburserId == payerId).ExecuteUpdateAsync(s => s.SetProperty(t => t.ReimburserId, (int?)null));
        await db.Categories.Where(c => c.ReimburserId == payerId).ExecuteUpdateAsync(s => s.SetProperty(c => c.ReimburserId, (int?)null));
        await db.Reimbursers.Where(r => r.Id == payerId).ExecuteDeleteAsync();
    }
}
