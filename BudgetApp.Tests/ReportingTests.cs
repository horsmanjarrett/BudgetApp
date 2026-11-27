namespace BudgetApp.Tests;

public class ReportingTests
{
    static readonly DateOnly Day = new(2026, 10, 1);
    const int Chequing = 1, Tfsa = 2, Visa = 3;

    static readonly Dictionary<int, Account> Accounts = new()
    {
        [Chequing] = new Account { Id = Chequing, Name = "Chequing", Role = AccountRole.Chequing },
        [Tfsa] = new Account { Id = Tfsa, Name = "TFSA", Role = AccountRole.Investment },
        [Visa] = new Account { Id = Visa, Name = "VISA", Role = AccountRole.CreditCard },
    };

    static TxRow Row(decimal amount, string category, CategoryKind? kind, int account = Chequing, string merchant = "", DateOnly? date = null,
        CategoryRole role = CategoryRole.None, int? categoryId = 1) =>
        new(0, date ?? Day, merchant, account, Accounts[account].Name, amount, kind is null ? null : categoryId, kind is null ? null : category, kind, merchant, Role: role);

    [Fact]
    public void Savings_transfers_are_neither_income_nor_spending_and_count_once()
    {
        TxRow[] rows =
        [
            Row(3000, "Paycheque", CategoryKind.Income),
            Row(-1200, "Mortgage", CategoryKind.Expense),
            Row(-500, "TFSA", CategoryKind.Savings),
            Row(500, "TFSA", CategoryKind.Savings, account: Tfsa), // the same transfer seen in the TFSA statement
            Row(-40, "", null),                                    // uncategorized spending
            Row(-300, "Transfers", CategoryKind.Transfer),
        ];
        Assert.Equal(3000m, Reporting.MoneyIn(rows));
        Assert.Equal(1240m, Reporting.MoneyOut(rows));
        Assert.Equal(500m, Reporting.ToSavings(rows, Accounts));
    }

    [Fact]
    public void Card_purchases_count_when_made_and_the_card_payment_does_not_count_again()
    {
        TxRow[] rows =
        [
            Row(4000, "Paycheque", CategoryKind.Income),
            Row(-2000, "Mortgage", CategoryKind.Expense, role: CategoryRole.Mortgage),
            Row(-300, "Groceries", CategoryKind.Expense, account: Visa),
            Row(-100, "Gas & Transport", CategoryKind.Expense, account: Visa),
            // Paying last month's card bill: out of chequing, into the card.
            Row(-900, "Credit Card Payments", CategoryKind.Expense, role: CategoryRole.CardPayment),
            Row(900, "Credit Card Payments", CategoryKind.Expense, account: Visa, role: CategoryRole.CardPayment),
            Row(-500, "TFSA", CategoryKind.Savings),
        ];
        var withCard = Reporting.CountCardPurchases(rows, cardIncluded: true);
        Assert.Equal(2400m, Reporting.MoneyOut(withCard));                  // mortgage + this month's card purchases
        Assert.Equal(500m, Reporting.ToSavings(withCard, Accounts));
        Assert.Equal(1100m, Reporting.MoneyIn(withCard) - Reporting.MoneyOut(withCard) - Reporting.ToSavings(withCard, Accounts)); // unspent

        // Chequing only: the card payment is the only sign of card spending, so it counts.
        var chequingOnly = Reporting.CountCardPurchases(rows.Where(r => r.AccountId == Chequing), cardIncluded: false);
        Assert.Equal(2900m, Reporting.MoneyOut(chequingOnly));
    }

    [Fact]
    public void Breakdown_splits_each_month_by_merchant_with_shares_over_the_whole_range()
    {
        Period Month(int m) => new(new DateOnly(2026, m, 1), new DateOnly(2026, m, DateTime.DaysInMonth(2026, m)), $"M{m}");
        TxRow Bill(int month, string merchant, decimal amount) => Row(-amount, "Utilities", CategoryKind.Expense, merchant: merchant, date: new DateOnly(2026, month, 15));
        TxRow[] rows =
        [
            Bill(1, "PUC", 120), Bill(1, "ENBRIDGE", 60), Bill(1, "RELIANCE", 20),
            Bill(2, "PUC", 60), Bill(2, "ENBRIDGE", 30), Bill(2, "RELIANCE", 10),
            Row(25, "Utilities", CategoryKind.Expense, merchant: "PUC", date: new DateOnly(2026, 2, 20)), // a refund lowers February's PUC
        ];
        var b = Reporting.Breakdown(rows, [Month(1), Month(2), Month(3)], byMerchant: true);

        Assert.Equal(["PUC", "ENBRIDGE", "RELIANCE"], b.Parts.Select(p => p.Name));
        Assert.Equal([0.56, 0.33, 0.11], b.Parts.Select(p => Math.Round(p.Share, 2))); // 155, 90 and 30 of 275
        Assert.Equal(275m, b.Total);
        Assert.Equal([200m, 75m, 0m], b.Bars.Select(x => x.Total));
        Assert.Equal([35m, 30m, 10m], b.Bars[1].Amounts);
    }

    [Fact]
    public void Breakdown_folds_small_parts_into_other()
    {
        var rows = Enumerable.Range(1, 8).Select(i => Row(-i * 10, "Shopping", CategoryKind.Expense, merchant: $"SHOP {i}")).ToList();
        var b = Reporting.Breakdown(rows, [new Period(Day, Day.AddDays(30), "Oct")], byMerchant: true, maxParts: 4);
        Assert.Equal(["SHOP 8", "SHOP 7", "SHOP 6", "Other"], b.Parts.Select(p => p.Name));
        Assert.Equal(150m, b.Parts[^1].Total); // 10 + 20 + 30 + 40 + 50
        Assert.Equal(360m, b.Total);
    }

    [Fact]
    public void Category_totals_list_income_first_with_shares()
    {
        TxRow[] rows =
        [
            Row(-300, "Groceries", CategoryKind.Expense, categoryId: 10),
            Row(-100, "Dining", CategoryKind.Expense, categoryId: 11),
            Row(2000, "Paycheque", CategoryKind.Income, categoryId: 12),
        ];
        var totals = Reporting.CategoryTotals(rows);
        Assert.Equal(["Paycheque", "Groceries", "Dining"], totals.Select(t => t.Name));
        Assert.Equal(300m, totals[1].Total);
        Assert.Equal(0.75, totals[1].Share!.Value, 3);
        Assert.Equal(1.0, totals[0].Share!.Value, 3);
    }

    [Fact]
    public void Biggest_one_off_skips_regular_bills_and_usual_shops()
    {
        TxRow[] rows =
        [
            Row(-1500, "Mortgage", CategoryKind.Expense, role: CategoryRole.Mortgage, merchant: "RBC MTG"),
            Row(-900, "Credit Card Payments", CategoryKind.Expense, role: CategoryRole.CardPayment, merchant: "RBC VISA"),
            Row(-240, "Groceries", CategoryKind.Expense, account: Visa, merchant: "COSTCO"),
            Row(-120, "Utilities", CategoryKind.Expense, merchant: "ENBRIDGE"),
            Row(-372.51m, "Shopping", CategoryKind.Expense, account: Visa, merchant: "CANADIAN TIRE"),
        ];
        HashSet<(int, string)> recurring = [(Chequing, "ENBRIDGE")];
        var routine = new Dictionary<string, decimal> { ["COSTCO"] = 230 };

        var biggest = Reporting.BiggestOneOff(rows, recurring, routine);
        Assert.Equal("CANADIAN TIRE", biggest?.MerchantKey);

        // An unusually big shop at a routine merchant does count.
        var bigShop = Reporting.BiggestOneOff([.. rows, Row(-600, "Groceries", CategoryKind.Expense, account: Visa, merchant: "COSTCO")], recurring, routine);
        Assert.Equal(-600m, bigShop?.Amount);
    }

    [Fact]
    public void Routine_merchants_need_four_different_months()
    {
        var rows = Enumerable.Range(0, 4).Select(i => Row(-100 - i * 10, "Groceries", CategoryKind.Expense, merchant: "NO FRILLS", date: Day.AddMonths(-i)))
            .Append(Row(-50, "Dining", CategoryKind.Expense, merchant: "ONE TIME CAFE"))
            .ToList();
        var routine = Reporting.RoutineMerchants(rows);
        Assert.Equal(["NO FRILLS"], routine.Keys);
        Assert.Equal(120m, routine["NO FRILLS"]); // median of 100, 110, 120, 130 (upper middle)
    }
}

public class NamingTests
{
    [Theory]
    [InlineData("Visa ••4417", AccountRole.CreditCard)]
    [InlineData("Tfsa ••7731", AccountRole.Investment)]
    [InlineData("High Interest Savings ••5518", AccountRole.Savings)]
    [InlineData("Personal Chequing ••1042", AccountRole.Chequing)]
    [InlineData("RBC Mortgage", AccountRole.Mortgage)]
    public void Guesses_account_roles(string name, AccountRole expected) => Assert.Equal(expected, AccountRoles.Guess(name));

    [Theory]
    [InlineData("Tfsa ••7731", "TFSA ••7731")]
    [InlineData("Rrsp Spousal", "RRSP Spousal")]
    [InlineData("Visa ••4417", "VISA ••4417")]
    [InlineData("Chequing", "Chequing")]
    public void Capitalizes_account_abbreviations(string name, string expected) => Assert.Equal(expected, AccountRoles.TidyName(name));

    [Theory]
    [InlineData(AccountRole.CreditCard, "VISA ••4417", CategoryRole.CardPayment)]
    [InlineData(AccountRole.Investment, "TFSA ••7731", CategoryRole.Tfsa)]
    [InlineData(AccountRole.Investment, "RRSP ••2290", CategoryRole.Rrsp)]
    [InlineData(AccountRole.Chequing, "Chequing", CategoryRole.Transfers)]
    public void Picks_the_category_for_money_moved_into_an_account(AccountRole role, string name, CategoryRole expected) =>
        Assert.Equal(expected, AccountRoles.DefaultCategory(role, name));

    [Theory]
    [InlineData("TIM HORTONS #2214", "", "TIM HORTONS")]
    [InlineData("Pre-authorized Debit", "ENBRIDGE GAS", "ENBRIDGE GAS")]
    public void Turns_descriptions_into_merchant_names(string d1, string d2, string expected) => Assert.Equal(expected, Merchant.Key(d1, d2));

    [Fact]
    public void Phone_security_code_is_the_start_of_the_fingerprint() =>
        Assert.Equal("BA09 AA99 290C FE30", PhoneHttps.Code("ba09aa99290cfe30e1d2"));
}
