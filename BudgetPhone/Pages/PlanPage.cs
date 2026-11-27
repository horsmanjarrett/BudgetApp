using BudgetPhone.Services;

namespace BudgetPhone.Pages;

/// <summary>Budgets, bills coming up, savings goals, net worth and the mortgage, in one scroll.</summary>
public class PlanPage(ApiClient api) : BudgetPage(api, "Plan")
{
    protected override async Task<IEnumerable<View>> BuildAsync()
    {
        // Ask for everything at once; the PC answers each part separately.
        var budgets = Api.GetAsync<List<BudgetDto>>("api/budgets");
        var bills = Api.GetAsync<List<BillDto>>("api/bills?days=14");
        var goals = Api.GetAsync<List<GoalDto>>("api/goals");
        var worth = Api.GetAsync<NetWorthDto>("api/net-worth");
        var mortgage = Api.GetAsync<MortgageDto?>("api/mortgage");
        await Task.WhenAll(budgets, bills, goals, worth, mortgage);

        var views = new List<View>();
        if (budgets.Result.Count > 0)
            views.Add(Ui.Card([Ui.Title("Budgets"), .. budgets.Result.Select(BudgetRow)]));

        views.Add(Ui.Card([Ui.Title("Bills in the next 2 weeks"),
            .. bills.Result.Count == 0
                ? [Ui.Caption("Nothing confirmed is due. Confirm bills on the PC's Bills & recurring page.")]
                : bills.Result.Select(b => (View)Ui.Row($"{Fmt.Date(b.Due, "ddd MMM d")} · {b.Name}{(b.Missed ? " · missed" : "")}",
                    Fmt.Money(b.Amount), b.Amount > 0 ? Fmt.Good : null))]));

        foreach (var g in goals.Result)
            views.Add(Ui.Card(
                Ui.Title(g.Name),
                Ui.Row($"{Fmt.Money(g.Saved)} of {Fmt.Money(g.Target)}", g.Status switch { GoalStatus.Done => "Reached", GoalStatus.OnTrack => "▲ On track", GoalStatus.Behind => "▼ Behind", _ => "" },
                    g.Status == GoalStatus.Behind ? Fmt.Bad : Fmt.Good),
                new ProgressBar { Progress = g.Target <= 0 ? 1 : (double)Math.Clamp(g.Saved / g.Target, 0, 1), HeightRequest = 10 },
                g.NeededPerMonth is { } need && g.TargetDate is { } by ? Ui.Caption($"Need {Fmt.Money(need)} a month to reach it by {Fmt.Date(by, "MMM yyyy")}") : null));

        var w = worth.Result;
        views.Add(Ui.Card(Ui.Title("Net worth"), Ui.Row("Own", Fmt.Money(w.Assets)), Ui.Row("Owe", Fmt.Money(w.Liabilities)),
            Ui.Row("Net worth", Fmt.Money(w.Net), bold: true)));

        if (mortgage.Result is { } m)
            views.Add(Ui.Card(
                Ui.Title(m.Name),
                Ui.Row("Rate", $"{m.RatePct:0.00}%"),
                Ui.Row("Balance today", Fmt.Money(m.BalanceToday)),
                m.NextPayment is { } p ? Ui.Row($"Next payment {Fmt.Date(p.Date)}", Fmt.Money(p.Payment)) : null,
                m.NextPayment is { } p2 ? Ui.Caption($"{Fmt.Money(p2.Interest)} interest · {Fmt.Money(p2.Principal)} principal") : null,
                Ui.Row($"Renewal {Fmt.Date(m.RenewalDate, "MMM yyyy")}", Fmt.Money(m.BalanceAtRenewal)),
                Ui.Row("Paid off", m.PayoffDate is { } d ? Fmt.Date(d, "MMM yyyy") : "never at this payment"),
                Ui.Caption($"{Fmt.Money(m.InterestLeft)} interest left if the rate stays the same. Try what-ifs on the PC.")));
        return views;
    }

    /// <summary>A budget with spending so far as a bar; also used on Home.</summary>
    public static View BudgetRow(BudgetDto b)
    {
        var color = b.Status switch { BudgetStatus.Over => Fmt.Bad, BudgetStatus.Close => Fmt.Warn, _ => Fmt.Blue };
        var status = b.Status switch { BudgetStatus.Over => "▲ over", BudgetStatus.Close => "! close", _ => "on track" };
        return new VerticalStackLayout
        {
            Spacing = 2,
            Children =
            {
                Ui.Row($"{b.Name} · per {b.Per}", $"{Fmt.Money(b.Spent)} of {Fmt.Money(b.Budget)}"),
                new ProgressBar { Progress = b.Budget <= 0 ? 1 : (double)Math.Clamp(b.Spent / b.Budget, 0, 1), ProgressColor = color, HeightRequest = 8 },
                Ui.Text($"{status} · {(b.Remaining >= 0 ? $"{Fmt.Money(b.Remaining)} left" : $"{Fmt.Money(-b.Remaining)} over")} · on pace for {Fmt.Money(b.Projected)}", color, size: 12),
            },
        };
    }
}
