using BudgetApp.Data;

namespace BudgetApp.Services;

public static class CategoryRoles
{
    public static string Label(CategoryRole r) => r switch
    {
        CategoryRole.None => "—",
        CategoryRole.Paycheque => "Paycheques (pay schedule)",
        CategoryRole.CardPayment => "Credit card payments",
        CategoryRole.Mortgage => "Mortgage payments",
        CategoryRole.Utilities => "Utility bills (amount varies)",
        CategoryRole.Savings => "Moves to savings",
        CategoryRole.Tfsa => "TFSA contributions",
        CategoryRole.Rrsp => "RRSP contributions",
        CategoryRole.Investments => "Other investments",
        CategoryRole.Transfers => "Transfers between accounts",
        _ => r.ToString(),
    };
}
