using System.Text.RegularExpressions;
using BudgetApp.Data;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Services;

public static class AccountRoles
{
    /// <summary>Abbreviations that should be in capitals in account names ("Tfsa" → "TFSA").</summary>
    static readonly Regex Abbreviations = new(@"\b(tfsa|rrsp|resp|rrif|lira|fhsa|rdsp|hisa|gic|usd|rbc|visa)\b",RegexOptions.IgnoreCase);

    /// <summary>"Tfsa ••7731" → "TFSA ••7731", "Visa ••4417" → "VISA ••4417".</summary>
    public static string TidyName(string name) => Abbreviations.Replace(name, m => m.Value.ToUpperInvariant());

    /// <summary>Fixes the capitals in names of accounts imported before this rule existed (startup).</summary>
    public static async Task TidyExistingNamesAsync(BudgetDb db)
    {
        var accounts = await db.Accounts.ToListAsync();
        var names = accounts.Select(a => a.Name).ToHashSet();
        foreach (var a in accounts)
        {
            var tidy = TidyName(a.Name);
            if (tidy == a.Name || names.Contains(tidy)) continue; // names are unique; never rename onto another account
            a.Name = tidy;
            names.Add(tidy);
        }
        await db.SaveChangesAsync();
    }

    /// <summary>Guesses an account's role from its name, e.g. "Visa ••1234" → CreditCard, "Tfsa ••8812" → Investment.</summary>
    public static AccountRole Guess(string name)
    {
        var n = name.ToUpperInvariant();
        if (Regex.IsMatch(n, @"\b(VISA|MASTERCARD|AMEX|CREDIT CARD)\b")) return AccountRole.CreditCard;
        if (n.Contains("MORTGAGE")) return AccountRole.Mortgage;
        if (Regex.IsMatch(n, @"\b(TFSA|RRSP|RSP|RESP|INVEST\w*|DIRECT INVESTING)\b")) return AccountRole.Investment;
        if (n.Contains("SAVINGS")) return AccountRole.Savings;
        if (Regex.IsMatch(n, @"\b(CHEQUING|CHECKING|PERSONAL)\b")) return AccountRole.Chequing;
        return AccountRole.Other;
    }

    /// <summary>The category that money moved into an account of this role should get.</summary>
    public static CategoryRole DefaultCategory(AccountRole role, string name)
    {
        var n = name.ToUpperInvariant();
        return role switch
        {
            AccountRole.CreditCard => CategoryRole.CardPayment,
            AccountRole.Mortgage => CategoryRole.Mortgage,
            AccountRole.Savings => CategoryRole.Savings,
            AccountRole.Investment when n.Contains("TFSA") => CategoryRole.Tfsa,
            AccountRole.Investment when Regex.IsMatch(n, @"\bR?RSP\b") => CategoryRole.Rrsp,
            AccountRole.Investment => CategoryRole.Investments,
            _ => CategoryRole.Transfers,
        };
    }

    /// <summary>Last digits in the name ("Savings ••4521" → "4521"), which banks usually print in transfer descriptions.</summary>
    public static string? Digits(string name) => Regex.Match(name, @"(\d{3,})\D*$") is { Success: true } m ? m.Groups[1].Value : null;

    /// <summary>How accounts are grouped in filters, in display order.</summary>
    public static readonly string[] Groups = ["Chequing", "Savings", "VISA", "Cash", "Other"];

    /// <summary>Chequing, Savings (incl. TFSA/RRSP), VISA (credit cards), Cash, or Other (mortgage and the rest).</summary>
    public static string Group(AccountRole r) => r switch
    {
        AccountRole.Chequing => "Chequing",
        AccountRole.Savings or AccountRole.Investment => "Savings",
        AccountRole.CreditCard => "VISA",
        AccountRole.Cash => "Cash",
        _ => "Other",
    };

    /// <summary>Accounts whose balance is cash on hand (charted as "in the account").</summary>
    /// <summary>Accounts as multi-select options, grouped (Chequing, Savings, VISA, Cash, Other) and sorted by name in each group.</summary>
    public static IReadOnlyList<(int Key, string Name, string? Group)> Options(IEnumerable<Account> accounts) =>
        accounts.OrderBy(a => Array.IndexOf(Groups, Group(a.Role))).ThenBy(a => a.Name)
            .Select(a => (a.Id, a.Name, (string?)Group(a.Role))).ToList();

    public static bool IsCash(AccountRole r) => r is AccountRole.Chequing or AccountRole.Other;

    /// <summary>Accounts that hold savings; transfers within them aren't new savings.</summary>
    public static bool IsSavings(AccountRole r) => r is AccountRole.Savings or AccountRole.Investment;

    /// <summary>Sets role and target category on a newly created account.</summary>
    public static void Initialize(Account a, IReadOnlyDictionary<CategoryRole, int> categoryIds)
    {
        a.Role = Guess(a.Name);
        a.CategoryId = categoryIds.TryGetValue(DefaultCategory(a.Role, a.Name), out var id) ? id : null;
    }

    public static string Label(AccountRole r) => r switch
    {
        AccountRole.CreditCard => "Credit card (VISA)",
        AccountRole.Investment => "TFSA / RRSP / investment",
        AccountRole.Cash => "Cash (spending only, no balance)",
        _ => r.ToString(),
    };
}
