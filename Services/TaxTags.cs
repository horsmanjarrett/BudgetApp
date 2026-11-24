using BudgetApp.Data;

namespace BudgetApp.Services;

public static class TaxTags
{
    public static string Label(TaxTag t) => t switch
    {
        TaxTag.None => "—",
        TaxTag.Rrsp => "RRSP contributions",
        TaxTag.Tfsa => "TFSA contributions",
        TaxTag.Donation => "Charitable donations",
        TaxTag.Medical => "Medical expenses",
        TaxTag.Childcare => "Childcare",
        TaxTag.KidsActivities => "Kids' activities",
        TaxTag.ProfessionalDues => "Union / professional dues",
        _ => "Other deductible",
    };

    /// <summary>A short note on how each one is used at tax time.</summary>
    public static string Hint(TaxTag t) => t switch
    {
        TaxTag.Rrsp => "Deductible. Your RRSP slips show the exact amounts; contributions in Jan–Feb can count for the year before.",
        TaxTag.Tfsa => "Not deductible, but keep track so you don't go over your room.",
        TaxTag.Donation => "Tax credit for donations to registered charities. Keep the official receipts.",
        TaxTag.Medical => "Credit for costs above 3% of net income (or the yearly threshold). You can pick any 12-month period ending in the year.",
        TaxTag.Childcare => "Deductible, usually by the lower-income parent. Keep receipts with the provider's name.",
        TaxTag.KidsActivities => "No longer a federal credit, but some provinces have one, and some count as childcare (e.g. day camps).",
        TaxTag.ProfessionalDues => "Deductible; usually shown on your T4 (box 44).",
        TaxTag.OtherDeductible => "Anything else you want listed for whoever does your taxes.",
        _ => "",
    };
}
