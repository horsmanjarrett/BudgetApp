using BudgetApp.Data;

namespace BudgetApp.Services;

public enum MortgageEventKind
{
    /// <summary>One-time prepayment that comes straight off the balance.</summary>
    LumpSum,
    /// <summary>Money added to the balance (taking equity out, refinance costs).</summary>
    Borrow,
    /// <summary>New annual interest rate, in percent.</summary>
    Rate,
    /// <summary>New regular payment amount.</summary>
    Payment,
    /// <summary>Recalculate the regular payment so the balance is paid off over Years (refinance / renewal).</summary>
    Reamortize,
    /// <summary>Recalculate the regular payment so the balance is paid off by a date (keep the same payoff date).</summary>
    KeepPayoffDate,
}

/// <summary>Something that changes the mortgage on a date. Applied at the first payment on or after that date.</summary>
public record MortgageEvent(DateOnly Date, MortgageEventKind Kind, decimal Value, DateOnly? Until = null);

public record ScheduleRow(DateOnly Date, decimal Payment, decimal Interest, decimal Principal, decimal Prepaid, decimal Balance, decimal RatePct);

public record Schedule(List<ScheduleRow> Rows, decimal StartBalance, DateOnly StartDate, bool NeverPaysOff)
{
    public DateOnly? PayoffDate => NeverPaysOff || Rows.Count == 0 ? null : Rows[^1].Date;
    public decimal BalanceOn(DateOnly d) => Rows.LastOrDefault(r => r.Date <= d)?.Balance ?? StartBalance;
    public ScheduleRow? NextOnOrAfter(DateOnly d) => Rows.FirstOrDefault(r => r.Date >= d);
    public decimal InterestBetween(DateOnly from, DateOnly to) => Rows.Where(r => r.Date >= from && r.Date <= to).Sum(r => r.Interest);
    /// <summary>Balance for a chart point; null a month after payoff so the line stops.</summary>
    public decimal? ChartBalance(DateOnly d) => PayoffDate is { } p && d > p.AddMonths(1) ? null : BalanceOn(d);
    /// <summary>Regular payment in effect after a date (the last scheduled one before payoff, which may be smaller).</summary>
    public decimal PaymentAfter(DateOnly d) => Rows.Where(r => r.Date >= d).Select(r => r.Payment - r.Prepaid).FirstOrDefault();
}

/// <summary>
/// Canadian mortgage math. Fixed rates compound semi-annually (by law the quoted rate is "compounded semi-annually,
/// not in advance"); variable rates usually compound monthly. Accelerated payments are the monthly payment ÷ 2 or ÷ 4.
/// </summary>
public static class MortgageMath
{
    public static int PaymentsPerYear(PaymentFrequency f) => f switch
    {
        PaymentFrequency.Monthly => 12,
        PaymentFrequency.SemiMonthly => 24,
        PaymentFrequency.BiWeekly or PaymentFrequency.AcceleratedBiWeekly => 26,
        _ => 52,
    };

    public static double PeriodicRate(decimal annualPct, Compounding c, PaymentFrequency f)
    {
        var r = (double)annualPct / 100;
        var n = PaymentsPerYear(f);
        return c == Compounding.SemiAnnual ? Math.Pow(1 + r / 2, 2.0 / n) - 1 : Math.Pow(1 + r / 12, 12.0 / n) - 1;
    }

    /// <summary>Date of the k-th payment (0 = first). Monthly dates step by calendar month to avoid drift.</summary>
    public static DateOnly PaymentDate(DateOnly first, PaymentFrequency f, int k) => f switch
    {
        PaymentFrequency.Monthly => first.AddMonths(k),
        PaymentFrequency.SemiMonthly => first.AddMonths(k / 2).AddDays(k % 2 * 15),
        PaymentFrequency.BiWeekly or PaymentFrequency.AcceleratedBiWeekly => first.AddDays(14 * k),
        _ => first.AddDays(7 * k),
    };

    /// <summary>The regular payment that pays off a balance over a number of payments.</summary>
    public static decimal Annuity(decimal balance, double periodicRate, int payments)
    {
        if (payments <= 0) return balance;
        if (periodicRate <= 0) return Math.Round(balance / payments, 2);
        return Math.Round((decimal)((double)balance * periodicRate / (1 - Math.Pow(1 + periodicRate, -payments))), 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>Regular payment that pays the balance off in the given years, as a lender would quote it.</summary>
    public static decimal PaymentFor(decimal balance, decimal annualPct, Compounding c, PaymentFrequency f, double years)
    {
        var monthly = Annuity(balance, PeriodicRate(annualPct, c, PaymentFrequency.Monthly), (int)Math.Round(years * 12));
        return f switch
        {
            PaymentFrequency.AcceleratedBiWeekly => Math.Round(monthly / 2, 2),
            PaymentFrequency.AcceleratedWeekly => Math.Round(monthly / 4, 2),
            _ => Annuity(balance, PeriodicRate(annualPct, c, f), (int)Math.Round(years * PaymentsPerYear(f))),
        };
    }

    /// <summary>
    /// The starting point for projections: a statement balance if you entered one, otherwise the balance at the start of the term.
    /// </summary>
    public static (decimal Balance, DateOnly Date) Anchor(Mortgage m) =>
        m.KnownBalance is { } b && m.KnownBalanceDate is { } d && d >= m.TermStartDate ? (b, d) : (m.BalanceAtTermStart, m.TermStartDate);

    /// <summary>Projects every payment from the anchor until the mortgage is paid off (or 60 years, whichever first).</summary>
    public static Schedule Project(Mortgage m, IEnumerable<MortgageEvent>? events = null, bool fromTermStart = false)
    {
        var (balance, start) = fromTermStart ? (m.BalanceAtTermStart, m.TermStartDate) : Anchor(m);
        var startBalance = balance;
        var pending = (events ?? []).OrderBy(e => e.Date).ThenBy(e => e.Kind).ToList();
        var rate = m.AnnualRatePct;
        var payment = m.PaymentAmount;
        var n = PaymentsPerYear(m.Frequency);
        var rows = new List<ScheduleRow>();

        var k = 0;
        while (PaymentDate(m.FirstPaymentDate, m.Frequency, k) <= start && k < 10_000) k++;

        var limit = k + n * 60;
        var stalled = 0;
        for (; balance > 0.004m && k < limit; k++)
        {
            var date = PaymentDate(m.FirstPaymentDate, m.Frequency, k);
            var prepaid = 0m;
            foreach (var e in pending.Where(e => e.Date <= date).ToList())
            {
                pending.Remove(e);
                switch (e.Kind)
                {
                    case MortgageEventKind.LumpSum: var p = Math.Min(e.Value, balance); balance -= p; prepaid += p; break;
                    case MortgageEventKind.Borrow: balance += e.Value; break;
                    case MortgageEventKind.Rate: rate = e.Value; break;
                    case MortgageEventKind.Payment: payment = e.Value; break;
                    case MortgageEventKind.Reamortize: payment = PaymentFor(balance, rate, m.Compounding, m.Frequency, (double)e.Value); break;
                    case MortgageEventKind.KeepPayoffDate:
                        var left = 0;
                        while (PaymentDate(m.FirstPaymentDate, m.Frequency, k + left) <= e.Until) left++;
                        payment = Annuity(balance, PeriodicRate(rate, m.Compounding, m.Frequency), Math.Max(1, left));
                        break;
                }
            }
            if (balance <= 0.004m) { rows.Add(new(date, prepaid, 0, 0, prepaid, 0, rate)); break; }

            var interest = Math.Round(balance * (decimal)PeriodicRate(rate, m.Compounding, m.Frequency), 2, MidpointRounding.AwayFromZero);
            var pay = Math.Min(payment, balance + interest);
            balance = balance + interest - pay;
            rows.Add(new(date, pay + prepaid, interest, pay - interest, prepaid, Math.Max(0, balance), rate));

            // The payment doesn't cover the interest and nothing is scheduled to change that.
            stalled = pay <= interest ? stalled + 1 : 0;
            if (stalled > n && pending.Count == 0) return new(rows, startBalance, start, true);
        }
        return new(rows, startBalance, start, balance > 0.004m);
    }

    /// <summary>Most you can prepay in a year without a penalty.</summary>
    public static decimal LumpLimit(Mortgage m) => Math.Round(m.OriginalPrincipal * m.LumpSumLimitPct / 100, 2);

    /// <summary>First of each month from this month until a month after the payoff (40 years if it never pays off).</summary>
    public static List<DateOnly> ChartMonths(DateOnly? payoff)
    {
        var end = (payoff ?? Clock.Today.AddYears(40)).AddMonths(1);
        var list = new List<DateOnly>();
        for (var d = Clock.MonthStart(Clock.Today); d <= end; d = d.AddMonths(1)) list.Add(d);
        return list;
    }

    /// <summary>Drops the trailing zeros the database adds, so inputs show 4.79, not 4.7900.</summary>
    public static Mortgage Tidy(Mortgage m)
    {
        (m.OriginalPrincipal, m.BalanceAtTermStart, m.AnnualRatePct, m.PaymentAmount) =
            (Fmt.Plain(m.OriginalPrincipal), Fmt.Plain(m.BalanceAtTermStart), Fmt.Plain(m.AnnualRatePct), Fmt.Plain(m.PaymentAmount));
        (m.LumpSumLimitPct, m.PaymentIncreaseLimitPct) = (Fmt.Plain(m.LumpSumLimitPct), Fmt.Plain(m.PaymentIncreaseLimitPct));
        if (m.KnownBalance is { } k) m.KnownBalance = Fmt.Plain(k);
        return m;
    }

    public static string FrequencyLabel(PaymentFrequency f) => f switch
    {
        PaymentFrequency.SemiMonthly => "Semi-monthly",
        PaymentFrequency.BiWeekly => "Bi-weekly",
        PaymentFrequency.AcceleratedBiWeekly => "Accelerated bi-weekly",
        PaymentFrequency.AcceleratedWeekly => "Accelerated weekly",
        _ => f.ToString(),
    };

    public static string PerPayment(PaymentFrequency f) => f switch
    {
        PaymentFrequency.Monthly => "month",
        PaymentFrequency.SemiMonthly => "half-month",
        PaymentFrequency.BiWeekly or PaymentFrequency.AcceleratedBiWeekly => "2 weeks",
        _ => "week",
    };

    /// <summary>"3 yrs 4 mos" between two dates.</summary>
    public static string Span(DateOnly from, DateOnly to)
    {
        var months = (to.Year - from.Year) * 12 + to.Month - from.Month - (to.Day < from.Day ? 1 : 0);
        months = Math.Abs(months);
        var (y, mo) = (months / 12, months % 12);
        return (y, mo) switch
        {
            (0, 0) => "less than a month",
            (0, _) => $"{mo} mo{(mo == 1 ? "" : "s")}",
            (_, 0) => $"{y} yr{(y == 1 ? "" : "s")}",
            _ => $"{y} yr{(y == 1 ? "" : "s")} {mo} mo{(mo == 1 ? "" : "s")}",
        };
    }
}
