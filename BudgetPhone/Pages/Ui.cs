using BudgetPhone.Services;

namespace BudgetPhone.Pages;

/// <summary>Small building blocks so every screen looks the same.</summary>
public static class Ui
{
    static Style Style(string key) => (Style)Application.Current!.Resources[key];

    public static Border Card(params View?[] children)
    {
        var stack = new VerticalStackLayout { Spacing = 6 };
        foreach (var c in children) if (c is not null) stack.Add(c);
        return new Border { Style = Style("Card"), Content = stack };
    }

    public static Label Title(string text) => new() { Text = text, Style = Style("Title") };
    public static Label Caption(string text) => new() { Text = text, Style = Style("Caption") };
    public static Label Text(string text, Color? color = null, bool bold = false, double size = 15) =>
        Colored(new() { Text = text, FontAttributes = bold ? FontAttributes.Bold : FontAttributes.None, FontSize = size }, color);

    /// <summary>Sets a colour only when one is given; otherwise the label keeps the theme's text colour.</summary>
    static Label Colored(Label label, Color? color)
    {
        if (color is not null) label.TextColor = color;
        return label;
    }

    /// <summary>Label on the left, value on the right.</summary>
    public static Grid Row(string label, string value, Color? valueColor = null, bool bold = false)
    {
        var g = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 8 };
        g.Add(Text(label), 0);
        g.Add(Colored(new Label { Text = value, FontAttributes = bold ? FontAttributes.Bold : FontAttributes.None, HorizontalTextAlignment = TextAlignment.End }, valueColor), 1);
        return g;
    }

    /// <summary>A labelled amount with a bar showing its size relative to the largest one.</summary>
    public static View BarRow(string label, decimal amount, decimal max, Color? barColor = null) => new VerticalStackLayout
    {
        Spacing = 2,
        Children =
        {
            Row(label, Fmt.Money(amount)),
            new ProgressBar { Progress = max <= 0 ? 0 : (double)Math.Clamp(amount / max, 0, 1), ProgressColor = barColor ?? Fmt.Blue, HeightRequest = 8 },
        },
    };

    /// <summary>Big number tiles, two per row.</summary>
    public static Grid Tiles(params (string Label, string Value, Color? Color)[] tiles)
    {
        var g = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star)], ColumnSpacing = 10, RowSpacing = 0 };
        for (var i = 0; i < tiles.Length; i++)
        {
            if (i % 2 == 0) g.RowDefinitions.Add(new(GridLength.Auto));
            var (label, value, color) = tiles[i];
            var tile = Card(Caption(label.ToUpperInvariant()), Colored(new Label { Text = value, Style = Style("Big") }, color));
            g.Add(tile, i % 2, i / 2);
        }
        return g;
    }

    public static Border Message(string text, Func<Task>? retry = null)
    {
        var card = Card(Text(text, Fmt.Bad));
        if (retry is not null)
            ((VerticalStackLayout)card.Content!).Add(new Button { Text = "Try again", Style = Style("SecondaryButton"), Command = new Command(async () => await retry()) });
        return card;
    }
}

/// <summary>A page that redraws itself when the phone (or the Account tab) switches between light and dark.</summary>
public interface IThemeAware
{
    Task ThemeChangedAsync();
}

/// <summary>
/// A scrolling page that loads its content from the PC each time it's shown, with pull-to-refresh and a friendly
/// message (and Try again) when the PC can't be reached.
/// </summary>
public abstract class BudgetPage : ContentPage, IThemeAware
{
    protected readonly ApiClient Api;
    readonly VerticalStackLayout _body = new() { Padding = new Thickness(14, 12), Spacing = 0 };
    readonly RefreshView _refresh;

    protected BudgetPage(ApiClient api, string title)
    {
        Api = api;
        Title = title;
        ThemeChoice.AddButton(this);
        _refresh = new RefreshView { Content = new ScrollView { Content = _body }, RefreshColor = Colors.SteelBlue };
        _refresh.Command = new Command(async () => await LoadAsync());
        Content = _refresh;
    }

    public Task ThemeChangedAsync() => Api.IsSignedIn ? LoadAsync() : Task.CompletedTask;

    /// <summary>The views to show, built from fresh data.</summary>
    protected abstract Task<IEnumerable<View>> BuildAsync();

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (Api.IsSignedIn) await LoadAsync();
    }

    protected async Task LoadAsync()
    {
        _refresh.IsRefreshing = true;
        IEnumerable<View> views;
        try { views = await BuildAsync(); }
        catch (ApiException ex) { views = [Ui.Message(ex.Message, LoadAsync)]; }
        _body.Clear();
        foreach (var v in views) _body.Add(v);
        _refresh.IsRefreshing = false;
    }
}
