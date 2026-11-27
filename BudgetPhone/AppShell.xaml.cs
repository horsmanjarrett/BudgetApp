using BudgetPhone.Pages;
using BudgetPhone.Services;

namespace BudgetPhone;

public partial class AppShell : Shell
{
    readonly ApiClient _api;
    bool _started;

    public AppShell(ApiClient api)
    {
        InitializeComponent();
        _api = api;
        Routing.RegisterRoute(nameof(TransactionPage), typeof(TransactionPage));
        // The PC signed this phone out (or the password changed): back to sign-in.
        _api.SignedOut += () => MainThread.BeginInvokeOnMainThread(async () => await GoToAsync("//login"));
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_started) return;
        _started = true;
        await _api.LoadAsync();
        await GoToAsync(_api.IsSignedIn ? "//main/home" : "//login");
    }
}
