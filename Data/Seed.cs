using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Data;

public static class Seed
{
    static readonly (string Name, CategoryKind Kind)[] Categories =
    [
        ("Paycheque", CategoryKind.Income), ("Other Income", CategoryKind.Income),
        ("Groceries", CategoryKind.Expense), ("Dining", CategoryKind.Expense), ("Gas & Transport", CategoryKind.Expense),
        ("Housing", CategoryKind.Expense), ("Utilities", CategoryKind.Expense), ("Phone & Internet", CategoryKind.Expense),
        ("Subscriptions", CategoryKind.Expense), ("Shopping", CategoryKind.Expense), ("Kids", CategoryKind.Expense),
        ("Health", CategoryKind.Expense), ("Insurance", CategoryKind.Expense), ("Entertainment", CategoryKind.Expense),
        ("Travel", CategoryKind.Expense), ("Fees & Interest", CategoryKind.Expense), ("Other", CategoryKind.Expense),
        // Paying off the VISA and the mortgage count as spending; money moved to savings/TFSA/RRSP counts as saved.
        ("Credit Card Payments", CategoryKind.Expense), ("Mortgage", CategoryKind.Expense),
        ("Savings", CategoryKind.Savings), ("TFSA", CategoryKind.Savings), ("RRSP", CategoryKind.Savings), ("Investments", CategoryKind.Savings),
        ("Transfers", CategoryKind.Transfer),
        ("Donations", CategoryKind.Expense), ("Childcare", CategoryKind.Expense), ("Kids' Activities", CategoryKind.Expense),
    ];

    // Patterns match at the start of a word in the description. Longer patterns win.
    static readonly (string Category, string[] Patterns)[] Rules =
    [
        ("Paycheque", ["PAYROLL", "SALARY"]),
        ("Other Income", ["CANADA FED", "CANADA PRO", "TAX REFUND"]),
        ("Credit Card Payments", ["PAYMENT - THANK YOU", "PAYMENT THANK YOU", "PAIEMENT", "RBC VISA", "RBC MASTERCARD", "VISA PAYMENT", "MASTERCARD PAYMENT", "VISA CARD", "TD VISA", "CIBC VISA", "BMO VISA", "SCOTIA VISA", "AMEX", "CAPITAL ONE"]),
        ("Mortgage", ["MORTGAGE", "MTG PMT", "MORTGAGE PAYMENT"]),
        ("TFSA", ["TFSA", "TAX FREE SAVINGS", "TAX-FREE SAVINGS"]),
        ("RRSP", ["RRSP", "RSP", "SPOUSAL RSP"]),
        ("Savings", ["HIGH INTEREST SAVINGS", "HISA", "EQ BANK", "TANGERINE SAVINGS", "SAVINGS ACCOUNT"]),
        ("Transfers", ["ONLINE BANKING TRANSFER", "ONLINE TRANSFER", "WWW TRF", "TFR-TO", "TFR-FR"]),
        ("Investments", ["QUESTRADE", "WEALTHSIMPLE", "DIRECT INVESTING"]),
        ("Groceries", ["LOBLAWS", "NO FRILLS", "NOFRILLS", "SOBEYS", "FOOD BASICS", "FRESHCO", "ZEHRS", "FORTINOS", "SAFEWAY", "SAVE ON", "REAL CANADIAN", "FARM BOY", "INDEPENDENT", "COSTCO WHOLESALE", "METRO "]),
        ("Dining", ["UBER EATS", "UBEREATS", "DOORDASH", "SKIP THE DISHES", "SKIPTHEDISHES", "TIM HORTONS", "MCDONALD", "STARBUCKS", "SUBWAY", "A&W", "WENDY", "PIZZA", "HARVEY", "RESTAURANT"]),
        ("Gas & Transport", ["PETRO-CAN", "PETRO CAN", "ESSO", "SHELL", "PIONEER", "ULTRAMAR", "HUSKY", "COSTCO GAS", "UBER", "LYFT", "PRESTO", "PARKING"]),
        ("Housing", ["RENT ", "PROPERTY TAX"]),
        ("Utilities", ["HYDRO", "ENBRIDGE", "PUC "]),
        ("Phone & Internet", ["ROGERS", "BELL CANADA", "BELL MOBILITY", "TELUS", "FIDO", "KOODO", "FREEDOM MOBILE", "SHAW"]),
        ("Subscriptions", ["NETFLIX", "SPOTIFY", "DISNEY", "CRAVE", "APPLE.COM", "AMAZON PRIME", "YOUTUBE"]),
        ("Shopping", ["AMAZON", "AMZN", "WALMART", "WAL-MART", "CANADIAN TIRE", "BEST BUY", "WINNERS", "HOME DEPOT", "IKEA", "DOLLARAMA"]),
        ("Kids", ["TOYS", "CHILDREN'S PLACE", "CARTER"]),
        ("Health", ["SHOPPERS DRUG", "REXALL", "PHARM", "DENTAL", "CLINIC"]),
        ("Insurance", ["INSURANCE", "INTACT", "AVIVA", "BELAIR"]),
        ("Entertainment", ["CINEPLEX", "STEAM", "TICKETMASTER"]),
        ("Travel", ["AIR CANADA", "WESTJET", "PORTER", "HOTEL", "AIRBNB", "EXPEDIA"]),
        ("Fees & Interest", ["SERVICE FEE", "MONTHLY FEE", "ANNUAL FEE", "INTEREST", "NSF", "OVERDRAFT"]),
        ("Donations", ["CANADAHELPS", "DONATION", "UNITED WAY", "SALVATION ARMY", "RED CROSS", "SICKKIDS"]),
        ("Childcare", ["DAYCARE", "CHILD CARE", "CHILDCARE", "MONTESSORI", "YMCA CHILD"]),
        ("Kids' Activities", ["MINOR HOCKEY", "SOCCER", "SWIM", "DANCE", "GYMNASTICS", "CAMP "]),
    ];

    /// <summary>What the app uses each built-in category for (see CategoryRole).</summary>
    public static readonly Dictionary<string, CategoryRole> Roles = new()
    {
        ["Paycheque"] = CategoryRole.Paycheque, ["Credit Card Payments"] = CategoryRole.CardPayment, ["Mortgage"] = CategoryRole.Mortgage,
        ["Utilities"] = CategoryRole.Utilities, ["Savings"] = CategoryRole.Savings, ["TFSA"] = CategoryRole.Tfsa, ["RRSP"] = CategoryRole.Rrsp,
        ["Investments"] = CategoryRole.Investments, ["Transfers"] = CategoryRole.Transfers,
    };

    /// <summary>Categories that matter at tax time.</summary>
    static readonly Dictionary<string, TaxTag> TaxTags = new()
    {
        ["RRSP"] = TaxTag.Rrsp, ["TFSA"] = TaxTag.Tfsa, ["Donations"] = TaxTag.Donation, ["Health"] = TaxTag.Medical,
        ["Childcare"] = TaxTag.Childcare, ["Kids' Activities"] = TaxTag.KidsActivities,
    };

    public static async Task EnsureSeededAsync(BudgetDb db)
    {
        if (await db.Categories.AnyAsync()) return;

        db.Categories.AddRange(Categories.Select(c => new Category { Name = c.Name, Kind = c.Kind, TaxTag = TaxTags.GetValueOrDefault(c.Name), Role = Roles.GetValueOrDefault(c.Name) }));
        await db.SaveChangesAsync();

        var ids = await db.Categories.ToDictionaryAsync(c => c.Name, c => c.Id);
        foreach (var (category, patterns) in Rules)
            db.CategoryRules.AddRange(patterns.Select(p => new CategoryRule { Pattern = p, CategoryId = ids[category] }));
        await db.SaveChangesAsync();
    }
}
