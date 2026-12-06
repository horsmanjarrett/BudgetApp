using BudgetApp.Data;

namespace BudgetApp.Services;

/// <summary>Spending in a category for a period and for the same dates a year earlier.</summary>
public record YoyLine(int CategoryId, string Name, decimal ThisPeriod, decimal LastPeriod)
{
    public decimal Change => ThisPeriod - LastPeriod;
    public double? ChangePct => LastPeriod > 0 ? (double)(Change / LastPeriod) : null;
}

/// <summary>A month's income, recurring bills and everything else.</summary>
public record FixedMonth(Period Month, decimal Income, decimal Fixed, decimal Flexible)
{
    public double? FixedShare => Income > 0 ? (double)(Fixed / Income) : null;
}

public record PriceChange(DateOnly Date, decimal From, decimal To);

/// <summary>A recurring bill's charges over time: first and latest amounts, every price change, and the last year's cost.</summary>
public record BillHistory(int Id, string Name, string Account, bool Variable, DateOnly Since, decimal First, decimal Latest, decimal LastYear,
    int Charges, IReadOnlyList<PriceChange> Changes)
{
    public double? ChangePct => First > 0 ? (double)((Latest - First) / First) : null;
}

public record PortfolioPoint(DateOnly Date, decimal PutIn, decimal Value);

/// <summary>A category's average spending in each calendar month (index 0 = January); null where no year covers that month.</summary>
public record SeasonalLine(int CategoryId, string Name, decimal?[] ByMonth)
{
    public decimal MonthlyAverage => ByMonth.Where(v => v is not null).Select(v => v!.Value).DefaultIfEmpty().Average();
    public decimal YearTotal => ByMonth.Sum(v => v ?? MonthlyAverage);
}

public record MerchantMonth(Period Month, decimal Spent, int Visits);

public record BudgetMonth(Period Month, decimal Budget, decimal Spent, int CloseAt = Budgets.DefaultCloseAt, int OverAt = Budgets.DefaultOverAt)
{
    public BudgetStatus Status => Budgets.StatusFor(Spent, Budget, CloseAt, OverAt);
}

/// <summary>A budget's record over past months, with what's typically spent and a budget that would usually hold.</summary>
public record BudgetRecord(int CategoryId, string Name, decimal CurrentBudget, BudgetPeriod Per, IReadOnlyList<BudgetMonth> Months)
{
    public int Over => Months.Count(m => m.Status == BudgetStatus.Over);
    public int Close => Months.Count(m => m.Status == BudgetStatus.Close);
    public int Under => Months.Count(m => m.Status == BudgetStatus.OnTrack);
    public decimal Average => Months.Count == 0 ? 0 : Math.Round(Months.Average(m => m.Spent), 2);
    public decimal Typical => History.Percentile(Months.Select(m => m.Spent), 0.5m);
    /// <summary>Enough for about 4 months in 5 (the 80th percentile), rounded up to $10.</summary>
    public decimal Suggested => Math.Ceiling(History.Percentile(Months.Select(m => m.Spent), 0.8m) / 10) * 10;
}

public record LowPoint(Period Period, decimal Lowest, DateOnly On);

public record MortgageYear(int Year, decimal Paid, decimal Interest, decimal Principal, decimal Prepaid, decimal EndBalance, bool Projected);

/// <summary>An expense that has been paid back, and how long it took.</summary>
public record PaidBack(OwedItem Expense, DateOnly PaidOn)
{
    public int Days => PaidOn.DayNumber - Expense.Date.DayNumber;
}

/// <summary>Calculations behind the History page: how spending, income, bills, savings and debts have moved over time.</summary>
public static class History
{
    /// <summary>Spending per category for from..to against the same dates a year earlier, biggest change first.</summary>
    public static List<YoyLine> YearOverYear(IEnumerable<TxRow> rows, DateOnly from, DateOnly to)
    {
        var spending = rows.Where(Reporting.IsSpending).ToList();
        Dictionary<(int Id, string Name), decimal> Totals(DateOnly f, DateOnly t) => spending.Where(r => r.Date >= f && r.Date <= t)
            .GroupBy(r => (r.CategoryId ?? 0, r.CategoryName ?? "Uncategorized")).ToDictionary(g => g.Key, g => -g.Sum(r => r.Amount));
        var now = Totals(from, to);
        var before = Totals(from.AddYears(-1), to.AddYears(-1));
        return now.Keys.Union(before.Keys)
            .Select(k => new YoyLine(k.Id, k.Name, now.GetValueOrDefault(k), before.GetValueOrDefault(k)))
            .Where(l => l.ThisPeriod != 0 || l.LastPeriod != 0)
            .OrderByDescending(l => Math.Abs(l.Change)).ToList();
    }

    /// <summary>Each month's spending split into recurring bills (by account and merchant) and everything else.</summary>
    public static List<FixedMonth> FixedVsFlexible(IEnumerable<TxRow> rows, IReadOnlyList<Period> months, IReadOnlySet<(int AccountId, string MerchantKey)> bills)
    {
        var list = rows.ToList();
        return months.Select(m =>
        {
            var inMonth = list.Where(r => m.Contains(r.Date)).ToList();
            var spending = inMonth.Where(Reporting.IsSpending).ToList();
            var fixedOut = -spending.Where(r => bills.Contains((r.AccountId, r.MerchantKey))).Sum(r => r.Amount);
            return new FixedMonth(m, Reporting.MoneyIn(inMonth), fixedOut, -spending.Sum(r => r.Amount) - fixedOut);
        }).ToList();
    }

    /// <summary>
    /// Each recurring bill's charges (two on one day count as one), its price changes (a change of at least 1% or 50¢;
    /// none listed for bills whose amount always varies, like utilities), and what it cost over the last year.
    /// </summary>
    public static List<BillHistory> BillPrices(IEnumerable<TxRow> rows, IEnumerable<RecurringItem> bills, DateOnly today)
    {
        var byKey = rows.Where(r => r.Amount < 0).GroupBy(r => (r.AccountId, r.MerchantKey)).ToDictionary(g => g.Key, g => g.ToList());
        var result = new List<BillHistory>();
        foreach (var b in bills.Where(b => !b.MoneyIn && b.Status != RecurringStatus.Dismissed))
        {
            if (!byKey.TryGetValue((b.AccountId, b.MerchantKey), out var charges)) continue;
            var occ = charges.GroupBy(r => r.Date).Select(g => (Date: g.Key, Amount: -g.Sum(r => r.Amount))).OrderBy(o => o.Date).ToList();
            var changes = new List<PriceChange>();
            if (!b.Variable)
                for (var i = 1; i < occ.Count; i++)
                    if (Math.Abs(occ[i].Amount - occ[i - 1].Amount) >= Math.Max(0.5m, occ[i - 1].Amount * 0.01m))
                        changes.Add(new PriceChange(occ[i].Date, occ[i - 1].Amount, occ[i].Amount));
            result.Add(new BillHistory(b.Id, b.Name, b.Account?.Name ?? "", b.Variable, occ[0].Date, occ[0].Amount, occ[^1].Amount,
                occ.Where(o => o.Date > today.AddYears(-1)).Sum(o => o.Amount), occ.Count, changes));
        }
        return result.OrderByDescending(r => r.LastYear).ToList();
    }

    /// <summary>
    /// What's been put into investments (buys less sells) and what it was worth at each date: shares held × that month's
    /// closing price, or the last trade price when no close is known.
    /// </summary>
    public static List<PortfolioPoint> PortfolioHistory(IEnumerable<StockTrade> trades, IReadOnlyList<DateOnly> dates, Func<string, DateOnly, decimal?> closeOn)
    {
        var list = trades.OrderBy(t => t.TradeDate).ThenBy(t => t.Id).ToList();
        return dates.Select(d =>
        {
            var held = list.Where(t => t.TradeDate <= d).ToList();
            var putIn = held.Sum(t => t.Side == TradeSide.Buy ? t.Quantity * t.Price + t.Fees : -(t.Quantity * t.Price - t.Fees));
            var value = held.GroupBy(t => t.Symbol).Sum(g =>
            {
                var shares = Math.Max(0, g.Sum(t => t.Side == TradeSide.Buy ? t.Quantity : -t.Quantity));
                return shares == 0 ? 0 : shares * (closeOn(g.Key, d) ?? g.Last().Price);
            });
            return new PortfolioPoint(d, Math.Round(putIn, 2), Math.Round(value, 2));
        }).ToList();
    }

    /// <summary>
    /// Average spending per category in each calendar month, over the full months in the range (so a January average uses
    /// every January covered). Categories with nothing spent are left out.
    /// </summary>
    public static List<SeasonalLine> Seasonal(IEnumerable<TxRow> rows, IReadOnlyList<Period> fullMonths)
    {
        var spending = rows.Where(r => Reporting.IsSpending(r) && fullMonths.Any(m => m.Contains(r.Date))).ToList();
        var monthsCovered = Enumerable.Range(1, 12).Select(m => fullMonths.Count(p => p.Start.Month == m)).ToArray();
        return spending.GroupBy(r => (Id: r.CategoryId ?? 0, Name: r.CategoryName ?? "Uncategorized"))
            .Select(g =>
            {
                var byMonth = new decimal?[12];
                for (var m = 0; m < 12; m++)
                    if (monthsCovered[m] > 0)
                        byMonth[m] = Math.Round(-g.Where(r => r.Date.Month == m + 1).Sum(r => r.Amount) / monthsCovered[m], 2);
                return new SeasonalLine(g.Key.Id, g.Key.Name, byMonth);
            })
            .Where(l => l.MonthlyAverage > 0).OrderByDescending(l => l.MonthlyAverage).ToList();
    }

    public static List<MerchantMonth> MerchantMonths(IEnumerable<TxRow> rows, string merchant, IReadOnlyList<Period> months)
    {
        var spending = rows.Where(r => Reporting.IsSpending(r) && r.MerchantKey == merchant).ToList();
        return months.Select(m =>
        {
            var inMonth = spending.Where(r => m.Contains(r.Date)).ToList();
            return new MerchantMonth(m, -inMonth.Sum(r => r.Amount), inMonth.Where(r => r.Amount < 0).Select(r => r.Id).Distinct().Count());
        }).ToList();
    }

    /// <summary>Each budget against what was spent in each of these months (pay-period budgets restated for a month).</summary>
    public static List<BudgetRecord> BudgetTrackRecord(IEnumerable<TxRow> rows, IEnumerable<CategoryBudget> budgets, IReadOnlyList<Period> months, PeriodCalendar cal)
    {
        var list = rows.ToList();
        var spentByMonth = months.Select(m => Budgets.SpentByCategory(list.Where(r => m.Contains(r.Date)))).ToList();
        return budgets.Select(b => new BudgetRecord(b.CategoryId, b.Category?.Name ?? "", b.Amount, b.Period,
                months.Select((m, i) => new BudgetMonth(m, Budgets.Scale(b, m, cal), Math.Max(0, spentByMonth[i].GetValueOrDefault(b.CategoryId)),
                    Budgets.Thresholds(b).CloseAt, Budgets.Thresholds(b).OverAt)).ToList()))
            .OrderByDescending(r => r.Over).ThenBy(r => r.Name).ToList();
    }

    /// <summary>The lowest end-of-day balance in each period, and the day it happened.</summary>
    public static List<LowPoint> LowestPerPeriod(IEnumerable<TxRow> allRows, IReadOnlyList<Account> accounts, IReadOnlyList<Period> periods, DateOnly today)
    {
        if (periods.Count == 0 || accounts.Count == 0) return [];
        var end = periods[^1].End > today ? today : periods[^1].End;
        var days = Reporting.DailyBalances(allRows, accounts, periods[0].Start, end);
        return periods.Where(p => p.Start <= end).Select(p =>
        {
            var low = days.Where(d => p.Contains(d.Date)).MinBy(d => d.Balance);
            return new LowPoint(p, low.Balance, low.Date);
        }).ToList();
    }

    /// <summary>Mortgage payments by calendar year from the start of the term: interest vs. principal, and the balance at year end.</summary>
    public static List<MortgageYear> MortgageByYear(Schedule s, DateOnly today) => s.Rows.GroupBy(r => r.Date.Year)
        .Select(g => new MortgageYear(g.Key, g.Sum(r => r.Payment), g.Sum(r => r.Interest), g.Sum(r => r.Principal), g.Sum(r => r.Prepaid),
            g.Last().Balance, g.Key > today.Year || (g.Key == today.Year && g.Last().Date > today)))
        .ToList();

    /// <summary>
    /// Matches payments to expenses oldest first (as the Reimbursements page does) and reports when each expense was fully
    /// paid back.
    /// </summary>
    public static List<PaidBack> Turnaround(IReadOnlyList<OwedItem> expensesOldestFirst, IReadOnlyList<PaymentItem> paymentsOldestFirst)
    {
        var result = new List<PaidBack>();
        var left = expensesOldestFirst.Select(e => e.Amount).ToArray();
        var next = 0;
        foreach (var p in paymentsOldestFirst)
        {
            var money = p.Amount;
            while (money > 0 && next < left.Length)
            {
                var take = Math.Min(money, left[next]);
                (left[next], money) = (left[next] - take, money - take);
                if (left[next] > 0) break;
                result.Add(new PaidBack(expensesOldestFirst[next], p.Date));
                next++;
            }
        }
        return result;
    }

    /// <summary>The value below which the given share of amounts fall (linear between neighbours).</summary>
    public static decimal Percentile(IEnumerable<decimal> values, decimal share)
    {
        var v = values.Order().ToList();
        if (v.Count == 0) return 0;
        var pos = share * (v.Count - 1);
        var lo = (int)Math.Floor(pos);
        var hi = Math.Min(v.Count - 1, lo + 1);
        return Math.Round(v[lo] + (v[hi] - v[lo]) * (pos - lo), 2);
    }

    /// <summary>The months from..to that are wholly in the past (so a half-finished month doesn't skew averages).</summary>
    public static List<Period> FullMonths(PeriodCalendar cal, DateOnly from, DateOnly to, DateOnly today) =>
        cal.Buckets(PeriodType.Monthly, from, to).Where(m => m.Start >= from && m.End <= to && m.End < today).ToList();
}
