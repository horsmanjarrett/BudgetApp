using System.Text.RegularExpressions;
using BudgetApp.Data;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Services;

public static class Merchant
{
    // When RBC's first description is just the transaction type, the merchant is in the second one,
    // e.g. "Contactless Interac purchase - 1234" / "WAL-MART #3045".
    static readonly Regex GenericType = new(
        @"^(contactless\s+)?(interac|purchase|pos\b|online banking|e-transfer|payroll|deposit|withdrawal|misc|bill payment|pre-?authori[sz]ed|cheque|atm|transfer|payment|investment|mortgage|loan|insurance|branch)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // Payment-processor prefixes that hide the real merchant, e.g. "SQ *JOES CAFE", "PAYPAL *NETFLIX".
    static readonly HashSet<string> LeadingNoise = ["POS", "PURCHASE", "SQ", "TST", "PAYPAL", "SP"];

    /// <summary>Reduces a description to a stable merchant name: "WAL-MART #3045 SAULT STE MARIE ON" → "WAL MART".</summary>
    public static string Key(string desc1, string desc2)
    {
        var source = desc2.Length > 0 && GenericType.IsMatch(desc1) ? desc2 : desc1;
        var words = new List<string>();
        foreach (var raw in source.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            // Store numbers and locations come after the name; stop at the first token with digits.
            if (words.Count > 0 && raw.Any(c => char.IsDigit(c) || c == '#')) break;
            var cleaned = Regex.Replace(raw.ToUpperInvariant().Replace("'", ""), "[^A-Z&]+", " ");
            foreach (var w in cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                if (!(words.Count == 0 && LeadingNoise.Contains(w))) words.Add(w);
            if (words.Count >= 4) break;
        }
        var key = words.Count > 0 ? string.Join(' ', words.Take(4)) : source.Trim().ToUpperInvariant();
        return key.Length > 100 ? key[..100] : key;
    }

    /// <summary>"WAL MART" and "WALMART" both become "WALMART".</summary>
    public static string Compact(string key) => key.Replace(" ", "");

    public static string Prefix(string key)
    {
        var parts = key.Split(' ');
        return parts.Length >= 2 ? parts[0] + " " + parts[1] : parts[0];
    }

    public static string Description(string desc1, string desc2) => desc2.Length > 0 ? $"{desc1} — {desc2}" : desc1;
}

public record Suggestion(int? CategoryId, CategorySource Source, double Confidence);

/// <summary>
/// Suggests a category from how you've categorized the same merchant before, falling back to keyword rules.
/// Merchants you've split across categories (e.g. Walmart → Groceries and Kids) get low confidence and are flagged for review.
/// </summary>
public class Categorizer
{
    public const double ReviewBelow = 0.75;

    record Vote(bool Credit, int CategoryId, double Weight);

    readonly Dictionary<string, List<Vote>> _byKey = [];
    readonly Dictionary<string, List<Vote>> _byPrefix = [];
    readonly Dictionary<string, List<Vote>> _byCompact = [];
    readonly List<(MatchPattern Pattern, int CategoryId)> _rules;
    readonly List<(MatchPattern Pattern, int CategoryId)> _always;
    readonly List<(int AccountId, Regex Pattern, int CategoryId)> _accountTargets = [];
    readonly Dictionary<int, AccountRole> _roles = [];

    Categorizer(IEnumerable<(string Key, Vote Vote)> votes, IEnumerable<(string Pattern, int CategoryId, bool IsTransfer, bool Always)> rules, IEnumerable<Account> accounts)
    {
        foreach (var a in accounts)
        {
            _roles[a.Id] = a.Role;
            if (a.CategoryId is not { } catId) continue;
            var tokens = (a.MatchText ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            if (AccountRoles.Digits(a.Name) is { } digits) tokens.Add(digits);
            var parts = tokens.Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(t => t.All(char.IsDigit) ? $@"(?<!\d){t}(?!\d)" : $@"\b{Regex.Escape(t)}\b").ToList();
            if (parts.Count > 0)
                _accountTargets.Add((a.Id, new Regex(string.Join("|", parts), RegexOptions.IgnoreCase | RegexOptions.Compiled), catId));
        }

        foreach (var (key, vote) in votes)
        {
            Add(_byKey, key, vote);
            Add(_byPrefix, Merchant.Prefix(key), vote);
            Add(_byCompact, Merchant.Compact(key), vote);
        }
        // Generic transfer wording ("ONLINE BANKING TRANSFER") is a last resort, so "TFSA" or "RBC VISA" in the same description wins.
        // Longer (more specific) patterns first, so "*tim hortons*" beats "*horton*" and "COSTCO GAS" beats "COSTCO".
        var list = rules.ToList();
        _rules = Compile(list.Where(r => !r.Always).OrderBy(r => r.IsTransfer).ThenByDescending(r => r.Pattern.Length));
        _always = Compile(list.Where(r => r.Always).OrderByDescending(r => r.Pattern.Length));

        static List<(MatchPattern, int)> Compile(IEnumerable<(string Pattern, int CategoryId, bool IsTransfer, bool Always)> rules) =>
            rules.Select(r => (Pattern: MatchPattern.Parse(r.Pattern), r.CategoryId)).Where(r => r.Pattern is not null).Select(r => (r.Pattern!, r.CategoryId)).ToList();

        static void Add(Dictionary<string, List<Vote>> d, string k, Vote v)
        {
            if (!d.TryGetValue(k, out var list)) d[k] = list = [];
            list.Add(v);
        }
    }

    /// <param name="confirmedOnly">Learn only from categories you set or confirmed (used when re-running).</param>
    public static async Task<Categorizer> LoadAsync(BudgetDb db, bool confirmedOnly = false)
    {
        var history = db.Transactions.Where(t => t.CategoryId != null && t.CategorySource != CategorySource.None);
        if (confirmedOnly) history = history.Where(t => t.CategorySource == CategorySource.Manual);

        var groups = await history
            .GroupBy(t => new { t.MerchantKey, Credit = t.Amount > 0, t.CategoryId, t.CategorySource })
            .Select(g => new { g.Key.MerchantKey, g.Key.Credit, g.Key.CategoryId, g.Key.CategorySource, Count = g.Count() })
            .ToListAsync();
        var rules = await db.CategoryRules.Select(r => new { r.Pattern, r.CategoryId, IsTransfer = r.Category.Kind == CategoryKind.Transfer, r.Always }).ToListAsync();
        var accounts = await db.Accounts.AsNoTracking().ToListAsync();

        return new Categorizer(
            groups.Select(g => (g.MerchantKey, new Vote(g.Credit, g.CategoryId!.Value, g.Count * Weight(g.CategorySource)))),
            rules.Select(r => (r.Pattern, r.CategoryId, r.IsTransfer, r.Always)),
            accounts);

        // Your own choices count far more than earlier automatic guesses.
        static double Weight(CategorySource s) => s switch { CategorySource.Manual => 3, CategorySource.History => 1, _ => 0.5 };
    }

    public Suggestion Suggest(string merchantKey, string description, decimal amount)
    {
        var credit = amount > 0;
        if (Tally(_byKey.GetValueOrDefault(merchantKey), credit) is { } exact) return exact;

        var prefix = Merchant.Prefix(merchantKey);
        if (Tally(_byPrefix.GetValueOrDefault(prefix), credit) is { } similar)
            return similar with { Confidence = similar.Confidence * 0.9 };

        // Spacing variants: "WALMART SUPERCENTRE" ↔ "WAL MART" share "WALMART".
        var compact = Merchant.Compact(merchantKey);
        var related = _byCompact
            .Where(kv => Math.Min(kv.Key.Length, compact.Length) >= 6 && (compact.StartsWith(kv.Key) || kv.Key.StartsWith(compact)))
            .SelectMany(kv => kv.Value).ToList();
        if (Tally(related, credit) is { } variant)
            return variant with { Confidence = variant.Confidence * 0.85 };

        foreach (var (pattern, categoryId) in _rules)
            if (pattern.IsMatch(description, merchantKey)) return new(categoryId, CategorySource.Rule, 0.6);

        return new(null, CategorySource.None, 0);
    }

    /// <summary>
    /// Money moved from chequing to one of your other accounts (VISA, mortgage, savings, TFSA, RRSP) takes that account's
    /// category, so card and mortgage payments count as spending and savings transfers count as saved.
    /// </summary>
    public Suggestion? MatchAccount(int accountId, string description)
    {
        // On the card or mortgage itself, "PAYMENT - THANK YOU" is handled by keyword rules.
        if (_roles.GetValueOrDefault(accountId) is AccountRole.CreditCard or AccountRole.Mortgage) return null;
        foreach (var (id, pattern, categoryId) in _accountTargets)
            if (id != accountId && pattern.IsMatch(description)) return new(categoryId, CategorySource.Rule, 1);
        return null;
    }

    /// <summary>
    /// The other account in a transfer, when the description names one of your accounts (by its last digits or match
    /// words). Not for card and mortgage statements, whose store numbers could look like account digits.
    /// </summary>
    public int? TransferAccount(int accountId, string description)
    {
        if (_roles.GetValueOrDefault(accountId) is AccountRole.CreditCard or AccountRole.Mortgage) return null;
        foreach (var (id, pattern, _) in _accountTargets)
            if (id != accountId && pattern.IsMatch(description)) return id;
        return null;
    }

    /// <summary>The category of the first "always" rule this transaction matches, if any.</summary>
    public Suggestion? MatchAlways(string merchantKey, string description)
    {
        foreach (var (pattern, categoryId) in _always)
            if (pattern.IsMatch(description, merchantKey)) return new(categoryId, CategorySource.Rule, 1);
        return null;
    }

    public void Apply(Transaction t)
    {
        var s = MatchAlways(t.MerchantKey, t.Description) ?? MatchAccount(t.AccountId, t.Description) ?? Suggest(t.MerchantKey, t.Description, t.Amount);
        t.CategoryId = s.CategoryId;
        t.CategorySource = s.Source;
        t.NeedsReview = s.Source == CategorySource.None || (s.Source == CategorySource.History && s.Confidence < ReviewBelow);
    }

    static Suggestion? Tally(List<Vote>? votes, bool credit)
    {
        if (votes is null || votes.Count == 0) return null;
        // Prefer history with the same direction (purchase vs. refund/deposit).
        var same = votes.Where(v => v.Credit == credit).ToList();
        if (same.Count == 0) same = votes;
        var ranked = same.GroupBy(v => v.CategoryId)
            .Select(g => (Id: g.Key, Weight: g.Sum(v => v.Weight)))
            .OrderByDescending(x => x.Weight).ToList();
        return new(ranked[0].Id, CategorySource.History, ranked[0].Weight / ranked.Sum(x => x.Weight));
    }
}
