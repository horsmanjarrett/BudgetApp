using System.Collections.ObjectModel;
using BudgetPhone.Services;

namespace BudgetPhone.Pages;

/// <summary>A transaction as a list row.</summary>
public record TxRow(TxDto Tx)
{
    public string Title => Tx.Merchant.Length > 0 ? Tx.Merchant : Tx.Description;
    public string Subtitle => $"{Fmt.Date(Tx.Date, "ddd MMM d")} · {Tx.Account}";
    public string Category => (Tx.NeedsReview ? "Needs review · " : "") + (Tx.Category ?? "Uncategorized")
        + (Tx.Receipts > 0 ? $" · {Tx.Receipts} receipt{(Tx.Receipts == 1 ? "" : "s")}" : "");
    public string Amount => Fmt.Money(Tx.Amount);
    public Color AmountColor => Fmt.AmountColor(Tx.Amount);
    public Color CategoryColor => Tx.NeedsReview ? Fmt.Bad : Fmt.Muted;
}

/// <summary>Search and browse transactions, newest first; tap one to change its category or add a receipt.</summary>
public class TransactionsPage : ContentPage, IQueryAttributable, IThemeAware
{
    const int PageSize = 50;
    readonly ApiClient _api;
    readonly ObservableCollection<TxRow> _rows = [];
    readonly SearchBar _search = new() { Placeholder = "Search merchant or description" };
    readonly Switch _review = new();
    readonly Label _summary = Ui.Caption("");
    readonly Label _error = new() { TextColor = Fmt.Bad, IsVisible = false, Margin = new Thickness(14, 0) };
    readonly RefreshView _refresh;
    int _page, _total;
    bool _loading;

    public TransactionsPage(ApiClient api)
    {
        _api = api;
        Title = "Transactions";
        ThemeChoice.AddButton(this);

        var list = new CollectionView
        {
            ItemsSource = _rows,
            SelectionMode = SelectionMode.Single,
            RemainingItemsThreshold = 10,
            ItemTemplate = new DataTemplate(RowView),
            EmptyView = Ui.Caption("No transactions match."),
        };
        list.RemainingItemsThresholdReached += async (_, _) => await LoadMore();
        list.SelectionChanged += async (_, e) =>
        {
            if (e.CurrentSelection.FirstOrDefault() is not TxRow row) return;
            list.SelectedItem = null;
            await Shell.Current.GoToAsync(nameof(TransactionPage), new ShellNavigationQueryParameters { ["tx"] = row.Tx });
        };

        _search.SearchButtonPressed += async (_, _) => await Reload();
        _search.TextChanged += async (_, e) => { if (string.IsNullOrEmpty(e.NewTextValue)) await Reload(); };
        _review.Toggled += async (_, _) => await Reload();

        _refresh = new RefreshView { Content = list, Command = new Command(async () => await Reload()) };
        var header = new VerticalStackLayout
        {
            Padding = new Thickness(10, 6, 10, 0),
            Children =
            {
                _search,
                new HorizontalStackLayout { Spacing = 8, Children = { _review, new Label { Text = "Needs review only", VerticalOptions = LayoutOptions.Center } } },
                _summary,
            },
        };
        Content = new Grid { RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star)], Children = { header } };
        ((Grid)Content).Add(_error, 0, 1);
        ((Grid)Content).Add(_refresh, 0, 2);
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue("review", out var r)) _review.IsToggled = string.Equals(r?.ToString(), "true", StringComparison.OrdinalIgnoreCase);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await Reload();
    }

    public Task ThemeChangedAsync() => Reload();

    async Task Reload()
    {
        _page = 0;
        _total = 0;
        _rows.Clear();
        await LoadMore(first: true);
    }

    async Task LoadMore(bool first = false)
    {
        if (_loading || (!first && _rows.Count >= _total)) return;
        _loading = true;
        _refresh.IsRefreshing = first;
        try
        {
            var q = $"api/transactions?page={_page}&pageSize={PageSize}" + (_review.IsToggled ? "&review=true" : "") +
                    (string.IsNullOrWhiteSpace(_search.Text) ? "" : "&search=" + Uri.EscapeDataString(_search.Text.Trim()));
            var page = await _api.GetAsync<TxPage>(q);
            _total = page.Total;
            _page++;
            foreach (var t in page.Items) _rows.Add(new TxRow(t));
            _summary.Text = $"{page.Total} transaction(s) · net {Fmt.Money(page.Net)}";
            _error.IsVisible = false;
        }
        catch (ApiException ex) { (_error.Text, _error.IsVisible) = (ex.Message, true); }
        finally
        {
            _loading = false;
            _refresh.IsRefreshing = false;
        }
    }

    static View RowView()
    {
        var title = new Label { FontAttributes = FontAttributes.Bold, LineBreakMode = LineBreakMode.TailTruncation };
        title.SetBinding(Label.TextProperty, nameof(TxRow.Title));
        var sub = Ui.Caption("");
        sub.SetBinding(Label.TextProperty, nameof(TxRow.Subtitle));
        var cat = new Label { FontSize = 13 };
        cat.SetBinding(Label.TextProperty, nameof(TxRow.Category));
        cat.SetBinding(Label.TextColorProperty, nameof(TxRow.CategoryColor));
        var amount = new Label { FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center, HorizontalTextAlignment = TextAlignment.End };
        amount.SetBinding(Label.TextProperty, nameof(TxRow.Amount));
        amount.SetBinding(Label.TextColorProperty, nameof(TxRow.AmountColor));

        var grid = new Grid
        {
            Padding = new Thickness(14, 10),
            ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)],
            ColumnSpacing = 10,
        };
        grid.SetAppThemeColor(VisualElement.BackgroundColorProperty, Colors.White, Color.FromArgb("#18212C"));
        grid.Add(new VerticalStackLayout { Spacing = 1, Children = { title, sub, cat } }, 0);
        grid.Add(amount, 1);
        var line = new BoxView { HeightRequest = 1 };
        line.SetAppThemeColor(BoxView.ColorProperty, Color.FromArgb("#EEF1F4"), Color.FromArgb("#243040"));
        return new VerticalStackLayout { Children = { grid, line } };
    }
}
