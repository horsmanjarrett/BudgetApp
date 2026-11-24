using System.Globalization;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;

namespace BudgetApp.Services;

/// <summary>What one VISA statement says: its transactions and the balance owing at the end of the period.</summary>
public record VisaStatement(string Account, DateOnly From, DateOnly To, List<ParsedTxn> Rows, decimal? NewBalance);

/// <summary>
/// Reads RBC VISA statements saved as PDF (Online Banking → Statements). Handles both the current layout
/// ("JUN 10  JUN 11  TIM HORTONS #22 …  $5.43": transaction date, posting date) and the older one ("10-Jul  ABC Purchase  $450.00").
/// Amounts on a card statement are what you owe, so purchases become negative (money out) and payments positive.
/// </summary>
public static class VisaStatementParser
{
    static readonly Regex Period = new(@"STATEMENT FROM ([A-Z]+)\.? (\d{1,2})(?:,? (\d{4}))? TO ([A-Z]+)\.? (\d{1,2}),? (\d{4})", RegexOptions.IgnoreCase);
    static readonly Regex Card = new(@"(?:[X*\d]{4}[ -]?){3}(\d{4})\b", RegexOptions.IgnoreCase);
    const string Amount = @"(?<amt>\(?-?\$?-?[\d,]+\.\d{2}\)?)";
    static readonly Regex TwoDates = new(@"^(?<t>[A-Z]{3})\.? (?<td>\d{1,2}) [A-Z]{3}\.? \d{1,2} (?<desc>.+?) " + Amount + "$", RegexOptions.IgnoreCase);
    static readonly Regex DayMonth = new(@"^(?<td>\d{1,2})-(?<t>[A-Z]{3}) (?<desc>.+?) " + Amount + "$", RegexOptions.IgnoreCase);
    static readonly Regex NewBalance = new(@"^NEW BALANCE " + Amount, RegexOptions.IgnoreCase);
    /// <summary>Long reference numbers RBC prints after the merchant, e.g. 74064494144000000000000.</summary>
    static readonly Regex Reference = new(@"\s*\b\d{12,}\b");

    public static bool IsPdf(byte[] data) => data.Length > 4 && data[0] == '%' && data[1] == 'P' && data[2] == 'D' && data[3] == 'F';

    public static VisaStatement Parse(byte[] pdf, string fallbackAccount) => ParseLines(Lines(pdf), fallbackAccount);

    /// <summary>The statement's text, line by line, leaving out the "Important information" column on the right.</summary>
    public static List<string> Lines(byte[] pdf)
    {
        var lines = new List<string>();
        using var doc = PdfDocument.Open(pdf);
        foreach (var page in doc.GetPages())
        {
            var words = page.GetWords().ToList();
            // The transactions table ends at its AMOUNT column; anything well right of it is the sidebar.
            var cutoff = words.FirstOrDefault(w => w.Text.StartsWith("AMOUNT", StringComparison.OrdinalIgnoreCase))?.BoundingBox.Right + 25;
            var kept = words.Where(w => cutoff is null || w.BoundingBox.Left < cutoff).OrderByDescending(w => w.BoundingBox.Bottom).ToList();

            // Words whose baselines are within a few points belong to the same line.
            var current = new List<UglyToad.PdfPig.Content.Word>();
            foreach (var w in kept)
            {
                if (current.Count > 0 && Math.Abs(current[0].BoundingBox.Bottom - w.BoundingBox.Bottom) > 3)
                {
                    lines.Add(Join(current));
                    current.Clear();
                }
                current.Add(w);
            }
            if (current.Count > 0) lines.Add(Join(current));
        }
        return lines;

        static string Join(List<UglyToad.PdfPig.Content.Word> words) => string.Join(' ', words.OrderBy(w => w.BoundingBox.Left).Select(w => w.Text));
    }

    public static VisaStatement ParseLines(IReadOnlyList<string> lines, string fallbackAccount)
    {
        var text = string.Join('\n', lines);
        if (Period.Match(text) is not { Success: true } p)
            throw new FormatException("This PDF doesn't look like an RBC VISA statement (no \"Statement from … to …\" line).");
        var to = new DateOnly(int.Parse(p.Groups[6].Value), MonthNumber(p.Groups[4].Value), int.Parse(p.Groups[5].Value));
        var fromYear = p.Groups[3].Success ? int.Parse(p.Groups[3].Value) : MonthNumber(p.Groups[1].Value) > to.Month ? to.Year - 1 : to.Year;
        var from = new DateOnly(fromYear, MonthNumber(p.Groups[1].Value), int.Parse(p.Groups[2].Value));
        var account = StatementParser.MaskAccount("Visa", Card.Match(text) is { Success: true } c ? c.Groups[1].Value : "", fallbackAccount);

        var rows = new List<ParsedTxn>();
        decimal? newBalance = null;
        // Reference numbers can sit anywhere on the line (even after the amount), so drop them first.
        foreach (var line in lines.Select(l => Regex.Replace(Reference.Replace(l, " "), @"\s+", " ").Trim()))
        {
            if (newBalance is null && NewBalance.Match(line) is { Success: true } nb) newBalance = StatementParser.ParseAmount(nb.Groups["amt"].Value);
            var m = TwoDates.Match(line);
            if (!m.Success) m = DayMonth.Match(line);
            if (!m.Success || StatementParser.ParseAmount(m.Groups["amt"].Value) is not { } amount) continue;

            var month = MonthNumber(m.Groups["t"].Value);
            if (month == 0) continue;
            // A December purchase on a statement that ends in January belongs to the year before.
            var year = month > to.Month && from.Year < to.Year ? from.Year : to.Year;
            var day = int.Parse(m.Groups["td"].Value);
            if (day > DateTime.DaysInMonth(year, month)) continue;
            var desc = m.Groups["desc"].Value.Trim();
            rows.Add(new ParsedTxn(new DateOnly(year, month, day), desc, "", -amount, "CAD", account, null));
        }
        return new VisaStatement(account, from, to, rows, newBalance);
    }

    static int MonthNumber(string name) =>
        name.Length >= 3 && DateTime.TryParseExact(name[..3], "MMM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.Month : 0;
}
