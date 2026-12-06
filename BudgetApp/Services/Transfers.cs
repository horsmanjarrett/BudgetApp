using BudgetApp.Data;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Services;

/// <summary>
/// Money moved between two of your accounts shows on both: out of one, into the other. When only one account's
/// statement has been imported, the app adds the other side itself ("filled in"), so every account's balance stays
/// current without downloading all of them. When that account's own statement is imported later, the bank's record
/// takes the filled-in one's place instead of being added a second time.
/// A transfer is recognized the same way as for categories: the description names the other account by its last
/// digits or match words (Accounts page), and the transaction still has that account's category.
/// </summary>
public static class Transfers
{
    /// <summary>How far apart the two sides' dates can be (the other account can post it a few days later).</summary>
    public const int MaxDaysApart = 4;

    public const string FilledInMerchant = "TRANSFER";

    /// <summary>
    /// For bank records about to be imported: where the app already filled that transaction in from the other account,
    /// the filled-in one takes the bank's date and wording (keeping its category). Returns the records it used, which
    /// must not be added as well.
    /// </summary>
    public static async Task<List<Transaction>> ReplaceFilledInAsync(BudgetDb db, IReadOnlyCollection<Transaction> incoming)
    {
        var used = new List<Transaction>();
        if (incoming.Count == 0) return used;
        var accountIds = incoming.Select(t => t.AccountId).Distinct().ToList();
        var (from, to) = (incoming.Min(t => t.Date).AddDays(-MaxDaysApart), incoming.Max(t => t.Date).AddDays(MaxDaysApart));
        var filled = await db.Transactions
            .Where(t => t.AddedFromTransfer && accountIds.Contains(t.AccountId) && t.Date >= from && t.Date <= to).ToListAsync();
        foreach (var t in incoming.OrderBy(t => t.Date))
        {
            var match = filled.Where(f => f.AccountId == t.AccountId && f.Amount == t.Amount && DaysApart(f.Date, t.Date) <= MaxDaysApart)
                .MinBy(f => DaysApart(f.Date, t.Date));
            if (match is null) continue;
            filled.Remove(match);
            (match.Date, match.Description, match.MerchantKey, match.Currency, match.ImportKey, match.ImportedAt, match.AddedFromTransfer) =
                (t.Date, t.Description, t.MerchantKey, t.Currency, t.ImportKey, t.ImportedAt, false);
            used.Add(t);
        }
        return used;
    }

    /// <summary>
    /// Pairs each transfer among these (saved) transactions with the other account's side, and adds that side where the
    /// other account doesn't have it yet. Returns how many were added.
    /// </summary>
    public static async Task<int> PairAsync(BudgetDb db, IEnumerable<Transaction> transactions, Categorizer categorizer)
    {
        var accounts = await db.Accounts.AsNoTracking().ToDictionaryAsync(a => a.Id);
        var transfersCategory = await db.Categories.Where(c => c.Role == CategoryRole.Transfers).Select(c => (int?)c.Id).FirstOrDefaultAsync();
        var added = new List<(Transaction Source, Transaction Copy)>();

        // Cash spending never moves money between accounts, whatever its description says.
        foreach (var t in transactions.Where(t => !t.AddedFromTransfer && t.Amount != 0 && t.CashPairId == null).OrderBy(t => t.Date).ThenBy(t => t.Id).ToList())
        {
            if (t.TransferPairId is not null) continue; // paired earlier in this loop
            if (categorizer.TransferAccount(t.AccountId, t.Description) is not { } otherId || !accounts.TryGetValue(otherId, out var other)) continue;
            // Mortgages track their balance on the Mortgage page; and a transaction you put in another category isn't a transfer.
            if (other.Role == AccountRole.Mortgage || t.CategoryId != other.CategoryId) continue;

            var (lo, hi) = (t.Date.AddDays(-MaxDaysApart), t.Date.AddDays(MaxDaysApart));
            var counterpart = (await db.Transactions.Where(x => x.AccountId == other.Id && x.TransferPairId == null && x.Date >= lo && x.Date <= hi).ToListAsync())
                .Where(x => x.TransferPairId is null && x.Amount == -t.Amount) // amounts compared here: they're stored as text
                .MinBy(x => DaysApart(x.Date, t.Date));
            if (counterpart is not null)
            {
                (t.TransferPairId, counterpart.TransferPairId) = (counterpart.Id, t.Id);
                continue;
            }

            var source = accounts[t.AccountId];
            var copy = new Transaction
            {
                Date = t.Date,
                Description = $"{(other.Role == AccountRole.CreditCard ? "Payment" : "Transfer")} {(t.Amount < 0 ? "from" : "to")} {source.Name}",
                MerchantKey = FilledInMerchant,
                Amount = -t.Amount,
                Currency = t.Currency,
                AccountId = other.Id,
                CategoryId = other.Role == AccountRole.CreditCard ? other.CategoryId : transfersCategory,
                CategorySource = CategorySource.Rule,
                ImportKey = "TRANSFER-" + Guid.NewGuid().ToString("N"),
                ImportedAt = DateTime.Now,
                AddedFromTransfer = true,
                TransferPairId = t.Id,
            };
            db.Transactions.Add(copy);
            added.Add((t, copy));
        }
        await db.SaveChangesAsync();
        if (added.Count > 0)
        {
            foreach (var (source, copy) in added) source.TransferPairId = copy.Id;
            await db.SaveChangesAsync();
        }
        return added.Count;
    }

    static int DaysApart(DateOnly a, DateOnly b) => Math.Abs(a.DayNumber - b.DayNumber);
}
