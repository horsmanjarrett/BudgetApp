using BudgetPhone.Services;

namespace BudgetPhone.Pages;

/// <summary>Income, spending and savings for a period, month by month, and where the money went.</summary>
public class ReportsPage : BudgetPage
{
    static DateOnly Today => Fmt.Today;
    static DateOnly MonthStart => new(Today.Year, Today.Month, 1);

    static readonly (string Label, Func<(DateOnly From, DateOnly To)> Range)[] Periods =
    [
        ("This month", () => (MonthStart, Today)),
        ("Last month", () => (MonthStart.AddMonths(-1), MonthStart.AddDays(-1))),
        ("Last 3 months", () => (MonthStart.AddMonths(-2), Today)),
        ("Year to date", () => (new DateOnly(Today.Year, 1, 1), Today)),
        ("Last 12 months", () => (MonthStart.AddMonths(-11), Today)),
        ("Last year", () => (new DateOnly(Today.Year - 1, 1, 1), new DateOnly(Today.Year - 1, 12, 31))),
    ];

    readonly Picker _period = new() { Title = "Period", ItemsSource = Periods.Select(p => p.Label).ToList(), SelectedIndex = 0 };

    public ReportsPage(ApiClient api) : base(api, "Reports") =>
        _period.SelectedIndexChanged += async (_, _) => await LoadAsync();

    protected override async Task<IEnumerable<View>> BuildAsync()
    {
        var (from, to) = Periods[Math.Max(0, _period.SelectedIndex)].Range();
        var s = await Api.GetAsync<SummaryDto>($"api/reports/summary?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}");
        var views = new List<View>
        {
            Ui.Card(_period, Ui.Caption($"{Fmt.Date(s.From, "MMM d, yyyy")} – {Fmt.Date(s.To, "MMM d, yyyy")}")),
            Ui.Tiles(("Income", Fmt.Money(s.In), Fmt.Good), (s.Saved - s.ToSavings >= 0 ? "Unspent" : "Overspent", Fmt.Money(s.Saved - s.ToSavings), Fmt.NetColor(s.Saved - s.ToSavings)),
                     ("Saved", Fmt.Money(s.ToSavings), null), ("Spent", Fmt.Money(s.Out), null)),
        };
        if (s.Months.Count > 1)
            views.Add(Ui.Card([Ui.Title("Month by month"), .. s.Months.Select(m => Ui.Row($"{m.Month}  ·  in {Fmt.Money(m.In)}", $"{(m.Net >= 0 ? "▲" : "▼")} {Fmt.Money(m.Net)}", Fmt.NetColor(m.Net)))]));
        if (s.Spending.Count > 0)
        {
            var max = s.Spending[0].Amount;
            var total = s.Spending.Sum(x => x.Amount);
            views.Add(Ui.Card([Ui.Title("Where the money went"), Ui.Caption("Highest to lowest; shares are of all spending."),
                .. s.Spending.Select(x => Ui.BarRow($"{x.Name}  ({x.Amount / total:0%})", x.Amount, max))]));
        }
        return views;
    }
}
