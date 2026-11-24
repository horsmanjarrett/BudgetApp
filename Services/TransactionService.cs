using BudgetApp.Data;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Services;

/// <summary>What a category change did, with what to put back for Undo.</summary>
public record CategoryChange(string MerchantKey, string? CategoryName, int OthersChanged, IReadOnlyList<PreviousCategory> Before);
public record PreviousCategory(int Id, int? CategoryId, CategorySource Source, bool NeedsReview);

public class SplitLine
{
    public int? CategoryId { get; set; }
    public decimal Amount { get; set; }
    public string? Note { get; set; }
}

public class TransactionService(IDbContextFactory<BudgetDb> factory)
{
    /// <summary>
    /// Sets a transaction's category (confirmed) and gives every other transaction from the same merchant the same
    /// category, so one choice fixes them all and future imports follow it. Split transactions keep their parts.
    /// Clearing a category only affects this one. Returns what changed so it can be undone.
    /// </summary>
    public async Task<CategoryChange> SetCategoryAsync(int id, int? categoryId)
    {
        await using var db = await factory.CreateDbContextAsync();
        var t = await db.Transactions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id) ?? throw new InvalidOperationException("Transaction not found");
        var merchant = t.MerchantKey;
        var targets = categoryId is null || merchant.Length == 0
            ? db.Transactions.Where(x => x.Id == id)
            : db.Transactions.Where(x => x.Id == id || (x.MerchantKey == merchant && !x.Splits.Any()));
        var before = await targets.Select(x => new PreviousCategory(x.Id, x.CategoryId, x.CategorySource, x.NeedsReview)).ToListAsync();

        var (source, review) = categoryId is null ? (CategorySource.None, true) : (CategorySource.Manual, false);
        await targets.ExecuteUpdateAsync(s => s
            .SetProperty(x => x.CategoryId, categoryId)
            .SetProperty(x => x.CategorySource, source)
            .SetProperty(x => x.NeedsReview, review));

        var name = categoryId is null ? null : await db.Categories.Where(c => c.Id == categoryId).Select(c => c.Name).FirstAsync();
        return new CategoryChange(merchant, name, before.Count(b => b.Id != id && b.CategoryId != categoryId), before);
    }

    /// <summary>Puts categories back the way they were before a change.</summary>
    public async Task UndoAsync(IReadOnlyList<PreviousCategory> before)
    {
        await using var db = await factory.CreateDbContextAsync();
        foreach (var g in before.GroupBy(b => (b.CategoryId, b.Source, b.NeedsReview)))
        {
            var ids = g.Select(b => b.Id).ToList();
            await db.Transactions.Where(x => ids.Contains(x.Id)).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.CategoryId, g.Key.CategoryId)
                .SetProperty(x => x.CategorySource, g.Key.Source)
                .SetProperty(x => x.NeedsReview, g.Key.NeedsReview));
        }
    }

    /// <summary>Confirms the suggested category on these transactions.</summary>
    public async Task<int> AcceptAsync(IReadOnlyCollection<int> ids)
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.Transactions.Where(t => ids.Contains(t.Id) && t.CategoryId != null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.CategorySource, CategorySource.Manual)
                .SetProperty(x => x.NeedsReview, false));
    }

    /// <summary>Re-runs auto-categorization on everything you haven't confirmed, learning from what you have.</summary>
    public async Task<int> RecategorizeAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        var categorizer = await Categorizer.LoadAsync(db, confirmedOnly: true);
        var changed = 0;
        foreach (var t in await db.Transactions.Where(t => t.CategorySource != CategorySource.Manual && !t.AddedFromTransfer).ToListAsync())
        {
            var before = (t.CategoryId, t.NeedsReview);
            categorizer.Apply(t);
            if (before != (t.CategoryId, t.NeedsReview)) changed++;
        }
        await db.SaveChangesAsync();
        return changed;
    }

    /// <summary>
    /// Pairs up transfers between your accounts that aren't paired yet (e.g. after adding match words on the Accounts
    /// page), filling in the other side where it's missing. Returns how many were filled in.
    /// </summary>
    public async Task<int> PairTransfersAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        var categorizer = await Categorizer.LoadAsync(db);
        var unpaired = await db.Transactions.Where(t => t.TransferPairId == null && !t.AddedFromTransfer).ToListAsync();
        return await Transfers.PairAsync(db, unpaired, categorizer);
    }

    /// <summary>
    /// Replaces a transaction's split. Amounts are entered as positive numbers and take the transaction's sign.
    /// Returns an error message, or null on success.
    /// </summary>
    public async Task<string?> SaveSplitAsync(int id, IReadOnlyList<SplitLine> lines)
    {
        if (lines.Count < 2) return "A split needs at least two parts.";
        if (lines.Any(l => l.CategoryId is null)) return "Pick a category for every part.";
        if (lines.Any(l => l.Amount <= 0)) return "Every part needs an amount above zero.";

        await using var db = await factory.CreateDbContextAsync();
        var t = await db.Transactions.Include(x => x.Splits).FirstOrDefaultAsync(x => x.Id == id);
        if (t is null) return "Transaction not found.";
        var total = Math.Abs(t.Amount);
        var sum = lines.Sum(l => l.Amount);
        if (sum != total) return $"Parts add up to {Fmt.Money(sum)} but the transaction is {Fmt.Money(total)}.";

        var sign = Math.Sign(t.Amount) == 0 ? -1 : Math.Sign(t.Amount);
        db.TransactionSplits.RemoveRange(t.Splits);
        t.Splits = lines.Select(l => new TransactionSplit
        {
            CategoryId = l.CategoryId,
            Amount = sign * l.Amount,
            Note = string.IsNullOrWhiteSpace(l.Note) ? null : l.Note.Trim(),
        }).ToList();
        // Split transactions don't train auto-categorizing for the merchant.
        t.CategoryId = null;
        t.CategorySource = CategorySource.Manual;
        t.NeedsReview = false;
        await db.SaveChangesAsync();
        return null;
    }

    public async Task RemoveSplitAsync(int id)
    {
        await using var db = await factory.CreateDbContextAsync();
        await db.TransactionSplits.Where(s => s.TransactionId == id).ExecuteDeleteAsync();
        await db.Transactions.Where(t => t.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.CategoryId, (int?)null)
            .SetProperty(x => x.CategorySource, CategorySource.None)
            .SetProperty(x => x.NeedsReview, true));
    }

    static IQueryable<Transaction> Unconfirmed(BudgetDb db, string merchantKey, int exceptId) =>
        db.Transactions.Where(x => x.MerchantKey == merchantKey && x.Id != exceptId && x.CategorySource != CategorySource.Manual);
}
