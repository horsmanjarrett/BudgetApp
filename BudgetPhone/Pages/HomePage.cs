using BudgetPhone.Services;

namespace BudgetPhone.Pages;

/// <summary>This month at a glance, like the PC dashboard.</summary>
public class HomePage(ApiClient api) : BudgetPage(api, "Home")
{
    protected override async Task<IEnumerable<View>> BuildAsync()
    {
        var d = await Api.GetAsync<DashboardDto>("api/dashboard");
        var views = new List<View>
        {
            new Label { Text = d.Month, Style = (Style)Application.Current!.Resources["Title"], FontSize = 22 },
            // Income = spent (VISA purchases included) + saved + unspent.
            Ui.Tiles(("Income", Fmt.Money(d.In), Fmt.Good), (d.Net - d.ToSavings >= 0 ? "Unspent" : "Overspent", Fmt.Money(d.Net - d.ToSavings), Fmt.NetColor(d.Net - d.ToSavings)),
                     ("Saved", Fmt.Money(d.ToSavings), null), ("Spent", Fmt.Money(d.Out), null)),
        };

        if (d.NeedsReview > 0)
        {
            var review = new Button { Text = $"Review {d.NeedsReview} transaction(s)" };
            review.Clicked += async (_, _) => await Shell.Current.GoToAsync("//main/transactions?review=true");
            views.Add(review);
            views.Add(new BoxView { HeightRequest = 10, Color = Colors.Transparent });
        }

        if (d.LowBeforePayday is { } low)
            views.Add(Ui.Card(
                Ui.Title($"Lowest before payday {Fmt.Date(low.Payday)}"),
                Ui.Row("Balance today", Fmt.Money(low.TodayBalance)),
                Ui.Row($"Bills & pay only · {Day(low.LowCertainDate)}", Fmt.Money(low.LowCertain), low.LowCertain < 0 ? Fmt.Bad : null, bold: true),
                Ui.Row($"With usual spending · {Day(low.LowTypicalDate)}", Fmt.Money(low.LowTypical), low.LowTypical < 0 ? Fmt.Bad : null)));

        if (d.BudgetsToWatch.Count > 0)
            views.Add(Ui.Card([Ui.Title("Budgets to watch"), .. d.BudgetsToWatch.Select(PlanPage.BudgetRow)]));

        if (d.TopSpending.Count > 0)
        {
            var max = d.TopSpending.Max(t => t.Amount);
            views.Add(Ui.Card([Ui.Title("Spending this month"), .. d.TopSpending.Select(t => Ui.BarRow(t.Name, t.Amount, max))]));
        }
        return views;
    }

    static string Day(DateOnly d) => d == Fmt.Today ? "today" : Fmt.Date(d, "ddd MMM d");
}
