using System.Security.Cryptography;
using System.Text;
using BudgetApp.Data;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Services;

public record ImportResult(int Added, int Duplicates, int NeedsReview, List<string> Errors);

public class ImportService(IDbContextFactory<BudgetDb> factory)
{
    /// <summary>Imports bank files: RBC CSV, OFX/QFX, or RBC VISA statement PDFs.</summary>
    public async Task<ImportResult> ImportAsync(IReadOnlyList<(string Name, byte[] Data)> files, string fallbackAccount)
    {
        await using var db = await factory.CreateDbContextAsync();
        var accounts = await db.Accounts.ToDictionaryAsync(a => a.Name);
        var errors = new List<string>();
        var candidates = new List<Transaction>();
        var now = DateTime.Now;

        // Parse everything and create new accounts first, so transfers to an account in the same batch are recognized.
        var parsed = new List<List<ParsedTxn>>();
        var categoryIds = await db.Categories.Where(c => c.Role != CategoryRole.None).ToDictionaryAsync(c => c.Role, c => c.Id);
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
            foreach (var acct in rows.Select(r => r.Account).Distinct())
                if (!accounts.ContainsKey(acct))
                {
                    var a = new Account { Name = acct };
                    AccountRoles.Initialize(a, categoryIds);
                    accounts[acct] = db.Accounts.Add(a).Entity;
                }
            foreach (var (acct, balance, asOf) in balances)
                if (accounts.TryGetValue(acct, out var known) && (known.KnownBalanceDate is null || known.KnownBalanceDate <= asOf))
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

                var account = accounts[r.Account];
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

        db.Transactions.AddRange(toAdd);
        await db.SaveChangesAsync();
        if (toAdd.Count > 0)
        {
            await Recurring.RefreshAsync(db, Clock.Today);
            // Payments from businesses that pay you back go against what they owe.
            await Reimbursements.MatchPaymentsAsync(db);
        }
        return new ImportResult(toAdd.Count, candidates.Count - toAdd.Count, toAdd.Count(t => t.NeedsReview), errors);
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
        var seen = (await db.Transactions.Where(t => keys.Contains(t.ImportKey)).Select(t => t.ImportKey).ToListAsync()).ToHashSet();

        var accountIds = candidates.Select(c => c.AccountId).Distinct().ToList();
        var (from, to) = (candidates.Min(c => c.Date), candidates.Max(c => c.Date));
        var existing = (await db.Transactions.Where(t => accountIds.Contains(t.AccountId) && t.Date >= from && t.Date <= to)
                .Select(t => new { t.AccountId, t.Date, t.Amount, t.MerchantKey }).ToListAsync())
            .GroupBy(t => SamePurchase(t.AccountId, t.Date, t.Amount, t.MerchantKey)).ToDictionary(g => g.Key, g => g.Count());

        var result = new List<Transaction>();
        foreach (var c in candidates)
        {
            var purchase = SamePurchase(c.AccountId, c.Date, c.Amount, c.MerchantKey);
            var alreadyThere = existing.GetValueOrDefault(purchase) > 0;
            if (alreadyThere) existing[purchase]--;
            if (seen.Add(c.ImportKey) && !alreadyThere) result.Add(c);
        }
        return result;

        // The merchant's first word, so "TIM HORTONS #22" from a PDF matches "TIM HORTONS" from a CSV.
        static string SamePurchase(int account, DateOnly date, decimal amount, string merchant) =>
            $"{account}|{date:yyyy-MM-dd}|{amount:F2}|{merchant.Split(' ')[0]}";
    }

    static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
    static string Truncate(string s, int max) => s.Length > max ? s[..max] : s;
}
