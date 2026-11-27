using BudgetPhone.Services;

namespace BudgetPhone.Pages;

/// <summary>Who's signed in, to which PC, and account balances; sign out from here.</summary>
public class AccountPage(ApiClient api) : BudgetPage(api, "Account")
{
    protected override async Task<IEnumerable<View>> BuildAsync()
    {
        var me = Api.GetAsync<MeResponse>("api/me");
        var accounts = Api.GetAsync<List<AccountDto>>("api/accounts");
        await Task.WhenAll(me, accounts);

        var signOut = new Button { Text = "Sign out", Style = (Style)Application.Current!.Resources["SecondaryButton"] };
        signOut.Clicked += async (_, _) =>
        {
            await Api.SignOutAsync();
            await Shell.Current.GoToAsync("//login");
        };

        var theme = new Picker { Title = "Theme", ItemsSource = ThemeChoice.Names, SelectedIndex = (int)ThemeChoice.Current };
        theme.SelectedIndexChanged += (_, _) => ThemeChoice.Set((AppTheme)theme.SelectedIndex);

        return
        [
            Ui.Card(Ui.Title("Signed in"), Ui.Row("User", me.Result.UserName), Ui.Row("PC", Api.Server), signOut,
                Ui.Caption("The PC can also sign this phone out from Settings → Phones and other devices.")),
            Ui.Card(Ui.Title("Theme"), theme, Ui.Caption("Automatic follows the phone's dark mode setting.")),
            Ui.Card([Ui.Title("Accounts"), .. accounts.Result.Select(a => (View)Ui.Row(a.Name, a.Balance is { } b ? Fmt.Money(b) : "—"))]),
        ];
    }
}
