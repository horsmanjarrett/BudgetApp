using BudgetApp.Data;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Services;

public record TaxLine(TaxTag Tag, decimal Total, IReadOnlyList<TxRow> Rows, IReadOnlyDictionary<Owner, decimal> ByOwner, int WithReceipt, string Window);

public record MonthTotals(int Month, decimal In, decimal Out, decimal ToSavings)
{
    public decimal Net => In - Out;
}

public record CategoryYear(string Name, decimal ThisYear, decimal LastYear);

public record NameAmount(string Name, decimal Amount, int Count = 0);

/// <summary>Everything on the year-end summary, for the page and the Excel download.</summary>
public record YearEndReport(
    int Year, People People,
    IReadOnlyList<TaxLine> Tax, IReadOnlyList<RoomStatus> Rooms,
    decimal In, decimal Out, decimal ToSavings, decimal LastIn, decimal LastOut,
    IReadOnlyList<MonthTotals> Months, IReadOnlyList<CategoryYear> Categories,
    IReadOnlyList<NameAmount> Merchants, IReadOnlyList<TxRow> Biggest,
    IReadOnlyList<NameAmount> Recurring, OwnerSplit ByOwner,
    WorthPoint? WorthStart, WorthPoint? WorthEnd,
    decimal MortgagePaid, decimal? MortgageInterest, decimal? MortgagePrincipal,
    IReadOnlyList<GoalProgress> Goals, IReadOnlyList<int> YearsWithData, bool LastYearComplete)
{
    public decimal Saved => In - Out;
    public double? SavingsRate => In > 0 ? (double)(Saved / In) : null;
}

public static class YearEnd
{
    public static async Task<YearEndReport> BuildAsync(BudgetDb db, int year)
    {
        var people = await People.LoadAsync(db);
        var accounts = await db.Accounts.AsNoTracking().ToDictionaryAsync(a => a.Id);
        var all = await Reporting.LoadRowsAsync(db, null, null);
        var start = new DateOnly(year, 1, 1);
        var end = new DateOnly(year, 12, 31);
        var rows = all.Where(r => r.Date >= start && r.Date <= end).ToList();
        var last = all.Where(r => r.Date.Year == year - 1).ToList();
        var withReceipt = (await db.Attachments.Select(a => a.TransactionId).Distinct().ToListAsync()).ToHashSet();

        // Tax items. RRSP follows the contribution window for that tax year; everything else is the calendar year.
        var tax = new List<TaxLine>();
        foreach (var tag in Enum.GetValues<TaxTag>().Where(t => t != TaxTag.None))
        {
            var (from, to) = tag == TaxTag.Rrsp ? Planning.Window(PlanKind.Rrsp, year) : (start, end);
            var lines = all.Where(r => r.TaxTag == tag && r.Date >= from && r.Date <= to && r.Amount < 0 && Reporting.FromEveryday(r, accounts))
                .OrderBy(r => r.Date).ToList();
            if (lines.Count == 0) continue;
            var perOwner = lines.GroupBy(r => tag is TaxTag.Rrsp or TaxTag.Tfsa ? Planning.ContributionOwner(r, accounts) : r.Owner)
                .ToDictionary(g => g.Key, g => -g.Sum(r => r.Amount));
            tax.Add(new(tag, -lines.Sum(r => r.Amount), lines, perOwner, lines.Count(r => withReceipt.Contains(r.Id)),
                $"{from:MMM d, yyyy} – {to:MMM d, yyyy}"));
        }

        var rooms = (await db.ContributionRooms.AsNoTracking().Where(r => r.Year == year).ToListAsync())
            .Select(r => Planning.Status(r, all, accounts)).ToList();

        var months = Enumerable.Range(1, 12).Select(m =>
        {
            var mr = rows.Where(r => r.Date.Month == m).ToList();
            return new MonthTotals(m, Reporting.MoneyIn(mr), Reporting.MoneyOut(mr), Reporting.ToSavings(mr, accounts));
        }).ToList();

        static Dictionary<string, decimal> Spend(IEnumerable<TxRow> rs) => rs.Where(Reporting.IsSpending)
            .GroupBy(r => r.CategoryName ?? "Uncategorized").ToDictionary(g => g.Key, g => -g.Sum(r => r.Amount));
        var thisCats = Spend(rows);
        var lastCats = Spend(last);
        var categories = thisCats.Keys.Union(lastCats.Keys)
            .Select(k => new CategoryYear(k, thisCats.GetValueOrDefault(k), lastCats.GetValueOrDefault(k)))
            .Where(c => c.ThisYear > 0 || c.LastYear > 0).OrderByDescending(c => c.ThisYear).ToList();

        var spending = rows.Where(Reporting.IsSpending).ToList();
        var merchants = spending.GroupBy(r => r.MerchantKey)
            .Select(g => new NameAmount(g.Key, -g.Sum(r => r.Amount), g.Count())).Where(m => m.Amount > 0)
            .OrderByDescending(m => m.Amount).Take(15).ToList();
        var biggest = spending.OrderBy(r => r.Amount).Take(10).ToList();

        // Recurring bills and subscriptions actually charged this year.
        var items = await db.RecurringItems.AsNoTracking().Where(r => r.Status == RecurringStatus.Confirmed && !r.MoneyIn).ToListAsync();
        var recurring = items.Select(i =>
            {
                var charges = rows.Where(r => r.AccountId == i.AccountId && r.MerchantKey == i.MerchantKey && r.Amount < 0).ToList();
                return new NameAmount(i.Name, -charges.Sum(r => r.Amount), charges.Count);
            })
            .Where(x => x.Amount > 0).OrderByDescending(x => x.Amount).ToList();

        var byOwner = Reporting.ByOwner(rows, people, accounts);

        var calc = await NetWorthCalculator.LoadAsync(db, all);
        var first = calc.FirstDate();
        var today = Clock.Today;
        WorthPoint? worthStart = first <= start.AddDays(-1) ? calc.PointOn(start.AddDays(-1)) : null;
        WorthPoint? worthEnd = first <= end ? calc.PointOn(end < today ? end : today) : null;

        var mortgagePaid = -rows.Where(r => r.Role == CategoryRole.Mortgage && r.Amount < 0 && !(accounts.TryGetValue(r.AccountId, out var a) && a.Role == AccountRole.Mortgage)).Sum(r => r.Amount);
        decimal? interest = null, principal = null;
        if (await db.Mortgages.AsNoTracking().OrderBy(m => m.Id).FirstOrDefaultAsync() is { } mortgage && mortgage.TermStartDate <= end)
        {
            var paid = MortgageMath.Project(mortgage, fromTermStart: true).Rows.Where(r => r.Date >= start && r.Date <= end).ToList();
            if (paid.Count > 0) (interest, principal) = (paid.Sum(r => r.Interest), paid.Sum(r => r.Principal));
        }

        var goals = (await db.SavingsGoals.AsNoTracking().Where(g => !g.Archived).ToListAsync())
            .Select(g => Planning.Progress(g, all, accounts)).ToList();

        var years = all.Select(r => r.Date.Year).Append(today.Year).Distinct().OrderDescending().ToList();

        return new(year, people, tax, rooms, Reporting.MoneyIn(rows), Reporting.MoneyOut(rows), Reporting.ToSavings(rows, accounts),
            Reporting.MoneyIn(last), Reporting.MoneyOut(last), months, categories, merchants, biggest, recurring, byOwner,
            worthStart, worthEnd, mortgagePaid, interest, principal, goals, years,
            // Only compare with last year when the statements cover all of it.
            all.Count > 0 && all.Min(r => r.Date) <= new DateOnly(year - 1, 1, 15));
    }
}
