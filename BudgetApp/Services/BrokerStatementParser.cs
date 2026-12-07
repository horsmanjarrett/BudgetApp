using BudgetApp.Data;
using System.Globalization;
using System.Text.RegularExpressions;

namespace BudgetApp.Services;

/// <summary>
/// Reads the "Account Activity" section of an RBC Direct Investing monthly statement (PDF). Statements name each security
/// ("ROYAL BANK OF CANADA COMMON") rather than giving its symbol, so trades come back with an empty symbol and the security's
/// name as the description; the import asks for the symbol once per name and remembers it.
/// </summary>
public static class BrokerStatementParser
{
    static readonly string Months = "JAN|FEB|MAR|APR|MAY|JUN|JUL|AUG|SEP|OCT|NOV|DEC";
    static readonly Regex Dated = new($@"^(?<mon>{Months})[A-Z]*\.?\s*(?<day>\d{{1,2}})\b\s*(?<rest>.*)$", RegexOptions.IgnoreCase);
    static readonly Regex Trade = new(@"^(?<act>BOUGHT|SOLD|BUY|SELL)\s+(?<desc>.*?)\s+(?<qty>\d[\d,]*(?:\.\d+)?-?)\s+(?<price>\d[\d,]*\.\d+)\s+(?<amt>\d[\d,]*\.\d{2})-?$", RegexOptions.IgnoreCase);
    static readonly Regex LastStatement = new(@"DATE OF LAST STATEMENT:?\s*(?<mon>[A-Z]{3})[A-Z]*\.?\s*(?<day>\d{1,2}),?\s*(?<year>\d{4})", RegexOptions.IgnoreCase);
    static readonly Regex AccountNumber = new(@"ACCOUNT NUMBER:?\s*(?<num>[\d\-]{6,})", RegexOptions.IgnoreCase);
    // Lines under a security's name that describe the order, not the security.
    static readonly Regex NotName = new(@"^(UNIT\b|WE ACTED|AS AGENT|WITH\b|PART OF|AVG|AVERAGE|NO PAR|CL [A-Z]\b|COMMISSION|SETTLE|RECORD|EX-|[A-Z]{1,2}$)", RegexOptions.IgnoreCase);

    /// <summary>True when the PDF's text is an RBC Direct Investing (order-execution-only) statement with account activity.</summary>
    public static bool LooksLike(IReadOnlyList<string> lines)
    {
        var text = string.Join('\n', lines);
        return text.Contains("ACCOUNT ACTIVITY", StringComparison.OrdinalIgnoreCase)
            && (text.Contains("ORDER EXECUTION ONLY", StringComparison.OrdinalIgnoreCase) || text.Contains("DIRECT INVESTING", StringComparison.OrdinalIgnoreCase));
    }

    public static TradeFile Parse(byte[] pdf) => ParseLines(VisaStatementParser.Lines(pdf));

    public static TradeFile ParseLines(IReadOnlyList<string> raw)
    {
        if (!LooksLike(raw))
            throw new FormatException("This PDF doesn't look like an RBC Direct Investing statement (no \"Account Activity\" section).");
        var lines = raw.Select(Tidy).ToList();
        var text = string.Join('\n', lines);

        var currency = Regex.IsMatch(text, @"U\.?\s?S\.?\s+DOLLAR STATEMENT", RegexOptions.IgnoreCase) ? "USD" : "CAD";
        var account = AccountNumber.Match(text) is { Success: true } a && new string(a.Groups["num"].Value.Where(char.IsDigit).ToArray()) is { Length: >= 4 } digits
            ? $"RBC DI ••{digits[^4..]}" : "RBC Direct Investing";
        var year = YearOf(text);

        var trades = new List<ParsedTrade>();
        var skipped = new Dictionary<string, int>();
        for (var i = 0; i < lines.Count; i++)
        {
            if (Dated.Match(lines[i]) is not { Success: true } d) continue;
            var rest = d.Groups["rest"].Value.Trim();
            if (rest.Length == 0 || Regex.IsMatch(rest, @"^\d{4}\b")) continue; // a date on its own, or a heading like "NOV. 30 2010"
            if (Trade.Match(rest) is not { Success: true } t)
            {
                var kind = ActivityName(rest);
                if (kind is not null) skipped[kind] = skipped.GetValueOrDefault(kind) + 1;
                continue;
            }

            var month = DateTime.ParseExact(d.Groups["mon"].Value[..3], "MMM", CultureInfo.InvariantCulture).Month;
            var day = int.Parse(d.Groups["day"].Value);
            // The activity is from the month(s) after the last statement; a January trade after a December statement is the next year.
            var y = year.Month is { } lastMonth && month < lastMonth ? year.Year + 1 : year.Year;
            if (day > DateTime.DaysInMonth(y, month)) continue;

            // The name can run onto the next line or two ("HORIZONS BETAPRO NYMEX" / "NATURAL GAS BULL PLUS ETF").
            var name = t.Groups["desc"].Value.Trim();
            for (var j = i + 1; j < lines.Count && j <= i + 2; j++)
            {
                var next = lines[j].Trim();
                if (next.Length == 0 || Dated.IsMatch(next) || NotName.IsMatch(next) || Regex.IsMatch(next, @"\d")) break;
                name += " " + next;
            }
            name = Regex.Replace(name, @"\s+", " ").ToUpperInvariant();
            if (name.Length > 100) name = name[..100];

            var side = t.Groups["act"].Value.ToUpperInvariant() is "BOUGHT" or "BUY" ? TradeSide.Buy : TradeSide.Sell;
            var qty = Math.Abs(StatementParser.ParseAmount(t.Groups["qty"].Value.TrimEnd('-')) ?? 0);
            var price = StatementParser.ParseAmount(t.Groups["price"].Value) ?? 0;
            var total = StatementParser.ParseAmount(t.Groups["amt"].Value) ?? 0;
            if (qty <= 0 || price <= 0) { skipped["No price"] = skipped.GetValueOrDefault("No price") + 1; continue; }
            trades.Add(new ParsedTrade(new DateOnly(y, month, day), "", side, qty, price, TradeImport.FeesFromValue(side, qty, price, total), currency, account, name));
        }
        return new TradeFile(trades, skipped);
    }

    /// <summary>
    /// Undoes the PDF's letter-spacing in numbers ("56 , 467 . 05" → "56,467.05", "18,700 -" → "18,700-") and squeezes spaces.
    /// </summary>
    static string Tidy(string line)
    {
        var s = Regex.Replace(line, @"(?<=\d)\s*([,.])\s*(?=\d)", "$1");
        s = Regex.Replace(s, @"(?<=\d)\s+-(?=\s|$)", "-");
        s = Regex.Replace(s, @"(?<=\b[A-Z]{3})\s+\.", ".");
        return Regex.Replace(s, @"\s+", " ").Trim();
    }

    /// <summary>The year the activity is in: from "Date of Last Statement", or else the first year printed on the statement.</summary>
    static (int Year, int? Month) YearOf(string text)
    {
        if (LastStatement.Match(text) is { Success: true } m)
            return (int.Parse(m.Groups["year"].Value), DateTime.ParseExact(m.Groups["mon"].Value[..3], "MMM", CultureInfo.InvariantCulture).Month);
        if (Regex.Match(text, @"\b(19[89]\d|20\d\d)\b") is { Success: true } y) return (int.Parse(y.Value), null);
        throw new FormatException("Couldn't find the statement's year.");
    }

    /// <summary>What a non-trade line is, for the "skipped" count: "Wire Tfr", "Dividend"…; null for balances and headings.</summary>
    static string? ActivityName(string rest)
    {
        if (Regex.IsMatch(rest, @"^(OPENING|CLOSING) BALANCE", RegexOptions.IgnoreCase)) return null;
        var m = Regex.Match(rest, @"^(WIRE TFR|[A-Z][A-Z\-]+)", RegexOptions.IgnoreCase);
        return m.Success ? CultureInfo.GetCultureInfo("en-CA").TextInfo.ToTitleCase(m.Value.ToLowerInvariant()) : null;
    }
}
