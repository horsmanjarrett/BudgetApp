using System.Security.Cryptography;
using System.Text;
using BudgetApp.Data;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Services;

/// <param name="TransfersFilledIn">Transfers added to your other accounts (the side whose statement wasn't imported).</param>
public record ImportResult(int Added, int Duplicates, int NeedsReview, List<string> Errors, int TransfersFilledIn = 0);

public class ImportService(IDbContextFactory<BudgetDb> factory)
{
    /// <summary>Imports bank files: RBC CSV, OFX/QFX, or RBC VISA statement PDFs.</summary>
    public async Task<ImportResult> ImportAsync(IReadOnlyList<(string Name, byte[] Data)> files, string fallbackAccount)
    {
        await using var db = await factory.CreateDbContextAsync();
        var accounts = await db.Accounts.ToListAsync();
        var byFileName = new Dictionary<string, Account>(StringComparer.OrdinalIgnoreCase);
        var errors = new List<string>();
        var candidates = new List<Transaction>();
        var now = DateTime.Now;

        // Parse everything and create new accounts first, so transfers to an account in the same batch are recognized.
        var parsed = new List<List<ParsedTxn>>();
        var categoryIds = await db.Categories.Where(c => c.Role != CategoryRole.None).ToDictionaryAsync(c => c.Role, c => c.Id);
        Account AccountFor(string fileName)
        {
            if (byFileName.TryGetValue(fileName, out var known)) return known;
            var account = FindAccount(accounts, fileName);
            if (account is null)
            {
                account = new Account { Name = fileName, ImportName = fileName };
                AccountRoles.Initialize(account, categoryIds);
                db.Accounts.Add(account);
                accounts.Add(account);
            }
            return byFileName[fileName] = account;
        }
        foreach (var (name, data) in files)
        {
            List<ParsedTxn> rows;
            var balances = new List<(string Account, decimal Balance, DateOnly AsOf)>();
            try
            {
                if (VisaStatementParser.IsPdf(data))
                {
                    var statement = VisaStatementParser.Parse(data, fallbackAccount);
                    rows = statement.Rows;
                    // The new balance is what's owed on the card, so it's negative like other money owed.
                    if (statement.NewBalance is { } owed) balances.Add((statement.Account, -owed, statement.To));
                }
                else
                {
                    var text = Encoding.UTF8.GetString(data);
                    rows = StatementParser.Parse(text, fallbackAccount);
                    balances.AddRange(StatementParser.OfxBalances(text, fallbackAccount));
                }
            }
            catch (Exception ex) { errors.Add($"{name}: {ex.Message}"); continue; }
            if (rows.Count == 0) { errors.Add($"{name}: no transactions found"); continue; }
            parsed.Add(rows);
            foreach (var acct in rows.Select(r => r.Account).Distinct()) AccountFor(acct);
            foreach (var (acct, balance, asOf) in balances)
                if (AccountFor(acct) is var known && (known.KnownBalanceDate is null || known.KnownBalanceDate <= asOf))
                    (known.KnownBalance, known.KnownBalanceDate) = (balance, asOf);
        }
        await db.SaveChangesAsync();
        var categorizer = await Categorizer.LoadAsync(db);

        foreach (var rows in parsed)
        {
            // Identical rows in one file (two coffees, same day, same price) are numbered so both are kept,
            // while re-importing the same rows later is still recognized as a duplicate.
            var seenInFile = new Dictionary<string, int>();
            foreach (var r in rows)
            {
                var raw = r.FitId is not null
                    ? $"{r.Account}|fit|{r.FitId}"
                    : $"{r.Account}|{r.Date:yyyy-MM-dd}|{r.Desc1}|{r.Desc2}|{r.Amount:F2}";
                var n = seenInFile[raw] = seenInFile.GetValueOrDefault(raw) + 1;

                var account = AccountFor(r.Account);
                var t = new Transaction
                {
                    Date = r.Date,
                    Description = Truncate(Merchant.Description(r.Desc1, r.Desc2), 400),
                    MerchantKey = Merchant.Key(r.Desc1, r.Desc2),
                    Amount = r.Amount,
                    Currency = r.Currency,
                    AccountId = account.Id,
                    ImportKey = Hash($"{raw}#{n}"),
                    ImportedAt = now,
                };
                categorizer.Apply(t);
                candidates.Add(t);
            }
        }

        var toAdd = await NewOnlyAsync(db, candidates);
        // Transfers the app already filled in from another account's statement become the bank's record instead.
        var replaced = await Transfers.ReplaceFilledInAsync(db, toAdd);
        var fresh = toAdd.Except(replaced).ToList();

        db.Transactions.AddRange(fresh);
        await db.SaveChangesAsync();
        // The other side of each transfer, on accounts whose statements weren't imported (yet).
        var filledIn = await Transfers.PairAsync(db, fresh, categorizer);
        if (toAdd.Count > 0)
        {
            await Recurring.RefreshAsync(db, Clock.Today);
            // Payments from businesses that pay you back go against what they owe.
            await Reimbursements.MatchPaymentsAsync(db);
        }
        return new ImportResult(toAdd.Count, candidates.Count - toAdd.Count, fresh.Count(t => t.NeedsReview), errors, filledIn);
    }

    /// <summary>
    /// Leaves out transactions already imported: the exact same row from the same kind of file, or the same purchase
    /// from a different kind of file (a VISA statement PDF and a CSV covering the same days) — same account, date,
    /// amount and merchant. Two identical purchases on one day are kept as long as the files show two.
    /// </summary>
    static async Task<List<Transaction>> NewOnlyAsync(BudgetDb db, List<Transaction> candidates)
    {
        if (candidates.Count == 0) return [];
        var keys = candidates.Select(c => c.ImportKey).Distinct().ToList();
        var inDb = (await db.Transactions.Where(t => keys.Contains(t.ImportKey)).Select(t => t.ImportKey).ToListAsync()).ToHashSet();

        var accountIds = candidates.Select(c => c.AccountId).Distinct().ToList();
        var (from, to) = (candidates.Min(c => c.Date), candidates.Max(c => c.Date));
        var existing = (await db.Transactions.Where(t => accountIds.Contains(t.AccountId) && t.Date >= from && t.Date <= to && !t.AddedFromTransfer)
                .Select(t => new { t.AccountId, t.Date, t.Amount, t.MerchantKey }).ToListAsync())
            .GroupBy(t => SamePurchase(t.AccountId, t.Date, t.Amount, t.MerchantKey)).ToDictionary(g => g.Key, g => g.Count());

        // Exact repeats first: each uses up its own earlier copy, so it can't hide a different purchase of the same
        // amount at the same merchant that day (e.g. a second coffee at another Tim Hortons, listed first in the new file).
        var maybeNew = new List<Transaction>();
        var seen = new HashSet<string>();
        foreach (var c in candidates)
        {
            if (!seen.Add(c.ImportKey)) continue; // the same row twice in this import
            if (!inDb.Contains(c.ImportKey)) { maybeNew.Add(c); continue; }
            var purchase = SamePurchase(c.AccountId, c.Date, c.Amount, c.MerchantKey);
            if (existing.GetValueOrDefault(purchase) > 0) existing[purchase]--;
        }

        var result = new List<Transaction>();
        foreach (var c in maybeNew)
        {
            var purchase = SamePurchase(c.AccountId, c.Date, c.Amount, c.MerchantKey);
            if (existing.GetValueOrDefault(purchase) > 0) existing[purchase]--; // already there from a different kind of file
            else result.Add(c);
        }
        return result;

        // The merchant's first word, so "TIM HORTONS #22" from a PDF matches "TIM HORTONS" from a CSV.
        static string SamePurchase(int account, DateOnly date, decimal amount, string merchant) =>
            $"{account}|{date:yyyy-MM-dd}|{amount:F2}|{merchant.Split(' ')[0]}";
    }

    /// <summary>
    /// The account a bank file means: the one with that name (as files name it, or as you renamed it), otherwise the only
    /// one with the same last digits. CSV, OFX and PDF files name one account differently ("Chequing ••1042",
    /// "Checking ••1042", "Credit Card ••4417" / "VISA ••4417"), and a new account for each would split its transactions
    /// and leave both balances wrong.
    /// </summary>
    public static Account? FindAccount(IReadOnlyList<Account> accounts, string fileName)
    {
        var exact = accounts.FirstOrDefault(a => string.Equals(a.ImportName, fileName, StringComparison.OrdinalIgnoreCase))
                    ?? accounts.FirstOrDefault(a => string.Equals(a.Name, fileName, StringComparison.OrdinalIgnoreCase));
        if (exact is not null || AccountRoles.Digits(fileName) is not { } digits) return exact;
        var same = accounts.Where(a => AccountRoles.Digits(a.ImportName ?? "") == digits || AccountRoles.Digits(a.Name) == digits).ToList();
        if (same.Count > 1) same = same.Where(a => a.Role == AccountRoles.Guess(fileName)).ToList();
        return same.Count == 1 ? same[0] : null;
    }

    static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
    static string Truncate(string s, int max) => s.Length > max ? s[..max] : s;
}
