using BudgetApp.Data;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Services;

/// <summary>Excel downloads: everything in the app, or one year's summary for tax time.</summary>
public class ExportService(IDbContextFactory<BudgetDb> factory)
{
    const string MoneyFormat = "$#,##0.00;-$#,##0.00";

    public async Task<byte[]> EverythingAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        var people = await People.LoadAsync(db);
        using var wb = new XLWorkbook();

        var txns = await db.Transactions.AsNoTracking().Include(t => t.Account).Include(t => t.Category)
            .Include(t => t.Splits).ThenInclude(s => s.Category).OrderBy(t => t.Date).ThenBy(t => t.Id).ToListAsync();
        var fileCounts = await db.Attachments.GroupBy(a => a.TransactionId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count);
        Sheet(wb, "Transactions", ["Date", "Account", "Whose", "Description", "Merchant", "Category", "Type", "Amount", "Split note", "Needs review", "Receipts"],
            txns.SelectMany(t => t.Splits.Count == 0
                ? [new object?[] { t.Date, t.Account.Name, people.Name(t.Owner ?? t.Account.Owner), t.Description, t.MerchantKey, t.Category?.Name, t.Category?.Kind.ToString(), t.Amount, null, t.NeedsReview, fileCounts.GetValueOrDefault(t.Id) }]
                : t.Splits.Select(s => new object?[] { t.Date, t.Account.Name, people.Name(t.Owner ?? t.Account.Owner), t.Description, t.MerchantKey, s.Category?.Name, s.Category?.Kind.ToString(), s.Amount, s.Note ?? "(split)", t.NeedsReview, fileCounts.GetValueOrDefault(t.Id) })),
            moneyCols: [8]);

        var cats = await db.Categories.AsNoTracking().OrderBy(c => c.Kind).ThenBy(c => c.Name).ToListAsync();
        var catNames = cats.ToDictionary(c => c.Id, c => c.Name);
        Sheet(wb, "Accounts", ["Account", "Whose", "Type", "Money moved here counts as", "Known balance", "As of", "In net worth"],
            (await db.Accounts.AsNoTracking().OrderBy(a => a.Name).ToListAsync()).Select(a => new object?[]
                { a.Name, people.Name(a.Owner), AccountRoles.Label(a.Role), a.CategoryId is { } c ? catNames.GetValueOrDefault(c) : null, a.KnownBalance, a.KnownBalanceDate, a.IncludeInNetWorth }),
            moneyCols: [5]);
        Sheet(wb, "Categories", ["Category", "Type", "Tax"], cats.Select(c => new object?[] { c.Name, c.Kind.ToString(), c.TaxTag == TaxTag.None ? null : TaxTags.Label(c.TaxTag) }));
        Sheet(wb, "Budgets", ["Category", "Amount", "Per"],
            (await db.CategoryBudgets.AsNoTracking().Include(b => b.Category).ToListAsync()).Select(b => new object?[] { b.Category.Name, b.Amount, b.Period.ToString() }), moneyCols: [2]);
        Sheet(wb, "Bills & recurring", ["Name", "Account", "Status", "How often", "Amount", "Last seen"],
            (await db.RecurringItems.AsNoTracking().Include(r => r.Account).Where(r => r.Status != RecurringStatus.Dismissed).ToListAsync())
                .Select(r => new object?[] { r.Name, r.Account.Name, r.Status.ToString(), Recurring.Label(r.Cadence), r.Amount, r.LastSeen }), moneyCols: [5]);

        var rows = await Reporting.LoadRowsAsync(db, null, null);
        var accounts = await db.Accounts.AsNoTracking().ToDictionaryAsync(a => a.Id);
        Sheet(wb, "Goals", ["Goal", "Whose", "Target", "Saved", "By", "Status"],
            (await db.SavingsGoals.AsNoTracking().ToListAsync()).Select(g => Planning.Progress(g, rows, accounts))
                .Select(p => new object?[] { p.Goal.Name, people.Name(p.Goal.Owner), p.Goal.Target, p.Saved, p.Goal.TargetDate, p.Status.ToString() }), moneyCols: [3, 4]);
        Sheet(wb, "TFSA & RRSP room", ["Year", "Plan", "Whose", "Room", "Contributed", "Left"],
            (await db.ContributionRooms.AsNoTracking().OrderBy(r => r.Year).ToListAsync()).Select(r => Planning.Status(r, rows, accounts))
                .Select(s => new object?[] { s.Room.Year, s.Room.Kind.ToString().ToUpperInvariant(), people.Name(s.Room.Owner), s.Room.Room, s.Contributed, s.Left }), moneyCols: [4, 5, 6]);

        var calc = await NetWorthCalculator.LoadAsync(db, rows);
        var today = Clock.Today;
        var first = calc.FirstDate();
        Sheet(wb, "Net worth", ["Date", "Own", "Owe", "Net worth"],
            Clock.MonthEnds(first, today).Select(d => calc.PointOn(d)).Select(p => new object?[] { p.Date, p.Assets, p.Liabilities, p.Net }), moneyCols: [2, 3, 4]);

        if (await db.Mortgages.AsNoTracking().OrderBy(m => m.Id).FirstOrDefaultAsync() is { } m)
            Sheet(wb, "Mortgage schedule", ["Date", "Payment", "Interest", "Principal", "Prepaid", "Balance after", "Rate %"],
                MortgageMath.Project(m, fromTermStart: true).Rows.Select(r => new object?[] { r.Date, r.Payment, r.Interest, r.Principal, r.Prepaid, r.Balance, r.RatePct }),
                moneyCols: [2, 3, 4, 5, 6]);

        Sheet(wb, "Stock trades", ["Date", "Symbol", "Buy/sell", "Shares", "Price", "Fees", "Currency", "Account"],
            (await db.StockTrades.AsNoTracking().OrderBy(t => t.TradeDate).ToListAsync())
                .Select(t => new object?[] { t.TradeDate, t.Symbol, t.Side.ToString(), t.Quantity, t.Price, t.Fees, t.Currency, t.Account }), moneyCols: [5, 6]);

        return Save(wb);
    }

    public async Task<byte[]> YearEndAsync(int year)
    {
        await using var db = await factory.CreateDbContextAsync();
        var r = await YearEnd.BuildAsync(db, year);
        var p = r.People;
        using var wb = new XLWorkbook();

        Sheet(wb, "Summary", ["", "Amount"],
        [
            ["Income", r.In], ["Spending", r.Out], [r.Saved >= 0 ? "Saved" : "Under water", r.Saved],
            ["Savings rate", r.SavingsRate is { } rate ? $"{rate:0%}" : ""], ["Moved to savings / TFSA / RRSP", r.ToSavings],
            ["Net worth at start", r.WorthStart?.Net], ["Net worth at end", r.WorthEnd?.Net],
            ["Mortgage payments", r.MortgagePaid], ["Mortgage interest (est.)", r.MortgageInterest], ["Mortgage principal (est.)", r.MortgagePrincipal],
        ], moneyCols: [2]);

        Sheet(wb, "Tax summary", ["Item", "Total", p.A, p.B, "Joint", "Transactions", "With receipt", "Period"],
            r.Tax.Select(t => new object?[] { TaxTags.Label(t.Tag), t.Total, t.ByOwner.GetValueOrDefault(Owner.PersonA), t.ByOwner.GetValueOrDefault(Owner.PersonB),
                t.ByOwner.GetValueOrDefault(Owner.Joint), t.Rows.Count, t.WithReceipt, t.Window }), moneyCols: [2, 3, 4, 5]);
        Sheet(wb, "Tax details", ["Item", "Date", "Description", "Whose", "Amount"],
            r.Tax.SelectMany(t => t.Rows.Select(x => new object?[] { TaxTags.Label(t.Tag), x.Date, x.Description, p.Name(x.Owner), -x.Amount })), moneyCols: [5]);
        Sheet(wb, "Months", ["Month", "Income", "Spending", "Saved", "Moved to savings"],
            r.Months.Select(m => new object?[] { Fmt.Month(year, m.Month), m.In, m.Out, m.Net, m.ToSavings }), moneyCols: [2, 3, 4, 5]);
        Sheet(wb, "Categories", ["Category", year.ToString(), (year - 1).ToString(), "Change"],
            r.Categories.Select(c => new object?[] { c.Name, c.ThisYear, c.LastYear, c.ThisYear - c.LastYear }), moneyCols: [2, 3, 4]);
        Sheet(wb, "Top merchants", ["Merchant", "Times", "Amount"], r.Merchants.Select(m => new object?[] { m.Name, m.Count, m.Amount }), moneyCols: [3]);
        Sheet(wb, "Bills & subscriptions", ["Name", "Times", "Amount"], r.Recurring.Select(m => new object?[] { m.Name, m.Count, m.Amount }), moneyCols: [3]);

        return Save(wb);
    }

    static void Sheet(XLWorkbook wb, string name, string[] headers, IEnumerable<object?[]> rows, int[]? moneyCols = null)
    {
        var ws = wb.Worksheets.Add(name.Length > 31 ? name[..31] : name);
        for (var c = 0; c < headers.Length; c++) ws.Cell(1, c + 1).Value = headers[c];
        var r = 2;
        foreach (var row in rows)
        {
            for (var c = 0; c < row.Length; c++)
            {
                var cell = ws.Cell(r, c + 1);
                cell.Value = row[c] switch
                {
                    null => Blank.Value,
                    DateOnly d => d.ToDateTime(TimeOnly.MinValue),
                    DateTime dt => dt,
                    decimal m => m,
                    int i => i,
                    long l => l,
                    bool b => b ? "Yes" : "No",
                    var o => o.ToString(),
                };
                if (row[c] is DateOnly or DateTime) cell.Style.DateFormat.Format = "yyyy-mm-dd";
            }
            r++;
        }
        foreach (var c in moneyCols ?? []) ws.Column(c).Style.NumberFormat.Format = MoneyFormat;
        var header = ws.Range(1, 1, 1, headers.Length);
        header.Style.Font.Bold = true;
        header.Style.Fill.BackgroundColor = XLColor.FromHtml("#E8EEF6");
        ws.SheetView.FreezeRows(1);
        if (r > 2) ws.Range(1, 1, r - 1, headers.Length).SetAutoFilter();
        ws.Columns().AdjustToContents(1, Math.Min(r, 200), 8, 60);
    }

    static byte[] Save(XLWorkbook wb)
    {
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }
}
