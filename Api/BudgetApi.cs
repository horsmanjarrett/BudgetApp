using System.Security.Claims;
using BudgetApp.Data;
using BudgetApp.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using static BudgetApp.Services.Clock;

namespace BudgetApp.Api;

/// <summary>
/// The JSON API used by the phone app. Every call except sign-in needs a token, and the whole app refuses
/// requests from outside the home network (see Program.cs), so this only works on your home Wi-Fi.
/// </summary>
public static class BudgetApi
{
    public const string Policy = "Api";

    public static void MapBudgetApi(this WebApplication app)
    {
        // Tokens, not cookies, so there's nothing for cross-site request forgery to ride on.
        var api = app.MapGroup("/api").RequireAuthorization(Policy).DisableAntiforgery();

        app.MapPost("/api/auth/login", Login).DisableAntiforgery();
        api.MapPost("/auth/logout", Logout);
        api.MapGet("/me", Me);
        api.MapGet("/dashboard", Dashboard);
        api.MapGet("/categories", async (BudgetDb db) =>
            await db.Categories.OrderBy(c => c.Kind).ThenBy(c => c.Name).Select(c => new CategoryDto(c.Id, c.Name, c.Kind)).ToListAsync());
        api.MapGet("/accounts", Accounts);
        api.MapGet("/transactions", Transactions);
        api.MapPut("/transactions/{id:int}/category", SetCategory);
        api.MapGet("/transactions/{id:int}/receipts", async (int id, AttachmentService files) =>
            ((await files.ForTransactionsAsync([id])).GetValueOrDefault(id) ?? []).Select(ToDto).ToList());
        api.MapPost("/transactions/{id:int}/receipts", AddReceipt);
        api.MapGet("/receipts/{id:int}", Receipt);
        api.MapDelete("/receipts/{id:int}", async (int id, AttachmentService files) => { await files.DeleteAsync(id); return Results.NoContent(); });
        api.MapGet("/reports/summary", Summary);
        api.MapGet("/budgets", async (BudgetDb db) => (await Budgets.CurrentAsync(db, Today)).Select(ToDto).ToList());
        api.MapGet("/bills", Bills);
        api.MapGet("/goals", Goals);
        api.MapGet("/net-worth", NetWorth);
        api.MapGet("/mortgage", Mortgage);
    }

    static async Task<IResult> Login(LoginRequest r, HttpContext ctx, DbFactories dbs)
    {
        await using var db = await dbs.Real.CreateDbContextAsync();
        var (user, error) = await UserAccounts.SignInAsync(db, r.UserName, r.Password, ctx.Connection.RemoteIpAddress?.ToString() ?? "?");
        if (user is null) return Results.Problem(error, statusCode: StatusCodes.Status401Unauthorized);
        var (token, expires) = await UserAccounts.IssueTokenAsync(db, user, r.DeviceName);
        return Results.Ok(new LoginResponse(token, expires, user.UserName));
    }

    static async Task<IResult> Logout(ClaimsPrincipal user, DbFactories dbs)
    {
        await using var db = await dbs.Real.CreateDbContextAsync();
        if (int.TryParse(user.FindFirstValue(ApiTokenHandler.TokenIdClaim), out var id)) await UserAccounts.RevokeAsync(db, id);
        return Results.NoContent();
    }

    static async Task<MeResponse> Me(ClaimsPrincipal user, BudgetDb db)
    {
        var people = await People.LoadAsync(db);
        return new(user.Identity!.Name!, people.A, people.B, Today);
    }

    static async Task<DashboardDto> Dashboard(BudgetDb db)
    {
        var month = new PeriodCalendar(await PaySchedule.LoadAsync(db)).Containing(PeriodType.Monthly, Today);
        var accounts = await db.Accounts.AsNoTracking().ToDictionaryAsync(a => a.Id);
        var rows = Reporting.CountCardPurchases(await Reporting.LoadRowsAsync(db, month.Start, month.End), accounts.Values.Any(a => a.Role == AccountRole.CreditCard));
        var (i, o) = (Reporting.MoneyIn(rows), Reporting.MoneyOut(rows));
        var low = await PaydayLow.LoadAsync(db, Today);
        var watch = (await Budgets.CurrentAsync(db, Today)).Where(l => l.Status != BudgetStatus.OnTrack).Select(ToDto).ToList();
        return new(month.Label, i, o, i - o, Reporting.ToSavings(rows, accounts), await db.Transactions.CountAsync(t => t.NeedsReview),
            low is null ? null : new(low.Payday, low.TodayBalance, low.Certain.Amount, low.Certain.Date, low.Typical.Amount, low.Typical.Date),
            watch, Reporting.SpendingRanked(rows, byMerchant: false).Take(8).ToList());
    }

    static async Task<List<AccountDto>> Accounts(BudgetDb db)
    {
        var accounts = await db.Accounts.AsNoTracking().OrderBy(a => a.Role).ThenBy(a => a.Name).ToListAsync();
        var rows = await Reporting.LoadRowsAsync(db, null, Today);
        return accounts.Select(a => new AccountDto(a.Id, a.Name, a.Role, a.Owner,
            a.KnownBalance is null ? null : Reporting.BalanceOn(rows, a, Today))).ToList();
    }

    static async Task<TxPage> Transactions(BudgetDb db, DateOnly? from, DateOnly? to, string? search, int? categoryId, int? accountId,
        bool? review, int page = 0, int pageSize = 50)
    {
        pageSize = Math.Clamp(pageSize, 1, 200);
        IQueryable<Transaction> q = db.Transactions.AsNoTracking();
        if (from is { } f) q = q.Where(t => t.Date >= f);
        if (to is { } e) q = q.Where(t => t.Date <= e);
        if (!string.IsNullOrWhiteSpace(search)) { var find = search.Trim().ToUpper(); q = q.Where(t => t.Description.ToUpper().Contains(find) || t.MerchantKey.ToUpper().Contains(find)); }
        if (accountId is { } a) q = q.Where(t => t.AccountId == a);
        if (categoryId == 0) q = q.Where(t => t.CategoryId == null && !t.Splits.Any());
        else if (categoryId is { } c) q = q.Where(t => t.CategoryId == c || t.Splits.Any(s => s.CategoryId == c));
        if (review == true) q = q.Where(t => t.NeedsReview);

        var total = await q.CountAsync();
        var net = await q.SumAsync(t => (decimal?)t.Amount) ?? 0;
        var items = await q.OrderByDescending(t => t.Date).ThenByDescending(t => t.Id).Skip(Math.Max(0, page) * pageSize).Take(pageSize)
            .Select(t => new TxDto(t.Id, t.Date, t.Description, t.MerchantKey, t.AccountId, t.Account.Name, t.Amount, t.CategoryId,
                t.Splits.Any() ? "Split" : t.Category!.Name, t.NeedsReview, t.Splits.Any(), t.Owner ?? t.Account.Owner, t.Attachments.Count))
            .ToListAsync();
        return new(total, page, pageSize, net, items);
    }

    static async Task<IResult> SetCategory(int id, SetCategoryRequest r, TransactionService tx, BudgetDb db)
    {
        if (!await db.Transactions.AnyAsync(t => t.Id == id)) return Results.NotFound();
        if (r.CategoryId is { } c && !await db.Categories.AnyAsync(x => x.Id == c)) return Results.BadRequest("Unknown category.");
        // Same as the web page: every transaction from that merchant gets the category.
        var change = await tx.SetCategoryAsync(id, r.CategoryId);
        return Results.Ok(new SetCategoryResponse(change.MerchantKey, change.OthersChanged));
    }

    static async Task<IResult> AddReceipt(int id, IFormFile file, AttachmentService files, BudgetDb db)
    {
        if (!await db.Transactions.AnyAsync(t => t.Id == id)) return Results.NotFound();
        if (file.Length > AttachmentService.MaxBytes) return Results.BadRequest("Files can be up to 15 MB.");
        using var ms = new MemoryStream();
        await file.CopyToAsync(ms);
        return Results.Ok(ToDto(await files.AddAsync(id, file.FileName, file.ContentType, ms.ToArray())));
    }

    static async Task<IResult> Receipt(int id, BudgetDb db)
    {
        var a = await db.Attachments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
        return a is null ? Results.NotFound() : Results.File(a.Data, a.ContentType, a.FileName);
    }

    static async Task<SummaryDto> Summary(BudgetDb db, DateOnly? from, DateOnly? to)
    {
        var (f, t) = (from ?? MonthStart(Today), to ?? Today);
        var accounts = await db.Accounts.AsNoTracking().ToDictionaryAsync(a => a.Id);
        // Transfers between your own accounts are neither income nor spending, as on the Reports page.
        var rows = Reporting.CountCardPurchases((await Reporting.LoadRowsAsync(db, f, t)).Where(r => r.Kind != CategoryKind.Transfer),
            accounts.Values.Any(a => a.Role == AccountRole.CreditCard));
        var months = rows.GroupBy(r => MonthStart(r.Date)).OrderBy(g => g.Key)
            .Select(g => new MonthDto(g.Key.ToString("MMM yyyy"), Reporting.MoneyIn(g), Reporting.MoneyOut(g), Reporting.MoneyIn(g) - Reporting.MoneyOut(g)))
            .ToList();
        var (i, o) = (Reporting.MoneyIn(rows), Reporting.MoneyOut(rows));
        return new(f, t, i, o, i - o, Reporting.ToSavings(rows, accounts), Reporting.SpendingRanked(rows, byMerchant: false), months);
    }

    static async Task<List<BillDto>> Bills(BudgetDb db, int days = 30)
    {
        var items = await db.RecurringItems.AsNoTracking().Include(r => r.Account)
            .Where(r => r.Status == RecurringStatus.Confirmed).ToListAsync();
        var to = Today.AddDays(Math.Clamp(days, 1, 120));
        return items.SelectMany(r =>
            {
                var outlook = Recurring.Outlook(r, Today);
                return Recurring.DueDates(r, outlook.Next, to).Select(d => new BillDto(r.Id, r.Name, d, r.Amount, r.Account.Name, outlook.Missed is not null));
            })
            .OrderBy(b => b.Due).ThenBy(b => b.Name).ToList();
    }

    static async Task<List<GoalDto>> Goals(BudgetDb db)
    {
        var accounts = await db.Accounts.AsNoTracking().ToDictionaryAsync(a => a.Id);
        var rows = await Reporting.LoadRowsAsync(db, null, null);
        return (await db.SavingsGoals.AsNoTracking().Where(g => !g.Archived).ToListAsync())
            .Select(g => Planning.Progress(g, rows, accounts))
            .Select(p => new GoalDto(p.Goal.Id, p.Goal.Name, p.Goal.Target, p.Saved, p.Goal.TargetDate, p.NeededPerMonth, p.Status)).ToList();
    }

    static async Task<NetWorthDto> NetWorth(BudgetDb db)
    {
        var items = (await NetWorthCalculator.LoadAsync(db)).ItemsOn(Today);
        var (own, owe) = (items.Where(i => !i.IsLiability).Sum(i => i.Value), items.Where(i => i.IsLiability).Sum(i => i.Value));
        return new(own, owe, own - owe, items.Select(i => new WorthItemDto(i.Name, i.Group, i.IsLiability, i.Value)).ToList());
    }

    static async Task<IResult> Mortgage(BudgetDb db)
    {
        if (await db.Mortgages.AsNoTracking().OrderBy(m => m.Id).FirstOrDefaultAsync() is not { } m) return Results.NoContent();
        var s = MortgageMath.Project(m);
        var next = s.NextOnOrAfter(Today);
        return Results.Ok(new MortgageDto(m.Name, m.AnnualRatePct, s.BalanceOn(Today),
            next is null ? null : new PaymentDto(next.Date, next.Payment, next.Interest, next.Principal, next.Balance),
            m.RenewalDate, s.BalanceOn(m.RenewalDate), s.PayoffDate, s.InterestBetween(Today.AddDays(1), DateOnly.MaxValue)));
    }

    static ReceiptDto ToDto(AttachmentInfo a) => new(a.Id, a.TransactionId, a.FileName, a.ContentType, a.Size, a.Note, a.KeepUntil, a.UploadedAt);

    static BudgetDto ToDto(BudgetLine l) => new(l.CategoryId, l.Name, l.BudgetPeriod == BudgetPeriod.PayPeriod ? "pay period" : "month",
        l.Period.Start, l.Period.End, l.Budget, l.Spent, l.Projected, l.Remaining, l.Status);
}
