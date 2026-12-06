using static BudgetApp.Services.Clock;
using BudgetApp.Data;

namespace BudgetApp.Services;

public record GoalProgress(SavingsGoal Goal, decimal Saved, decimal PerMonthLately, decimal? NeededPerMonth, DateOnly? ProjectedDate, GoalStatus Status)
{
    public decimal Remaining => Math.Max(0, Goal.Target - Saved);
    public double Fraction => Goal.Target <= 0 ? 1 : Math.Clamp((double)(Saved / Goal.Target), 0, 1);
}

public record RoomStatus(ContributionRoom Room, decimal Imported, decimal Withdrawals, DateOnly From, DateOnly To)
{
    public decimal Contributed => Imported + Room.OtherContributions;
    public decimal Left => Room.Room - Contributed;
    /// <summary>RRSPs allow $2,000 over the limit without penalty; TFSAs allow nothing.</summary>
    public decimal Buffer => Room.Kind == PlanKind.Rrsp ? 2000 : 0;
    public bool Over => Left < -Buffer;
}

public static class Planning
{
    /// <summary>Money moved into a category from your everyday accounts (net of money taken back out).</summary>
    static decimal MovedIn(IEnumerable<TxRow> rows, int categoryId, IReadOnlyDictionary<int, Account> accounts, DateOnly from, DateOnly to) =>
        -rows.Where(r => r.CategoryId == categoryId && r.Date >= from && r.Date <= to && Reporting.FromEveryday(r, accounts)).Sum(r => r.Amount);

    public static GoalProgress Progress(SavingsGoal g, IReadOnlyList<TxRow> rows, IReadOnlyDictionary<int, Account> accounts)
    {
        var lately = Today.AddDays(-90);
        decimal saved, last90;
        switch (g.Source)
        {
            case GoalSource.Account when g.AccountIds().Where(accounts.ContainsKey).Select(id => accounts[id]).ToList() is { Count: > 0 } accts:
                // Several accounts add up (e.g. savings plus a TFSA).
                saved = accts.Sum(a => Reporting.BalanceOn(rows, a, Today));
                last90 = saved - accts.Sum(a => Reporting.BalanceOn(rows, a, lately));
                break;
            case GoalSource.Category when g.CategoryId is { } cat:
                saved = g.ManualAmount + MovedIn(rows, cat, accounts, g.StartDate, Today);
                last90 = MovedIn(rows, cat, accounts, lately > g.StartDate ? lately : g.StartDate, Today);
                break;
            default:
                saved = g.ManualAmount;
                last90 = 0;
                break;
        }

        // Pace over the last 3 months (or since the goal started, if that's sooner).
        var days = Math.Max(30, Today.DayNumber - (lately > g.StartDate ? lately : g.StartDate).DayNumber);
        var perMonth = Math.Round(last90 / days * 30.44m, 2);
        var remaining = g.Target - saved;
        DateOnly? projected = remaining <= 0 ? Today : perMonth > 0 ? Today.AddDays((int)Math.Ceiling((double)(remaining / perMonth) * 30.44)) : null;
        decimal? needed = null;
        if (g.TargetDate is { } td && remaining > 0)
            needed = Math.Round(remaining / Math.Max(1m, (td.DayNumber - Today.DayNumber) / 30.44m), 2);

        var status = remaining <= 0 ? GoalStatus.Done
            : g.TargetDate is null ? GoalStatus.NoDate
            : projected is { } p && p <= g.TargetDate ? GoalStatus.OnTrack
            : GoalStatus.Behind;
        return new(g, saved, perMonth, needed, projected, status);
    }

    /// <summary>
    /// Contributions window: TFSA = the calendar year. RRSP = from day 61 of the year to day 60 of the next,
    /// the usual period for contributions deducted on that year's return.
    /// </summary>
    public static (DateOnly From, DateOnly To) Window(PlanKind kind, int year) => kind == PlanKind.Tfsa
        ? (new(year, 1, 1), new(year, 12, 31))
        : (new DateOnly(year, 1, 1).AddDays(60), new DateOnly(year + 1, 1, 1).AddDays(59));

    /// <summary>
    /// Whose plan a transaction went to: the owner of the TFSA/RRSP account linked to that category when there's
    /// exactly one, otherwise the transaction's owner (set on the transaction, or its account's owner).
    /// </summary>
    public static Owner ContributionOwner(TxRow r, IReadOnlyDictionary<int, Account> accounts)
    {
        var linked = accounts.Values.Where(a => a.CategoryId == r.CategoryId && a.CategoryId != null && a.Owner != Owner.Joint)
            .Select(a => a.Owner).Distinct().ToList();
        return linked.Count == 1 ? linked[0] : r.Owner;
    }

    public static RoomStatus Status(ContributionRoom room, IReadOnlyList<TxRow> rows, IReadOnlyDictionary<int, Account> accounts)
    {
        var tag = room.Kind == PlanKind.Tfsa ? TaxTag.Tfsa : TaxTag.Rrsp;
        var (from, to) = Window(room.Kind, room.Year);
        var mine = rows.Where(r => r.TaxTag == tag && r.Date >= from && r.Date <= to
                                   && Reporting.FromEveryday(r, accounts)
                                   && ContributionOwner(r, accounts) == room.Owner).ToList();
        return new(room, -mine.Where(r => r.Amount < 0).Sum(r => r.Amount), mine.Where(r => r.Amount > 0).Sum(r => r.Amount), from, to);
    }

    /// <summary>TFSA dollar limit added each January.</summary>
    public static decimal TfsaLimit(int year) => year switch
    {
        <= 2008 => 0,
        <= 2012 => 5000,
        <= 2014 => 5500,
        2015 => 10000,
        <= 2018 => 5500,
        <= 2022 => 6000,
        2023 => 6500,
        _ => 7000,
    };

    /// <summary>Next year's TFSA room: what's left + this year's withdrawals + the new yearly limit.</summary>
    public static decimal NextTfsaRoom(RoomStatus s) => Math.Max(0, s.Left) + s.Withdrawals + TfsaLimit(s.Room.Year + 1);
}
