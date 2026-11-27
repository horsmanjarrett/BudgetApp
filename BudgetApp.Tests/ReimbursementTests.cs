namespace BudgetApp.Tests;

public class ReimbursementTests
{
    const int Travel = 1, Meals = 2, Work = 3;
    static OwedItem Expense(int day, int category, decimal amount) =>
        new(day, new DateOnly(2026, 9, day), $"expense {day}", category, category.ToString(), amount, amount);

    static readonly OwedItem[] Expenses = [Expense(3, Travel, 300), Expense(4, Meals, 50), Expense(20, Travel, 200)];

    [Fact]
    public void Payments_pay_back_the_oldest_expenses_first()
    {
        var owed = Reimbursements.Outstanding(Expenses, paid: 320);
        Assert.Equal([(4, 30m), (20, 200m)], owed.Select(o => (o.TransactionId, o.StillOwed)));
        Assert.Empty(Reimbursements.Outstanding(Expenses, paid: 550));
        Assert.Equal(550m, Reimbursements.Outstanding(Expenses, paid: 0).Sum(o => o.StillOwed));
    }

    [Fact]
    public void A_payment_takes_the_categories_of_what_it_pays_back()
    {
        var parts = Reimbursements.Allocate(Reimbursements.Outstanding(Expenses, 0), 350, fallbackCategory: Work);
        Assert.Equal(new Dictionary<int, decimal> { [Travel] = 300, [Meals] = 50 }, parts);
    }

    [Fact]
    public void Paying_more_than_is_owed_puts_the_rest_in_the_fallback_category()
    {
        var parts = Reimbursements.Allocate(Reimbursements.Outstanding(Expenses, 0), 600, fallbackCategory: Work);
        Assert.Equal(new Dictionary<int, decimal> { [Travel] = 500, [Meals] = 50, [Work] = 50 }, parts);

        var nothingOwed = Reimbursements.Allocate([], 75, fallbackCategory: Work);
        Assert.Equal(new Dictionary<int, decimal> { [Work] = 75 }, nothingOwed);
    }

    [Fact]
    public void Recognises_payments_by_their_statement_text()
    {
        var p = new Reimburser { MatchText = "northshore health exp" };
        Assert.True(Reimbursements.Matches(new Transaction { Description = "Deposit — NORTHSHORE HEALTH EXP CLAIM", MerchantKey = "NORTHSHORE HEALTH EXP CLAIM" }, p));
        Assert.False(Reimbursements.Matches(new Transaction { Description = "Payroll Deposit — NORTHSHORE HEALTH CENTRE", MerchantKey = "NORTHSHORE HEALTH CENTRE" }, p));
        Assert.False(Reimbursements.Matches(new Transaction { Description = "anything" }, new Reimburser { MatchText = " " }));
    }
}
