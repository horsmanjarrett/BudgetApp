using System.Text;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Tests;

/// <summary>Rules and bulk categorizing by pattern: *horton* → Dining for every Tim Hortons, wherever it is.</summary>
public class PatternTests : IDisposable
{
    readonly TestDb _db = new();
    readonly TransactionService _tx;
    readonly Account _chq;
    readonly Category _dining, _coffee;

    public PatternTests()
    {
        _tx = new TransactionService(_db.Factory.Object);
        _chq = _db.Account();
        _dining = _db.Category("Dining");
        _coffee = _db.Category("Coffee");
    }

    public void Dispose() => _db.Dispose();

    Transaction Txn(string description, string merchant, decimal amount = -2.10m, int? category = null, CategorySource source = CategorySource.None) =>
        _db.Add(new Transaction
        {
            AccountId = _chq.Id, Date = new(2026, 11, 14), Amount = amount, Description = description, MerchantKey = merchant,
            CategoryId = category, CategorySource = source, ImportKey = Guid.NewGuid().ToString("N"),
        });

    [Theory]
    [InlineData("*horton*", "Interac purchase — TIM HORTONS #22 SSM", "TIM HORTONS SSM", true)]
    [InlineData("*horton*", "TIMHORTONS ELLIOT LAKE", "TIMHORTONS ELLIOT LAKE", true)]
    [InlineData("tim*", "Interac purchase — TIM HORTONS #22", "TIM HORTONS", true)] // the merchant name starts with it
    [InlineData("tim*", "Interac purchase — JIM'S TIMBER", "JIMS TIMBER", false)]
    [InlineData("*horton?", "TIM HORTONS", "TIM HORTONS", true)]
    [InlineData("/tim ?hortons?/", "TIMHORTON #9", "TIMHORTON", true)]
    [InlineData("/^shell\\b/", "SHELLFISH SHACK", "SHELLFISH SHACK", false)]
    [InlineData("COSTCO GAS", "COSTCO GAS W512", "COSTCO GAS", true)] // plain words, as the old keyword rules
    [InlineData("COSTCO GAS", "BIGCOSTCO GAS", "BIGCOSTCO GAS", false)]
    public void Patterns_match_descriptions_and_merchant_names(string pattern, string description, string merchant, bool expected) =>
        Assert.Equal(expected, MatchPattern.Parse(pattern)!.IsMatch(description, merchant));

    [Theory]
    [InlineData("")]
    [InlineData("**")]
    [InlineData("/tim (hortons/")]
    public void Unusable_patterns_say_why(string pattern)
    {
        Assert.NotNull(MatchPattern.Problem(pattern));
        Assert.Null(MatchPattern.Parse(pattern));
    }

    [Fact]
    public async Task Applying_a_pattern_categorizes_every_matching_merchant_and_can_be_undone()
    {
        var ssm = Txn("Interac purchase — TIM HORTONS #22 SSM", "TIM HORTONS SSM", category: _coffee.Id, source: CategorySource.Manual);
        var elliot = Txn("TIM HORTONS #4410 ELLIOT LAKE", "TIM HORTONS");
        var other = Txn("METRO #187", "METRO");

        Assert.Equal(2, (await _tx.FindAsync("*horton*")).Count);
        var result = await _tx.ApplyPatternAsync("*horton*", _dining.Id, saveRule: false);

        Assert.Equal(2, result.Changed);
        await using (var db = _db.New())
        {
            Assert.All(await db.Transactions.Where(t => t.Id != other.Id).ToListAsync(),
                t => Assert.Equal((_dining.Id, CategorySource.Manual, false), (t.CategoryId, t.CategorySource, t.NeedsReview)));
            Assert.Null((await db.Transactions.FindAsync(other.Id))!.CategoryId);
            Assert.Empty(await db.CategoryRules.ToListAsync());
        }

        await _tx.UndoAsync(result.Before);
        await using var check = _db.New();
        Assert.Equal(_coffee.Id, (await check.Transactions.FindAsync(ssm.Id))!.CategoryId);
        Assert.Null((await check.Transactions.FindAsync(elliot.Id))!.CategoryId);
    }

    [Fact]
    public async Task Split_transactions_keep_their_parts()
    {
        var split = Txn("TIM HORTONS #22", "TIM HORTONS", amount: -20);
        await _tx.SaveSplitAsync(split.Id, [new() { CategoryId = _coffee.Id, Amount = 5 }, new() { CategoryId = _dining.Id, Amount = 15 }]);

        var result = await _tx.ApplyPatternAsync("*horton*", _dining.Id, saveRule: false);

        Assert.Equal(0, result.Changed);
        await using var db = _db.New();
        Assert.Null((await db.Transactions.FindAsync(split.Id))!.CategoryId);
        Assert.Equal(2, await db.TransactionSplits.CountAsync());
    }

    [Fact]
    public async Task A_saved_pattern_wins_over_history_on_future_imports()
    {
        // History says Tim Hortons is Coffee...
        Txn("TIM HORTONS #22", "TIM HORTONS", category: _coffee.Id, source: CategorySource.Manual);
        await _tx.ApplyPatternAsync("*horton*", _dining.Id, saveRule: true);
        // ...and an older, plain-word rule says the same.
        _db.Add(new CategoryRule { Pattern = "TIM", CategoryId = _coffee.Id });

        await using (var db = _db.New())
        {
            var rule = await db.CategoryRules.SingleAsync(r => r.Always);
            Assert.Equal(("*horton*", _dining.Id), (rule.Pattern, rule.CategoryId));
        }

        var csv = """
            "Account Type","Account Number","Transaction Date","Cheque Number","Description 1","Description 2","CAD$","USD$"
            Chequing,01234-5012345,11/20/2026,,"Interac purchase","TIM HORTONS #3311 ELLIOT LAKE",-3.45,
            """;
        await new ImportService(_db.Factory.Object).ImportAsync([("nov.csv", Encoding.UTF8.GetBytes(csv))], "x");

        await using var check = _db.New();
        var imported = await check.Transactions.SingleAsync(t => t.Amount == -3.45m);
        Assert.Equal((_dining.Id, false), (imported.CategoryId, imported.NeedsReview));
    }

    [Fact]
    public async Task Undo_also_takes_back_the_rule_it_saved()
    {
        Txn("TIM HORTONS #22", "TIM HORTONS");
        var first = await _tx.ApplyPatternAsync("*horton*", _coffee.Id, saveRule: true);
        var second = await _tx.ApplyPatternAsync("*horton*", _dining.Id, saveRule: true);

        await _tx.UndoPatternAsync(second);
        await using (var db = _db.New())
            Assert.Equal(_coffee.Id, (await db.CategoryRules.SingleAsync()).CategoryId);

        await _tx.UndoPatternAsync(first);
        await using var check = _db.New();
        Assert.Empty(await check.CategoryRules.ToListAsync());
        Assert.Null((await check.Transactions.SingleAsync()).CategoryId);
    }

    [Fact]
    public async Task Saving_the_same_pattern_again_updates_its_rule()
    {
        Txn("TIM HORTONS #22", "TIM HORTONS");
        await _tx.ApplyPatternAsync("*horton*", _coffee.Id, saveRule: true);
        await _tx.ApplyPatternAsync("*HORTON*", _dining.Id, saveRule: true);

        await using var db = _db.New();
        var rule = await db.CategoryRules.SingleAsync();
        Assert.Equal(_dining.Id, rule.CategoryId);
    }
}
