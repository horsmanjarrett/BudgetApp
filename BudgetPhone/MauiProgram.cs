using BudgetPhone.Pages;
using BudgetPhone.Services;

namespace BudgetPhone;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();

        builder.Services.AddSingleton<ApiClient>();
        builder.Services.AddSingleton<AppShell>();
        builder.Services.AddTransient<LoginPage>();
        builder.Services.AddTransient<HomePage>();
        builder.Services.AddTransient<TransactionsPage>();
        builder.Services.AddTransient<TransactionPage>();
        builder.Services.AddTransient<ReportsPage>();
        builder.Services.AddTransient<PlanPage>();
        builder.Services.AddTransient<AccountPage>();
        return builder.Build();
    }
}
