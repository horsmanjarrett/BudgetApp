using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Tests;

/// <summary>Cash spending counts as spent in reports, but never changes an account's balance or counts as income.</summary>
public class CashTests : IDisposable
{
    readonly TestDb _db = new();
    readonly Account _chq;
    readonly Category _groceries, _dining;
    static readonly DateOnly Day = new(2026, 11, 14);

    public CashTests()
    {
        _chq = _db.Account();
        _groceries = _db.Category("Groceries");
        _dining = _db.Category("Dining");
    }

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task Cash_spending_counts_as_spent_without_income_or_a_balance()
    {
        await using (var db = _db.New())
            await CashService.AddAsync(db, new(Day, "Farmers market", 40m, _groceries.Id));

        await using var check = _db.New();
        var cash = await check.Accounts.SingleAsync(a => a.Role == AccountRole.Cash);
        Assert.False(cash.IncludeInNetWorth);
        var rows = await check.Transactions.Where(t => t.AccountId == cash.Id).ToListAsync();
        Assert.Equal(2, rows.Count);
        Assert.Equal(0m, rows.Sum(t => t.Amount)); // the Cash account always stays at $0
        Assert.Equal(rows[0].Id, rows[1].CashPairId);
        Assert.Equal(rows[1].Id, rows[0].CashPairId);

        var report = await Reporting.LoadRowsAsync(check, Day, Day);
        Assert.Equal(40m, Reporting.MoneyOut(report));
        Assert.Equal(0m, Reporting.MoneyIn(report));
        Assert.Equal(40m, Reporting.SpendingRanked(report, byMerchant: false).Single(r => r.Name == "Groceries").Amount);
    }

    [Fact]
    public async Task The_cash_part_of_a_card_purchase_takes_its_merchant_and_date_and_is_listed_with_it()
    {
        var bank = _db.Add(new Transaction { AccountId = _chq.Id, Date = Day, Amount = -60, Description = "Interac purchase — NO FRILLS #12",
            MerchantKey = "NO FRILLS", CategoryId = _groceries.Id, ImportKey = "nf" });

        await using (var db = _db.New())
            await CashService.AddAsync(db, new(Day.AddDays(3), "", 40m, _groceries.Id, CashForId: bank.Id));

        await using var check = _db.New();
        var part = Assert.Single((await CashService.PartsForAsync(check, [bank.Id]))[bank.Id]);
        Assert.Equal((-40m, "NO FRILLS", bank.Description), (part.Amount, part.MerchantKey, part.Description));
        Assert.Equal(-60m, (await check.Transactions.FindAsync(bank.Id))!.Amount); // the bank's record is untouched
        Assert.Equal(100m, Reporting.MoneyOut(await Reporting.LoadRowsAsync(check, Day.AddDays(-5), Day.AddDays(5))));
    }

    [Fact]
    public async Task Removing_cash_spending_removes_its_match_too()
    {
        int id;
        await using (var db = _db.New())
            id = (await CashService.AddAsync(db, new(Day, "Haircut", 25m, null))).Id;

        await using (var db = _db.New())
            await CashService.DeleteAsync(db, id);

        await using var check = _db.New();
        Assert.Empty(await check.Transactions.ToListAsync());
    }

    [Fact]
    public async Task Bank_transactions_cannot_be_removed_as_cash()
    {
        var bank = _db.Add(new Transaction { AccountId = _chq.Id, Date = Day, Amount = -5, Description = "X", ImportKey = "x" });
        await using var db = _db.New();
        await Assert.ThrowsAsync<InvalidOperationException>(() => CashService.DeleteAsync(db, bank.Id));
    }

    [Fact]
    public async Task Changing_a_merchant_s_category_never_moves_the_cash_match_out_of_Cash()
    {
        await using (var db = _db.New())
            await CashService.AddAsync(db, new(Day, "Tim Hortons", 3m, _dining.Id));
        var tx = new TransactionService(_db.Factory.Object);
        await using (var db = _db.New())
        {
            var expense = await db.Transactions.SingleAsync(t => t.Amount < 0);
            await tx.SetCategoryAsync(expense.Id, _groceries.Id);
        }

        await using var check = _db.New();
        var match = await check.Transactions.Include(t => t.Category).SingleAsync(t => t.Amount > 0);
        Assert.Equal(CategoryKind.Transfer, match.Category!.Kind);
        Assert.Equal(0, await tx.PairTransfersAsync());
    }

    [Fact]
    public async Task Unticking_all_changes_only_that_transaction()
    {
        Transaction Coffee(string key) => _db.Add(new Transaction { AccountId = _chq.Id, Date = Day, Amount = -2, Description = "TIM HORTONS",
            MerchantKey = "TIM HORTONS", ImportKey = key });
        var one = Coffee("a");
        var other = Coffee("b");
        var tx = new TransactionService(_db.Factory.Object);

        var change = await tx.SetCategoryAsync(one.Id, _dining.Id, allFromMerchant: false);

        Assert.Equal(0, change.OthersChanged);
        await using var check = _db.New();
        Assert.Equal(_dining.Id, (await check.Transactions.FindAsync(one.Id))!.CategoryId);
        Assert.Null((await check.Transactions.FindAsync(other.Id))!.CategoryId);
    }
}
