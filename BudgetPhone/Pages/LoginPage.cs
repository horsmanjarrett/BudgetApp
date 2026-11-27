using BudgetPhone.Services;

namespace BudgetPhone.Pages;

/// <summary>Connects to the PC: its address on the home network, plus a user set up on the PC's Settings page.</summary>
public class LoginPage : ContentPage
{
    readonly ApiClient _api;
    readonly Entry _server, _user, _password;
    readonly Label _error = new() { IsVisible = false };
    readonly Button _signIn = new() { Text = "Sign in" };
    readonly ActivityIndicator _busy = new() { IsVisible = false, Color = Colors.SteelBlue };

    public LoginPage(ApiClient api)
    {
        _api = api;
        _error.SetAppThemeColor(Label.TextColorProperty, Color.FromArgb("#B42318"), Color.FromArgb("#FF8A80"));
        var title = new Label { Text = "Budget", FontSize = 30, FontAttributes = FontAttributes.Bold };
        title.SetAppThemeColor(Label.TextColorProperty, Color.FromArgb("#002D72"), Color.FromArgb("#9CC8FF"));
        _server = new Entry { Placeholder = "PC address, e.g. 192.168.1.20", Keyboard = Keyboard.Url, Text = Shown(api.Server) };
        _user = new Entry { Placeholder = "User name", Text = api.UserName };
        _password = new Entry { Placeholder = "Password", IsPassword = true, ReturnType = ReturnType.Go };
        _password.Completed += async (_, _) => await SignIn();
        _signIn.Clicked += async (_, _) => await SignIn();

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(24, 60, 24, 24),
                Spacing = 12,
                Children =
                {
                    title,
                    Ui.Caption("Connects to the budget app on your PC. It only works on your home Wi-Fi, while the app is running there in phone mode."),
                    _server, _user, _password, _error, _signIn, _busy,
                    Ui.Caption("The PC's address and users are on its Settings page, under \"Phones and other devices\"."),
                },
            },
        };
    }

    /// <summary>"https://192.168.1.20:5193/" shows as "192.168.1.20".</summary>
    static string Shown(string server) => server.Replace("https://", "").Replace("http://", "").Replace($":{ApiClient.DefaultPort}", "").TrimEnd('/');

    async Task SignIn()
    {
        if (string.IsNullOrWhiteSpace(_server.Text) || string.IsNullOrWhiteSpace(_user.Text) || string.IsNullOrEmpty(_password.Text))
        {
            ShowError("Fill in the PC address, user name and password.");
            return;
        }
        (_signIn.IsEnabled, _busy.IsVisible, _busy.IsRunning, _error.IsVisible) = (false, true, true, false);
        try
        {
            // First time with this PC: compare its security code with the PC's Settings page before sending the password.
            if (await _api.CheckServerAsync(_server.Text) is { } code)
            {
                var matches = await DisplayAlert("Check the security code",
                    $"On the PC, open Settings, then Phones and other devices. Does its security code match this one?\n\n{code}",
                    "It matches", "Cancel");
                if (!matches) { ShowError("Not signed in. Only sign in when the code matches the one on your PC."); return; }
                _api.TrustServer();
            }
            await _api.SignInAsync(_server.Text, _user.Text.Trim(), _password.Text);
            _password.Text = "";
            await Shell.Current.GoToAsync("//main/home");
        }
        catch (ApiException ex) { ShowError(ex.Message); }
        catch (UriFormatException) { ShowError("That PC address doesn't look right. Use the one shown on the PC's Settings page."); }
        finally { (_signIn.IsEnabled, _busy.IsVisible, _busy.IsRunning) = (true, false, false); }
    }

    void ShowError(string text) => (_error.Text, _error.IsVisible) = (text, true);
}
