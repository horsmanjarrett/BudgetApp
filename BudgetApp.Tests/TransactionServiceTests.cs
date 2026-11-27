using Microsoft.EntityFrameworkCore;
using Moq;

namespace BudgetApp.Tests;

/// <summary>TransactionService against a test database, through a mocked IDbContextFactory.</summary>
public class TransactionServiceTests : IDisposable
{
    readonly TestDb _db = new();
    readonly TransactionService _service;
    readonly Account _chequing;
    readonly Category _groceries, _dining;
    static readonly DateOnly Day = new(2026, 10, 1);

    public TransactionServiceTests()
    {
        _service = new TransactionService(_db.Factory.Object);
        _chequing = _db.Account();
        (_groceries, _dining) = (_db.Category("Groceries"), _db.Category("Dining"));
    }

    public void Dispose() => _db.Dispose();

    Transaction Load(int id)
    {
        using var db = _db.New();
        return db.Transactions.AsNoTracking().Single(t => t.Id == id);
    }

    [Fact]
    public async Task Categorizing_one_transaction_files_every_other_from_the_same_merchant()
    {
        var first = _db.Txn(_chequing, Day, -40, "NOFRILLS", review: true);
        var second = _db.Txn(_chequing, Day.AddDays(7), -55, "NOFRILLS", _dining.Id, CategorySource.History);
        var other = _db.Txn(_chequing, Day, -12, "TIM HORTONS", _dining.Id, CategorySource.Manual);

        var change = await _service.SetCategoryAsync(first.Id, _groceries.Id);

        Assert.Equal(("NOFRILLS", "Groceries", 1), (change.MerchantKey, change.CategoryName, change.OthersChanged));
        foreach (var id in new[] { first.Id, second.Id })
            Assert.Equal((_groceries.Id, CategorySource.Manual, false), (Load(id).CategoryId, Load(id).CategorySource, Load(id).NeedsReview));
        Assert.Equal(_dining.Id, Load(other.Id).CategoryId);
    }

    [Fact]
    public async Task Undo_puts_every_changed_transaction_back()
    {
        var first = _db.Txn(_chequing, Day, -40, "NOFRILLS", review: true);
        var second = _db.Txn(_chequing, Day.AddDays(7), -55, "NOFRILLS", _dining.Id, CategorySource.History);

        var change = await _service.SetCategoryAsync(first.Id, _groceries.Id);
        await _service.UndoAsync(change.Before);

        Assert.Equal((null, CategorySource.None, true), (Load(first.Id).CategoryId, Load(first.Id).CategorySource, Load(first.Id).NeedsReview));
        Assert.Equal((_dining.Id, CategorySource.History, false), (Load(second.Id).CategoryId, Load(second.Id).CategorySource, Load(second.Id).NeedsReview));
    }

    [Fact]
    public async Task Clearing_a_category_only_affects_that_transaction()
    {
        var first = _db.Txn(_chequing, Day, -40, "NOFRILLS", _groceries.Id, CategorySource.Manual);
        var second = _db.Txn(_chequing, Day.AddDays(7), -55, "NOFRILLS", _groceries.Id, CategorySource.Manual);

        var change = await _service.SetCategoryAsync(first.Id, null);

        Assert.Equal(0, change.OthersChanged);
        Assert.Equal((null, true), (Load(first.Id).CategoryId, Load(first.Id).NeedsReview));
        Assert.Equal(_groceries.Id, Load(second.Id).CategoryId);
    }

    [Fact]
    public async Task Split_transactions_keep_their_parts_when_the_merchant_is_categorized()
    {
        var plain = _db.Txn(_chequing, Day, -40, "WALMART");
        var split = _db.Txn(_chequing, Day, -100, "WALMART");
        Assert.Null(await _service.SaveSplitAsync(split.Id, [new() { CategoryId = _groceries.Id, Amount = 70 }, new() { CategoryId = _dining.Id, Amount = 30 }]));

        await _service.SetCategoryAsync(plain.Id, _dining.Id);

        Assert.Null(Load(split.Id).CategoryId);
        using var db = _db.New();
        Assert.Equal([-70m, -30m], db.TransactionSplits.Where(s => s.TransactionId == split.Id).OrderBy(s => s.Id).Select(s => s.Amount));
    }

    [Fact]
    public async Task Reports_see_each_split_part_in_its_own_category()
    {
        var t = _db.Txn(_chequing, Day, -100, "WALMART");
        _db.Txn(_chequing, Day.AddMonths(-2), -10, "OLDER");
        await _service.SaveSplitAsync(t.Id, [new() { CategoryId = _groceries.Id, Amount = 70, Note = "food" }, new() { CategoryId = _dining.Id, Amount = 30 }]);

        await using var db = _db.New();
        var rows = await Reporting.LoadRowsAsync(db, Day.AddDays(-7), Day.AddDays(7));

        Assert.Equal([("WALMART [split: food]", -70m, "Groceries"), ("WALMART [split]", -30m, "Dining")],
            rows.OrderBy(r => r.Amount).Select(r => (r.Description, r.Amount, r.CategoryName!)));
    }

    [Theory]
    [InlineData(70, 20,"Parts add up to $90.00 but the transaction is $100.00.")]
    [InlineData(100, 0, "Every part needs an amount above zero.")]
    public async Task Splits_must_add_up_to_the_transaction(decimal a, decimal b, string error)
    {
        var t = _db.Txn(_chequing, Day, -100, "WALMART");
        Assert.Equal(error, await _service.SaveSplitAsync(t.Id, [new() { CategoryId = _groceries.Id, Amount = a }, new() { CategoryId = _dining.Id, Amount = b }]));
    }

    [Fact]
    public async Task Removing_a_split_sends_the_transaction_back_for_review()
    {
        var t = _db.Txn(_chequing, Day, -100, "WALMART");
        await _service.SaveSplitAsync(t.Id, [new() { CategoryId = _groceries.Id, Amount = 60 }, new() { CategoryId = _dining.Id, Amount = 40 }]);

        await _service.RemoveSplitAsync(t.Id);

        using var db = _db.New();
        Assert.Empty(db.TransactionSplits);
        Assert.True(Load(t.Id).NeedsReview);
    }

    [Fact]
    public async Task Accepting_confirms_only_transactions_that_have_a_suggestion()
    {
        var suggested = _db.Txn(_chequing, Day, -40, "NOFRILLS", _groceries.Id, CategorySource.History, review: true);
        var blank = _db.Txn(_chequing, Day, -12, "MYSTERY", review: true);

        Assert.Equal(1, await _service.AcceptAsync([suggested.Id, blank.Id]));
        Assert.Equal((CategorySource.Manual, false), (Load(suggested.Id).CategorySource, Load(suggested.Id).NeedsReview));
        Assert.True(Load(blank.Id).NeedsReview);
    }

    [Fact]
    public async Task Each_call_opens_its_own_database_context()
    {
        var t = _db.Txn(_chequing, Day, -40, "NOFRILLS");
        _db.Factory.Invocations.Clear();

        await _service.SetCategoryAsync(t.Id, _groceries.Id);
        await _service.AcceptAsync([t.Id]);

        _db.Factory.Verify(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task A_missing_transaction_is_an_error()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.SetCategoryAsync(999, _groceries.Id));
        Assert.Equal("Transaction not found.", await _service.SaveSplitAsync(999, [new() { CategoryId = _groceries.Id, Amount = 1 }, new() { CategoryId = _dining.Id, Amount = 1 }]));
    }
}
