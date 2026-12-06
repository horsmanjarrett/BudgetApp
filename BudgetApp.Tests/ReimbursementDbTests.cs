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

    /// <summary>An employer that pays both wages and expense claims: "ACME" is in both deposits.</summary>
    Category Paycheque() => _db.Add(new Category { Name = "Paycheque", Kind = CategoryKind.Income, Role = CategoryRole.Paycheque });

    [Fact]
    public async Task Paycheques_from_the_same_employer_are_not_filed_as_paybacks()
    {
        Expenses();
        var pay = Paycheque();
        await using (var db = _db.New())
            await db.Reimbursers.Where(r => r.Id == _acme.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.MatchText, "ACME"));
        var payroll = _db.Txn(_chequing, Sep(15), 2400, "Payroll Deposit ACME CORP");
        var categorized = _db.Txn(_chequing, Sep(16), 2400, "ACME CORP DIRECT DEP", pay.Id, CategorySource.History);
        var claim = _db.Txn(_chequing, Sep(20), 120, "ACME EXP PAYMENT");

        await using (var db = _db.New())
            Assert.Equal(1, await Reimbursements.MatchPaymentsAsync(db));

        await using var check = _db.New();
        Assert.Null((await check.Transactions.SingleAsync(t => t.Id == payroll.Id)).ReimburserId);
        Assert.Equal(pay.Id, (await check.Transactions.SingleAsync(t => t.Id == categorized.Id)).CategoryId);
        Assert.Equal(_acme.Id, (await check.Transactions.SingleAsync(t => t.Id == claim.Id)).ReimburserId);
    }

    [Fact]
    public async Task A_paycheque_filed_as_a_payback_automatically_goes_back_to_income()
    {
        Expenses();
        var pay = Paycheque();
        var payroll = _db.Txn(_chequing, Sep(15), 2400, "Payroll Deposit ACME CORP");
        await using (var db = _db.New())
            await Reimbursements.ApplyPaymentAsync(db, payroll.Id, _acme.Id); // what the old matcher did

        await using (var db = _db.New())
            Assert.Equal(1, await Reimbursements.UnfilePayAsync(db));

        await using var check = _db.New();
        var t = await check.Transactions.Include(x => x.Splits).SingleAsync(x => x.Id == payroll.Id);
        Assert.Equal(((int?)null, pay.Id, 0, true), (t.ReimburserId, t.CategoryId, t.Splits.Count, t.NeedsReview));
        Assert.Equal(150m, (await Reimbursements.StatusAsync(check)).Single().Owed);
        var rows = await Reporting.LoadRowsAsync(check, Sep(1), Sep(30));
        Assert.Equal(2400m, Reporting.MoneyIn(rows));
    }

    [Fact]
    public async Task A_payroll_deposit_you_marked_as_a_payback_yourself_stays_that_way()
    {
        Expenses();
        Paycheque();
        var payroll = _db.Txn(_chequing, Sep(15), 120, "Payroll Deposit ACME EXPENSE CLAIM");
        await using (var db = _db.New())
            await Reimbursements.SetAsync(db, payroll.Id, _acme.Id, notReimbursed: false);

        await using (var db = _db.New())
            Assert.Equal(0, await Reimbursements.UnfilePayAsync(db));

        await using var check = _db.New();
        Assert.Equal(_acme.Id, (await check.Transactions.SingleAsync(t => t.Id == payroll.Id)).ReimburserId);
    }
}
