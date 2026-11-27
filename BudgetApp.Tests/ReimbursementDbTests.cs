using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Tests;

/// <summary>Filing payments from a business that pays you back, against a test database.</summary>
public class ReimbursementDbTests : IDisposable
{
    readonly TestDb _db = new();
    readonly Account _chequing;
    readonly Reimburser _acme;
    readonly Category _work, _dining;

    public ReimbursementDbTests()
    {
        _chequing = _db.Account();
        _acme = _db.Add(new Reimburser { Name = "Acme", MatchText = "ACME EXP" });
        _work = _db.Category("Work expenses", reimburserId: _acme.Id);
        _dining = _db.Category("Dining");
    }

    public void Dispose() => _db.Dispose();

    static DateOnly Sep(int day) => new(2026, 9, day);

    /// <summary>$100 in the Work category (paid back by Acme), $50 of dining marked for Acme, and a $40 personal one in Work.</summary>
    (Transaction Hotel, Transaction Lunch, Transaction Personal) Expenses()
    {
        var hotel = _db.Txn(_chequing, Sep(1), -100, "HOTEL", _work.Id);
        var lunch = _db.Txn(_chequing, Sep(5), -50, "BISTRO", _dining.Id);
        var personal = _db.Txn(_chequing, Sep(6), -40, "BOOKSTORE", _work.Id);
        using var db = _db.New();
        db.Transactions.Where(t => t.Id == lunch.Id).ExecuteUpdate(s => s.SetProperty(t => t.ReimburserId, _acme.Id));
        db.Transactions.Where(t => t.Id == personal.Id).ExecuteUpdate(s => s.SetProperty(t => t.NotReimbursed, true));
        return (hotel, lunch, personal);
    }

    [Fact]
    public async Task Owed_counts_the_category_and_marked_spending_but_not_personal_items()
    {
        Expenses();
        await using var db = _db.New();
        var status = Assert.Single(await Reimbursements.StatusAsync(db));
        Assert.Equal((150m, 0m, 150m), (status.Spent, status.Paid, status.Owed));
        Assert.Equal(150m, await Reimbursements.TotalOwedAsync(db));
    }

    [Fact]
    public async Task A_matching_payment_is_filed_against_the_oldest_expenses_in_their_categories()
    {
        Expenses();
        var payment = _db.Txn(_chequing, Sep(20), 120, "ACME EXP PAYMENT");

        await using (var db = _db.New())
            Assert.Equal(1, await Reimbursements.MatchPaymentsAsync(db));

        await using var check = _db.New();
        var t = await check.Transactions.Include(x => x.Splits).SingleAsync(x => x.Id == payment.Id);
        Assert.Equal((_acme.Id, (int?)null, false), (t.ReimburserId, t.CategoryId, t.NeedsReview));
        Assert.Equal([(_work.Id, 100m), (_dining.Id, 20m)], t.Splits.OrderBy(s => s.Amount).Reverse().Select(s => (s.CategoryId!.Value, s.Amount)));
        Assert.Equal(30m, (await Reimbursements.StatusAsync(check)).Single().Owed);
    }

    [Fact]
    public async Task Matching_twice_does_not_file_a_payment_again()
    {
        Expenses();
        _db.Txn(_chequing, Sep(20), 120, "ACME EXP PAYMENT");
        await using var db = _db.New();
        await Reimbursements.MatchPaymentsAsync(db);
        Assert.Equal(0, await Reimbursements.MatchPaymentsAsync(db));
    }

    [Fact]
    public async Task A_payment_that_covers_one_category_takes_it_without_splitting()
    {
        Expenses();
        var payment = _db.Txn(_chequing, Sep(20), 80, "ACME EXP PAYMENT");
        await using (var db = _db.New()) await Reimbursements.ApplyPaymentAsync(db, payment.Id, _acme.Id);

        await using var check = _db.New();
        var t = await check.Transactions.Include(x => x.Splits).SingleAsync(x => x.Id == payment.Id);
        Assert.Equal(_work.Id, t.CategoryId);
        Assert.Empty(t.Splits);
    }

    [Fact]
    public async Task Unmarking_a_payment_removes_its_filing_and_asks_for_a_category()
    {
        Expenses();
        var payment = _db.Txn(_chequing, Sep(20), 120, "ACME EXP PAYMENT");
        await using (var db = _db.New()) await Reimbursements.ApplyPaymentAsync(db, payment.Id, _acme.Id);

        await using (var db = _db.New()) await Reimbursements.SetAsync(db, payment.Id, null, notReimbursed: false);

        await using var check = _db.New();
        var t = await check.Transactions.Include(x => x.Splits).SingleAsync(x => x.Id == payment.Id);
        Assert.Equal(((int?)null, (int?)null, true), (t.ReimburserId, t.CategoryId, t.NeedsReview));
        Assert.Empty(t.Splits);
        Assert.Equal(150m, (await Reimbursements.StatusAsync(check)).Single().Owed);
    }

    [Fact]
    public async Task Marking_spending_personal_takes_it_off_what_is_owed()
    {
        var (hotel, _, _) = Expenses();
        await using var db = _db.New();
        await Reimbursements.SetAsync(db, hotel.Id, null, notReimbursed: true);
        Assert.Equal(50m, await Reimbursements.TotalOwedAsync(db));
    }

    [Fact]
    public async Task Deleting_a_business_clears_its_marks()
    {
        var (_, lunch, _) = Expenses();
        await using (var db = _db.New()) await Reimbursements.DeleteAsync(db, _acme.Id);

        await using var check = _db.New();
        Assert.Empty(check.Reimbursers);
        Assert.Null((await check.Transactions.SingleAsync(t => t.Id == lunch.Id)).ReimburserId);
        Assert.Null((await check.Categories.SingleAsync(c => c.Id == _work.Id)).ReimburserId);
    }
}
