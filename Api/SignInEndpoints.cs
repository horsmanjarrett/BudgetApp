using System.Net;
using System.Security.Claims;
using BudgetApp.Data;
using BudgetApp.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace BudgetApp.Api;

/// <summary>
/// The sign-in page, first-time setup, and sign-out. Users are the app's own (see UserAccounts), never Windows accounts.
/// Every form carries an anti-forgery token, so another website can't sign you in or out behind your back.
/// </summary>
public static class SignInEndpoints
{
    public static void MapSignIn(this WebApplication app)
    {
        app.MapGet("/login", async (HttpContext ctx, DbFactories dbs, IAntiforgery af, string? returnUrl) =>
        {
            await using var db = await dbs.Real.CreateDbContextAsync();
            var setup = !await UserAccounts.AnyAsync(db);
            return Page(ctx, af, setup ? Mode.Setup : Mode.SignIn, null, Safe(returnUrl), null);
        });

        app.MapPost("/login", async (HttpContext ctx, DbFactories dbs, IAntiforgery af) =>
        {
            if (!await af.IsRequestValidAsync(ctx)) return Expired(ctx, af);
            var form = await ctx.Request.ReadFormAsync();
            var returnUrl = Safe(form["returnUrl"]);
            await using var db = await dbs.Real.CreateDbContextAsync();
            var (user, error) = await UserAccounts.SignInAsync(db, form["userName"], form["password"], ctx.Connection.RemoteIpAddress?.ToString() ?? "?");
            if (user is null) return Page(ctx, af, Mode.SignIn, error, returnUrl, form["userName"]);
            await SignIn(ctx, user, demo: form["demo"] == "on");
            return Results.Redirect(returnUrl);
        }).DisableAntiforgery();

        // Creating the very first user is only allowed from this PC, so someone else on the Wi-Fi can't claim the app.
        app.MapPost("/setup", async (HttpContext ctx, DbFactories dbs, IAntiforgery af) =>
        {
            if (!await af.IsRequestValidAsync(ctx)) return Expired(ctx, af);
            await using var db = await dbs.Real.CreateDbContextAsync();
            if (await UserAccounts.AnyAsync(db)) return Results.Redirect("/login");
            if (!HomeNetwork.IsLocal(ctx)) return Page(ctx, af, Mode.Setup, "Create the first user on the PC that runs the app.", "/", null);
            var form = await ctx.Request.ReadFormAsync();
            string userName = form["userName"].ToString().Trim(), password = form["password"].ToString();
            var error = password != form["confirm"] ? "The two passwords don't match." : await UserAccounts.CreateAsync(db, userName, password);
            if (error is not null) return Page(ctx, af, Mode.Setup, error, "/", userName);
            var (user, _) = await UserAccounts.SignInAsync(db, userName, password, ctx.Connection.RemoteIpAddress?.ToString() ?? "?");
            await SignIn(ctx, user!, demo: false);
            return Results.Redirect("/");
        }).DisableAntiforgery();

        app.MapPost("/logout", async (HttpContext ctx, IAntiforgery af) =>
        {
            if (await af.IsRequestValidAsync(ctx)) await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.Redirect("/login");
        }).DisableAntiforgery();
    }

    static async Task SignIn(HttpContext ctx, AppUser user, bool demo)
    {
        List<Claim> claims =
        [
            new(ClaimTypes.Name, user.UserName),
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(SecurityStampClaim, user.SecurityStamp),
        ];
        if (demo) claims.Add(new(DataMode.Claim, DataMode.Demo));
        // A fresh session: closing the browser signs out; idle for 12 hours signs out too.
        await ctx.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme)),
            new AuthenticationProperties { IsPersistent = false });
    }

    public const string SecurityStampClaim = "stamp";

    /// <summary>Only paths on this site, so a link can't bounce you to another website after signing in.</summary>
    static string Safe(string? returnUrl) =>
        returnUrl is { Length: > 0 } u && u.StartsWith('/') && !u.StartsWith("//") && !u.StartsWith("/\\") ? u : "/";

    static IResult Expired(HttpContext ctx, IAntiforgery af) =>
        Page(ctx, af, Mode.SignIn, "That page had expired. Please try again.", "/", null);

    enum Mode { SignIn, Setup }

    static IResult Page(HttpContext ctx, IAntiforgery af, Mode mode, string? error, string returnUrl, string? userName)
    {
        var token = af.GetAndStoreTokens(ctx);
        string E(string? s) => WebUtility.HtmlEncode(s ?? "");
        var fields = mode == Mode.Setup
            ? $"""
              <p>Create the first user. You'll sign in with it from now on, on this PC and on other devices.</p>
              <label>User name<input name="userName" autocomplete="username" value="{E(userName)}" required autofocus maxlength="50"></label>
              <label>Password<input name="password" type="password" autocomplete="new-password" required minlength="{PasswordHasher.MinLength}" maxlength="{PasswordHasher.MaxLength}"></label>
              <label>Repeat password<input name="confirm" type="password" autocomplete="new-password" required></label>
              <p class="hint">At least {PasswordHasher.MinLength} characters. A few unrelated words make a strong password that's easy to remember.</p>
              <button type="submit">Create user and sign in</button>
              """
            : $"""
              <label>User name<input name="userName" autocomplete="username" value="{E(userName)}" required autofocus maxlength="50"></label>
              <label>Password<input name="password" type="password" autocomplete="current-password" required maxlength="{PasswordHasher.MaxLength}"></label>
              <label class="check"><input type="checkbox" name="demo"><span>Show demo data<small>Made-up numbers, for showing other people</small></span></label>
              <button type="submit">Sign in</button>
              """;
        var html = $$"""
            <!doctype html>
            <html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
            <title>Budget · {{(mode == Mode.Setup ? "set up" : "sign in")}}</title>
            <meta name="color-scheme" content="light dark">
            <script>try { var t = localStorage.getItem('theme'); if (t) document.documentElement.setAttribute('data-theme', t); } catch (e) { }</script>
            <style>
              :root { --bg: #f4f6f9; --card: #fff; --ink: #1d2733; --ink-2: #52514e; --muted: #6c757d; --line: #dfe5ec; --field: #b7c3d0; --head: #002d72; --err: #b42318; }
              @media (prefers-color-scheme: dark) { :root:not([data-theme=light]) { --bg: #0e141c; --card: #18212c; --ink: #e3e8ef; --ink-2: #c3ccd7; --muted: #94a1b2; --line: #2d3a4a; --field: #3d4b5d; --head: #9cc8ff; --err: #ff8a80; color-scheme: dark; } }
              :root[data-theme=dark] { --bg: #0e141c; --card: #18212c; --ink: #e3e8ef; --ink-2: #c3ccd7; --muted: #94a1b2; --line: #2d3a4a; --field: #3d4b5d; --head: #9cc8ff; --err: #ff8a80; color-scheme: dark; }
              body { font-family: 'Helvetica Neue', Arial, sans-serif; background: var(--bg); color: var(--ink); display: grid; place-items: center; min-height: 100vh; margin: 0; padding: 16px; box-sizing: border-box; }
              form { background: var(--card); border: 1px solid var(--line); border-top: 4px solid #005daa; border-radius: 10px; padding: 24px; width: 100%; max-width: 360px; }
              h1 { color: var(--head); font-size: 1.5rem; margin: 0 0 8px; } p { color: var(--ink-2); font-size: .9rem; }
              label { display: block; font-size: .85rem; color: var(--ink-2); margin-top: 12px; }
              input:not([type=checkbox]) { display: block; width: 100%; box-sizing: border-box; font-size: 1.05rem; padding: 10px; border: 1px solid var(--field); border-radius: 6px; margin-top: 4px; background: var(--card); color: var(--ink); }
              label.check { display: flex; gap: .5rem; align-items: flex-start; font-size: .95rem; color: var(--ink); margin-top: 16px; }
              label.check input { width: 18px; height: 18px; margin: 1px 0 0; }
              label.check small { display: block; color: var(--muted); font-size: .8rem; }
              button { width: 100%; margin-top: 18px; font-size: 1rem; padding: 11px; border: 0; border-radius: 6px; background: #005daa; color: #fff; cursor: pointer; }
              .err { color: var(--err); } .hint { font-size: .8rem; }
            </style></head><body>
            <form method="post" action="{{(mode == Mode.Setup ? "/setup" : "/login")}}">
              <h1>Budget</h1>
              {{(error is null ? "" : $"<p class=\"err\">{E(error)}</p>")}}
              <input type="hidden" name="{{token.FormFieldName}}" value="{{E(token.RequestToken)}}">
              <input type="hidden" name="returnUrl" value="{{E(returnUrl)}}">
              {{fields}}
            </form></body></html>
            """;
        return Results.Content(html, "text/html");
    }
}
