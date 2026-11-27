using BudgetPhone.Pages;
using BudgetPhone.Services;

namespace BudgetPhone;

public partial class App : Application
{
    readonly AppShell _shell;

    public App(AppShell shell)
    {
        InitializeComponent();
        _shell = shell;
        ThemeChoice.Apply();
        // Colours set from code don't update themselves, so rebuild the page on screen; other pages rebuild when shown.
        RequestedThemeChanged += async (_, _) =>
        {
            if (Shell.Current?.CurrentPage is IThemeAware page) await page.ThemeChangedAsync();
        };
    }

    protected override Window CreateWindow(IActivationState? activationState) => new(_shell);
}
