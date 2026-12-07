using System.Diagnostics;
using System.Security.Claims;
using System.Text.Json.Serialization;
using BudgetApp.Api;
using BudgetApp.Components;
using BudgetApp.Data;
using BudgetApp.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;

// Money, dates and typed amounts look and work the same on every computer, whatever its region setting
// (a Mac set to French would otherwise show 1 234,56 $ and expect a comma in amounts).
var appCulture = System.Globalization.CultureInfo.GetCultureInfo("en-US");
System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = appCulture;
System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.CurrentUICulture = appCulture;

// Files (web pages, settings) are found next to the program, wherever it's started from (double-click, USB stick, Mac Finder).
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = AppContext.BaseDirectory });

// Phone mode (the "phone" launch profile): https for the home network, http for this PC only. See PhoneHttps.
if (PhoneHttps.Enabled(builder.Configuration))
    builder.WebHost.ConfigureKestrel(PhoneHttps.Listen);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddHttpContextAccessor();

// Two databases: the real one and a demo one. Each signed-in session uses one or the other (see DataMode).
builder.Services.AddSingleton<DbFactories>();
builder.Services.AddScoped<DataMode>();
builder.Services.AddScoped<IDbContextFactory<BudgetDb>, ModeDbFactory>();
builder.Services.AddScoped(sp => sp.GetRequiredService<IDbContextFactory<BudgetDb>>().CreateDbContext());

builder.Services.AddScoped<ImportService>();
builder.Services.AddScoped<TransactionService>();
builder.Services.AddScoped<AttachmentService>();
builder.Services.AddScoped<ExportService>();
builder.Services.AddSingleton<BackupService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<BackupService>());
// When the app is stopped, give background work a few seconds to finish, then exit; nothing keeps running.
builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(5));
builder.Services.AddHttpClient<PriceService>(c =>
{
    c.BaseAddress = new Uri("https://query1.finance.yahoo.com/");
    c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
    c.Timeout = TimeSpan.FromSeconds(15);
});

// Everyone signs in with one of the app's own users (not Windows), on this PC too.
// Browsers keep a session cookie; the phone app sends a token.
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o =>
    {
        o.Cookie.Name = "budget_auth";
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Strict;
        o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        o.LoginPath = "/login";
        o.ExpireTimeSpan = TimeSpan.FromHours(12);
        o.SlidingExpiration = true;
        // Removing a user or changing their password signs out every browser they're signed in on.
        o.Events.OnValidatePrincipal = async ctx =>
        {
            var dbs = ctx.HttpContext.RequestServices.GetRequiredService<DbFactories>();
            await using var db = await dbs.Real.CreateDbContextAsync();
            if (!int.TryParse(ctx.Principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
                || !await UserAccounts.SessionValidAsync(db, id, ctx.Principal?.FindFirstValue(SignInEndpoints.SecurityStampClaim)))
            {
                ctx.RejectPrincipal();
                await ctx.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            }
        };
    })
    .AddScheme<AuthenticationSchemeOptions, ApiTokenHandler>(ApiTokenHandler.SchemeName, null);
builder.Services.AddAuthorization(o => o.AddPolicy(BudgetApi.Policy, p => p.AddAuthenticationSchemes(ApiTokenHandler.SchemeName).RequireAuthenticatedUser()));
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

var app = builder.Build();

// Create/upgrade both databases on startup, seed default categories, and fill the demo one the first time.
var dbs = app.Services.GetRequiredService<DbFactories>();
foreach (var factory in new[] { dbs.Real, dbs.Demo })
{
    await using var db = await factory.CreateDbContextAsync();
    await db.Database.MigrateAsync();
    await Seed.EnsureSeededAsync(db);
    await CategoryColors.FillMissingAsync(db);
    await AccountRoles.TidyExistingNamesAsync(db);
    await Reimbursements.UnfilePayAsync(db); // paycheques once filed as paybacks count as income again
}
await using (var demo = await dbs.Demo.CreateDbContextAsync())
    if (!await demo.Transactions.AnyAsync()) await DemoData.ResetAsync(demo);

// Fetch the latest stock prices once the app is up, in the background so an offline start isn't held up.
app.Lifetime.ApplicationStarted.Register(() => _ = Task.Run(async () =>
{
    using var scope = app.Services.CreateScope();
    var prices = scope.ServiceProvider.GetRequiredService<PriceService>();
    foreach (var factory in new[] { dbs.Real, dbs.Demo })
    {
        try
        {
            await using var db = await factory.CreateDbContextAsync();
            await prices.RefreshHeldAsync(db);
        }
        catch (Exception ex) { app.Logger.LogWarning(ex, "Couldn't fetch stock prices at startup"); }
    }
}));

// No https redirect or HSTS: this PC uses http://localhost (which never leaves the PC) and phones get https directly.
if (!app.Environment.IsDevelopment())
    app.UseExceptionHandler("/Error", createScopeForErrors: true);

// Only this PC and devices on the same home network may connect at all, signed in or not.
app.Use(async (ctx, next) =>
{
    if (!HomeNetwork.IsOnHomeNetwork(ctx.Connection.RemoteIpAddress))
    {
        ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
        await ctx.Response.WriteAsync("The budget app only accepts connections from your home network.");
        return;
    }
    // No framing by other sites (clickjacking), no guessing file types, no leaking addresses in referrers.
    ctx.Response.Headers.XFrameOptions = "DENY";
    ctx.Response.Headers.XContentTypeOptions = "nosniff";
    ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
    await next();
});

app.UseAuthentication();
app.UseAuthorization();

// Everything needs a signed-in user except the sign-in pages themselves; the API checks its own tokens.
app.Use(async (ctx, next) =>
{
    var path = ctx.Request.Path;
    if (ctx.User.Identity?.IsAuthenticated == true || path.StartsWithSegments("/login") || path.StartsWithSegments("/setup")
        || path.StartsWithSegments("/logout") || path.StartsWithSegments("/api"))
    {
        await next();
        return;
    }
    ctx.Response.Redirect("/login?returnUrl=" + Uri.EscapeDataString(path + ctx.Request.QueryString));
});

app.UseAntiforgery();

app.MapStaticAssets();
app.MapSignIn();

// Receipts and documents attached to transactions, opened in a new tab.
app.MapGet("/attachments/{id:int}", async (int id, HttpContext ctx, IDbContextFactory<BudgetDb> factory) =>
{
    await using var db = await factory.CreateDbContextAsync();
    var a = await db.Attachments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
    if (a is null) return Results.NotFound();
    ctx.Response.Headers.ContentDisposition = $"inline; filename=\"{a.FileName.Replace("\"", "")}\"";
    return Results.File(a.Data, a.ContentType, enableRangeProcessing: true);
});

// The Android app, for installing on a phone (downloads need sign-in like everything else).
app.MapGet("/download/android", (IWebHostEnvironment env) =>
    PhoneApp.ApkPath(env) is { } apk ? Results.File(apk, "application/vnd.android.package-archive", "Budget.apk") : Results.NotFound("The Android app hasn't been built yet."));

const string Xlsx = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
app.MapGet("/export/budget.xlsx", async (ExportService export) =>
    Results.File(await export.EverythingAsync(), Xlsx, $"Budget export {DateTime.Today:yyyy-MM-dd}.xlsx"));
app.MapGet("/export/year-end/{year:int}.xlsx", async (int year, ExportService export) =>
    Results.File(await export.YearEndAsync(year), Xlsx, $"Budget {year} year-end summary.xlsx"));

app.MapBudgetApi();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

// Start, then open the browser. If the app is already running (the port is taken), just open the browser on it.
var url = $"http://localhost:{PhoneHttps.Port}/";
try
{
    await app.StartAsync();
}
catch (IOException ex) when (ex.InnerException is System.Net.Sockets.SocketException || ex.Message.Contains("address already in use", StringComparison.OrdinalIgnoreCase))
{
    Console.WriteLine($"The budget app is already running. Opening {url}");
    OpenBrowser(url);
    return;
}
Console.WriteLine();
Console.WriteLine($"  Budget app is running at {url}");
Console.WriteLine($"  Your data is in {dbs.Folder}");
Console.WriteLine("  Keep this window open while you use the app. Close it (or press Ctrl+C) to stop.");
Console.WriteLine();
if (app.Configuration.GetValue("OpenBrowser", true)) OpenBrowser(url);
await app.WaitForShutdownAsync();

static void OpenBrowser(string url)
{
    try
    {
        if (OperatingSystem.IsMacOS()) Process.Start("open", url);
        else if (OperatingSystem.IsLinux()) Process.Start("xdg-open", url);
        else Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }
    catch { Console.WriteLine($"Open {url} in your browser."); }
}
