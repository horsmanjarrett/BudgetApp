using BudgetApp.Data;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Services;

/// <summary>
/// Certain = only confirmed recurring items. Typical = those plus everyday spending at the average of recent months.
/// </summary>
public enum ForecastMode { Certain, Typical }

/// <summary>One forecast day: projected end-of-day balance and what's expected that day.</summary>
public record ForecastDay(DateOnly Date, decimal Balance, decimal In, decimal Out, IReadOnlyList<ForecastItem> Items);

public record ForecastItem(string Name, decimal Amount);

/// <summary>Average monthly spending in a category, not counting confirmed recurring items.</summary>
public record TypicalSpend(string Category, decimal PerMonth);

/// <summary>
/// Projects the chequing balance forward. Confirmed items on credit cards (subscriptions on the VISA) are counted on the
/// day they're charged, as if paid straight from chequing; the chequing → card payment is then left out so it isn't counted twice.
/// </summary>
public class Forecast
{
    public const string UsualSpendingLabel = "Usual spending (avg)";

    public required IReadOnlyList<RecurringItem> Items { get; init; }
    public required IReadOnlySet<int> CardIds { get; init; }
    /// <summary>Categories given to payments into a card (e.g. Credit Card Payments).</summary>
    public required IReadOnlySet<int> CardPaymentCategoryIds { get; init; }
    public required IReadOnlyList<TypicalSpend> Typical { get; init; }
    /// <summary>The full months the averages come from; null when there's no history before this month.</summary>
    public Period? TypicalPeriod { get; init; }
    public decimal TypicalPerMonth => Typical.Sum(t => t.PerMonth);

    public static async Task<Forecast> LoadAsync(BudgetDb db, DateOnly today)
    {
        var accounts = await db.Accounts.AsNoTracking().ToListAsync();
        var cards = accounts.Where(a => a.Role == AccountRole.CreditCard).ToList();
        var cardIds = cards.Select(a => a.Id).ToHashSet();
        var cardCats = cards.Where(a => a.CategoryId != null).Select(a => a.CategoryId!.Value).ToHashSet();
        var items = await db.RecurringItems.AsNoTracking().Include(r => r.Account)
            .Where(r => r.Status == RecurringStatus.Confirmed).ToListAsync();

        // Averages: the last three full months (fewer if history is shorter), in chequing-type accounts and on cards.
        var to = new DateOnly(today.Year, today.Month, 1).AddDays(-1);
        var from = new DateOnly(to.Year, to.Month, 1).AddMonths(-2);
        var first = await db.Transactions.MinAsync(t => (DateOnly?)t.Date);
        List<TypicalSpend> typical = [];
        Period? period = null;
        if (first is { } f && f <= to)
        {
            if (f > from) from = new DateOnly(f.Year, f.Month, 1);
            var months = Reporting.MonthsSpanned(from, to);
            period = new(from, to, $"{from:MMM} – {to:MMM yyyy}");
            var spendIds = accounts.Where(a => AccountRoles.IsCash(a.Role) || cardIds.Contains(a.Id)).Select(a => a.Id).ToHashSet();
            var recurringKeys = items.Select(r => (r.AccountId, r.MerchantKey, r.MoneyIn)).ToHashSet();
            typical = (await Reporting.LoadRowsAsync(db, from, to))
                .Where(r => spendIds.Contains(r.AccountId) && Reporting.IsSpending(r)
                    && !(r.CategoryId is { } c && cardCats.Contains(c))
                    && !recurringKeys.Contains((r.AccountId, r.MerchantKey, r.Amount > 0)))
                .GroupBy(r => r.CategoryName ?? "Uncategorized")
                .Select(g => new TypicalSpend(g.Key, Math.Round(-g.Sum(r => r.Amount) / months, 2)))
                .Where(t => t.PerMonth > 0).OrderByDescending(t => t.PerMonth).ToList();
        }
        return new() { Items = items, CardIds = cardIds, CardPaymentCategoryIds = cardCats, Typical = typical, TypicalPeriod = period };
    }

    /// <summary>Confirmed items that move the balance of these chequing accounts, including card charges.</summary>
    public List<RecurringItem> ItemsFor(IReadOnlySet<int> cashIds) => Items.Where(r =>
        // On a card only charges count; a payment received there is the chequing → card payment, already left out.
        (CardIds.Contains(r.AccountId) && !r.MoneyIn)
        || (cashIds.Contains(r.AccountId) && !(CardIds.Count > 0 && !r.MoneyIn && r.CategoryId is { } c && CardPaymentCategoryIds.Contains(c))))
        .ToList();

    /// <summary>
    /// Projected end-of-day balance for each day after today up to <paramref name="to"/>, starting from today's balance.
    /// A due date up to a few days late is assumed to arrive tomorrow.
    /// </summary>
    public List<ForecastDay> Project(decimal startBalance, DateOnly today, DateOnly to, IReadOnlySet<int> cashIds, ForecastMode mode)
    {
        var tomorrow = today.AddDays(1);
        var events = new List<(DateOnly Date, decimal Amount, string Name)>();
        foreach (var r in ItemsFor(cashIds))
        {
            var grace = Recurring.Grace(r.Cadence);
            var first = Recurring.NextAfter(r, r.LastSeen.AddDays(grace));
            var name = CardIds.Contains(r.AccountId) ? $"{r.Name} · {r.Account.Name.Split(' ')[0]}" : r.Name;
            foreach (var d in Recurring.DueDates(r, first, to))
            {
                if (d >= tomorrow) events.Add((d, r.Amount, name));
                else if (d.AddDays(grace) >= today) events.Add((tomorrow, r.Amount, $"{name} (due {d:MMM d})"));
            }
        }
        // Everyday spending spread evenly over the days.
        var daily = mode == ForecastMode.Typical ? Math.Round(TypicalPerMonth * 12 / 365, 2) : 0;

        var byDay = events.ToLookup(e => e.Date);
        var result = new List<ForecastDay>();
        var balance = startBalance;
        for (var d = tomorrow; d <= to; d = d.AddDays(1))
        {
            var day = byDay[d].OrderBy(e => e.Amount).Select(e => new ForecastItem(e.Name, e.Amount)).ToList();
            if (daily > 0) day.Add(new(UsualSpendingLabel, -daily));
            balance += day.Sum(e => e.Amount);
            result.Add(new(d, balance, day.Where(e => e.Amount > 0).Sum(e => e.Amount), -day.Where(e => e.Amount < 0).Sum(e => e.Amount), day));
        }
        return result;
    }
}

/// <summary>The lowest your chequing balance is expected to get before the next payday, both ways.</summary>
public record PaydayLow(decimal TodayBalance, (decimal Amount, DateOnly Date) Certain, (decimal Amount, DateOnly Date) Typical,
    DateOnly Payday, int ConfirmedCount, bool HasKnownBalance)
{
    public static async Task<PaydayLow?> LoadAsync(BudgetDb db, DateOnly today)
    {
        var cash = (await db.Accounts.AsNoTracking().ToListAsync()).Where(a => AccountRoles.IsCash(a.Role)).ToList();
        if (cash.Count == 0) return null;
        var ids = cash.Select(a => a.Id).ToHashSet();
        var rows = (await Reporting.LoadRowsAsync(db, null, today)).Where(r => ids.Contains(r.AccountId)).ToList();
        var balance = Reporting.DailyBalances(rows, cash, today, today)[0].Balance;

        var payday = (await PaySchedule.LoadAsync(db)).PeriodFor(today).End.AddDays(1);
        var forecast = await Forecast.LoadAsync(db, today);
        (decimal, DateOnly) Low(ForecastMode mode)
        {
            var low = forecast.Project(balance, today, payday.AddDays(-1), ids, mode).Where(d => d.Balance < balance).MinBy(d => d.Balance);
            return (low?.Balance ?? balance, low?.Date ?? today);
        }
        return new(balance, Low(ForecastMode.Certain), Low(ForecastMode.Typical), payday,
            forecast.ItemsFor(ids).Count, cash.All(a => a.KnownBalance is not null));
    }
}
