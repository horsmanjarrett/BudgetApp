namespace BudgetPhone.Services;

/// <summary>Light, dark, or follow the phone (the default). Saved on the phone, like the PC app's theme switch.</summary>
public static class ThemeChoice
{
    const string Key = "theme";

    /// <summary>In AppTheme order: Unspecified (automatic), Light, Dark.</summary>
    public static readonly string[] Names = ["Automatic", "Light", "Dark"];

    public static AppTheme Current => (AppTheme)Preferences.Get(Key, (int)AppTheme.Unspecified);

    public static bool IsDark => Application.Current?.RequestedTheme == AppTheme.Dark;

    public static void Apply() => Application.Current!.UserAppTheme = Current;

    public static void Set(AppTheme theme)
    {
        Preferences.Set(Key, (int)theme);
        Apply();
    }

    /// <summary>Flip light and dark, like the PC's sun/moon button. Landing on the phone's own setting goes back to following it.</summary>
    public static void Toggle()
    {
        var next = IsDark ? AppTheme.Light : AppTheme.Dark;
        Set(next == Application.Current!.PlatformAppTheme ? AppTheme.Unspecified : next);
    }

    /// <summary>
    /// Adds the sun/moon button to a page's top bar: a moon in light mode (tap for dark), a sun in dark mode (tap for light).
    /// </summary>
    public static void AddButton(Page page)
    {
        var item = new ToolbarItem { Command = new Command(Toggle) };
        void Show()
        {
            item.IconImageSource = IsDark ? "sun.png" : "moon.png";
            item.Text = IsDark ? "Light mode" : "Dark mode";
        }
        Show();
        Application.Current!.RequestedThemeChanged += (_, _) => Show();
        page.ToolbarItems.Add(item);
    }
}
