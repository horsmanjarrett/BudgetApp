using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using BudgetApp.Data;
using ClosedXML.Excel;

namespace BudgetApp.Services;

/// <summary>A buy or sell read from a broker's export.</summary>
public record ParsedTrade(DateOnly Date, string Symbol, TradeSide Side, decimal Quantity, decimal Price, decimal Fees, string Currency, string? Account, string Description);

/// <summary>What a file held: the trades, and the rows that weren't buys or sells (dividends, deposits…) by kind.</summary>
public record TradeFile(List<ParsedTrade> Trades, Dictionary<string, int> Skipped);

/// <summary>
/// Reads trade history exported from a broker (RBC Direct Investing, Questrade, Wealthsimple and most others), as CSV or
/// Excel. Columns are found by their names, so the header can sit below a few title lines; only buys and sells are kept.
/// </summary>
public static class TradeImport
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static TradeFile Parse(byte[] data, bool yahooSymbols = true)
    {
        if (VisaStatementParser.IsPdf(data)) return BrokerStatementParser.Parse(data);
        var rows = IsXlsx(data) ? XlsxRows(data) : StatementParser.CsvRows(Encoding.UTF8.GetString(data).TrimStart('﻿'));
        return Parse(rows, yahooSymbols);
    }

    /// <summary>
    /// True for a broker's activity export (a symbol, a quantity and a buy/sell column), as opposed to a bank statement,
    /// so the Import page can send it to the trade importer.
    /// </summary>
    public static bool LooksLikeTrades(string fileName, byte[] data)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        if (ext is not (".csv" or ".xlsx" or ".pdf")) return false;
        try
        {
            if (VisaStatementParser.IsPdf(data)) return BrokerStatementParser.LooksLike(VisaStatementParser.Lines(data));
            var rows = IsXlsx(data) ? XlsxRows(data) : StatementParser.CsvRows(Encoding.UTF8.GetString(data).TrimStart('﻿'));
            return rows.Take(40).Any(r => Columns.Find(r) is { Date: >= 0, Symbol: >= 0, Quantity: >= 0, Actions.Length: > 0 });
        }
        catch (Exception) { return false; }
    }

    public static TradeFile Parse(List<List<string>> rows, bool yahooSymbols = true)
    {
        var headerAt = rows.FindIndex(r => Columns.Find(r) is { Date: >= 0 } c && (c.Symbol >= 0 || c.Description >= 0) && (c.Quantity >= 0 || c.Description >= 0));
        if (headerAt < 0)
            throw new FormatException("Couldn't find the trade columns (a date, a symbol and a quantity). Export your account's activity or transaction history as CSV or Excel.");
        var c = Columns.Find(rows[headerAt])!;
        // Title lines above the columns (e.g. RBC Direct Investing's "Account: TFSA 12345678" on line 3) name the account
        // for rows that don't say.
        var fileAccount = rows.Take(headerAt).Select(AccountLine).FirstOrDefault(a => a is not null);

        var trades = new List<ParsedTrade>();
        var skipped = new Dictionary<string, int>();
        foreach (var r in rows.Skip(headerAt + 1))
        {
            string Col(int i) => i >= 0 && i < r.Count ? r[i].Trim() : "";
            if (ParseDate(Col(c.Date)) is not { } date) continue;
            // Brokers put buy/sell in different places (Action, Activity, a sub-type or direction column): use the first that says.
            var actions = c.Actions.Select(Col).Where(a => a.Length > 0).ToList();
            var action = actions.FirstOrDefault(a => SideOf(a) is not null) ?? actions.FirstOrDefault() ?? "";
            var description = Col(c.Description);

            // Wealthsimple-style rows put it all in the description: "AAPL - Apple Inc.: Bought 2.5000 shares …".
            var described = Regex.Match(description, @"^(?<sym>[A-Z][A-Z0-9.\-]{0,9})\s*-.*?\b(?<side>Bought|Sold)\s+(?<qty>[\d,.]+)\s+shares?", RegexOptions.IgnoreCase);
            var side = SideOf(action) ?? SideOf(described.Success ? described.Groups["side"].Value : "");
            var quantity = Math.Abs(StatementParser.ParseAmount(Col(c.Quantity)) ?? (described.Success ? StatementParser.ParseAmount(described.Groups["qty"].Value) ?? 0 : 0));
            var gross = StatementParser.ParseAmount(Col(c.Gross));
            var net = StatementParser.ParseAmount(Col(c.Net));
            if (side is null && c.Actions.Length == 0)
            {
                // No action column: a negative quantity (or money going out) means a buy or sell by sign.
                var q = StatementParser.ParseAmount(Col(c.Quantity));
                side = q < 0 ? TradeSide.Sell : q > 0 ? (net > 0 ? TradeSide.Sell : TradeSide.Buy) : null;
            }
            var symbol = Col(c.Symbol).ToUpperInvariant();
            if (symbol.Length == 0 && described.Success) symbol = described.Groups["sym"].Value.ToUpperInvariant();

            if (side is null || quantity <= 0 || symbol.Length == 0)
            {
                var kind = action.Length > 0 ? Tidy(action) : "Other activity";
                skipped[kind] = skipped.GetValueOrDefault(kind) + 1;
                continue;
            }

            var currency = Currency(Col(c.Currency));
            var price = Math.Abs(StatementParser.ParseAmount(Col(c.Price)) ?? 0);
            var fees = Math.Abs(StatementParser.ParseAmount(Col(c.Commission)) ?? (gross is { } g && net is { } n ? Math.Abs(Math.Abs(n) - Math.Abs(g))
                : net is { } v && price > 0 ? FeesFromValue(side.Value, quantity, price, v) : 0));
            if (price == 0 && (gross ?? net) is { } total)
                price = Math.Round((Math.Abs(total) - (gross is null ? (side == TradeSide.Buy ? fees : -fees) : 0)) / quantity, 4);
            if (price <= 0) { skipped["No price"] = skipped.GetValueOrDefault("No price") + 1; continue; }

            var name = Col(c.SymbolName);
            trades.Add(new ParsedTrade(date, yahooSymbols ? YahooSymbol(symbol, currency) : symbol, side.Value, quantity, price, fees, currency,
                Col(c.Account) is { Length: > 0 } a ? Account(a) : fileAccount, name.Length > 0 ? name : description.Length > 0 ? description : action));
        }
        return new TradeFile(trades, skipped);
    }

    /// <summary>
    /// The commission hidden in a trade's total ("Value"): a buy costs shares × price plus commission, a sell brings in shares × price
    /// less commission. Anything that doesn't look like a commission (e.g. a total converted to another currency) counts as none.
    /// </summary>
    public static decimal FeesFromValue(TradeSide side, decimal quantity, decimal price, decimal value)
    {
        var shares = quantity * price;
        var fees = Math.Round(side == TradeSide.Buy ? Math.Abs(value) - shares : shares - Math.Abs(value), 2);
        return fees >= 0.01m && fees <= Math.Max(50, shares * 0.02m) ? fees : 0;
    }

    /// <summary>The account named on a title line above the columns, like "Account: TFSA 12345678" or "Account,RRSP - 87654321".</summary>
    static string? AccountLine(List<string> row)
    {
        var cells = row.Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
        var at = cells.FindIndex(x => x.StartsWith("account", StringComparison.OrdinalIgnoreCase));
        if (at < 0) return null;
        var text = Regex.Replace(cells[at], @"^account\s*(name|number|no\.?|#)?\s*[:\-]?\s*", "", RegexOptions.IgnoreCase);
        if (text.Length == 0 && at + 1 < cells.Count) text = cells[at + 1];
        if (text.Length == 0) return null;
        // Keep the account type readable and only the last 4 digits of the number: "TFSA 12345678" → "TFSA ••5678".
        text = Regex.Replace(text, @"\d{5,}", m => $"••{m.Value[^4..]}");
        text = Regex.Replace(text, @"\s*[-–]\s*(?=••)", " ").Trim();
        return text.Length > 50 ? text[..50] : text;
    }

    /// <summary>Buys and sells only; dividend reinvestments (DRIP) are buys.</summary>
    static TradeSide? SideOf(string action)
    {
        var a = action.ToLowerInvariant();
        if (Regex.IsMatch(a, @"\b(sell|sold|sale|redemption|redeemed)\b")) return TradeSide.Sell;
        if (Regex.IsMatch(a, @"\b(buy|bought|purchase|purchased|reinvest\w*|drip)\b")) return TradeSide.Buy;
        return null;
    }

    /// <summary>
    /// Yahoo's symbol for a holding, so prices refresh: Canadian listings end in .TO ("RY" → "RY.TO", "BAM.A" → "BAM-A.TO");
    /// US symbols stay as they are.
    /// </summary>
    public static string YahooSymbol(string symbol, string currency)
    {
        var s = symbol.Trim().ToUpperInvariant();
        if (currency != "CAD" || Regex.IsMatch(s, @"\.(TO|V|NE|CN)$")) return s;
        if (Regex.Match(s, @"^([A-Z0-9]+)\.([A-Z]{1,2})$") is { Success: true } m && m.Groups[2].Value is not ("TO" or "V")) return $"{m.Groups[1].Value}-{m.Groups[2].Value}.TO";
        return Regex.IsMatch(s, @"^[A-Z0-9\-]{1,8}$") ? s + ".TO" : s;
    }

    /// <summary>The trades that aren't recorded yet: same date, symbol, side, shares and price count as the same trade.</summary>
    public static List<ParsedTrade> NewOnly(IEnumerable<ParsedTrade> parsed, IEnumerable<StockTrade> existing)
    {
        static (DateOnly, string, TradeSide, decimal, decimal) Key(DateOnly d, string s, TradeSide side, decimal q, decimal p) =>
            (d, s.ToUpperInvariant(), side, Math.Round(q, 4), Math.Round(p, 4));
        var have = existing.GroupBy(t => Key(t.TradeDate, t.Symbol, t.Side, t.Quantity, t.Price)).ToDictionary(g => g.Key, g => g.Count());
        var fresh = new List<ParsedTrade>();
        foreach (var t in parsed)
        {
            var k = Key(t.Date, t.Symbol, t.Side, t.Quantity, t.Price);
            if (have.GetValueOrDefault(k) > 0) have[k]--; // already recorded (two identical buys in a day both count)
            else fresh.Add(t);
        }
        return fresh;
    }

    sealed record Columns(int Date, int[] Actions, int Symbol, int SymbolName, int Description, int Quantity, int Price, int Commission, int Gross, int Net, int Currency, int Account)
    {
        public static Columns? Find(List<string> header)
        {
            var h = header.Select(x => x.Trim().ToLowerInvariant().Replace('_', ' ')).ToList();
            if (h.Count < 3) return null;
            int Find(Func<string, bool> match) => h.FindIndex(x => x.Length > 0 && match(x));
            int First(params Func<string, bool>[] tries) => tries.Select(Find).FirstOrDefault(i => i >= 0, -1);

            var date = First(x => x.Contains("trade date") || x.Contains("transaction date"), x => x.Contains("date") && !x.Contains("settle"));
            return new Columns(
                date,
                h.Select((x, i) => (x, i)).Where(c => c.x is "action" or "activity" or "side" or "direction" or "transaction" or "transaction type" or "type"
                        || ((c.x.Contains("action") || c.x.Contains("activity") || c.x.Contains("sub type")) && !c.x.Contains("date")))
                    .Select(c => c.i).ToArray(),
                First(x => x is "symbol" or "ticker" or "security symbol", x => x.Contains("symbol") && !x.Contains("description")),
                First(x => x is "symbol description" or "security name" or "security description" or "name"),
                First(x => x.Contains("description") && !x.Contains("symbol"), x => x.Contains("description")),
                First(x => x.Contains("quantity") || x is "shares" or "units" or "qty" or "no. of shares"),
                First(x => x.Contains("price") && !x.Contains("total")),
                First(x => x.Contains("commission") || x.Contains("fee")),
                First(x => x.Contains("gross")),
                First(x => x.Contains("net amount") || x.Contains("net cash"), x => x is "amount" or "value" or "total" or "net" || x.Contains("total amount") || x.StartsWith("amount")),
                First(x => x.Contains("currency")),
                First(x => x.Contains("account type"), x => x.Contains("account")));
        }
    }

    static DateOnly? ParseDate(string s) =>
        StatementParser.ParseDate(s) ?? (DateTime.TryParse(s, CultureInfo.GetCultureInfo("en-CA"), DateTimeStyles.AllowWhiteSpaces, out var d) ? DateOnly.FromDateTime(d) : null);

    static string Currency(string s) => s.ToUpperInvariant() switch
    {
        var x when x.Contains("US") => "USD",
        _ => "CAD",
    };

    /// <summary>Account types stay readable ("TFSA"); long account numbers keep only their last 4 digits.</summary>
    static string Account(string a)
    {
        var digits = new string(a.Where(char.IsDigit).ToArray());
        var tidy = digits.Length >= 5 && digits.Length == a.Count(ch => !char.IsWhiteSpace(ch) && ch != '-') ? $"••{digits[^4..]}" : AccountRoles.TidyName(a);
        return tidy.Length > 50 ? tidy[..50] : tidy;
    }

    static string Tidy(string action) => CultureInfo.GetCultureInfo("en-CA").TextInfo.ToTitleCase(action.Trim().ToLowerInvariant());

    static bool IsXlsx(byte[] d) => d.Length > 4 && d[0] == 'P' && d[1] == 'K' && d[2] == 3 && d[3] == 4;

    /// <summary>The first sheet as text cells (dates as yyyy-MM-dd, numbers without formatting).</summary>
    static List<List<string>> XlsxRows(byte[] data)
    {
        using var wb = new XLWorkbook(new MemoryStream(data));
        var ws = wb.Worksheets.First();
        var used = ws.RangeUsed();
        if (used is null) return [];
        return used.Rows().Select(r => r.Cells().Select(cell => cell.Value switch
        {
            { IsDateTime: true } v => v.GetDateTime().ToString("yyyy-MM-dd", Inv),
            { IsNumber: true } v => v.GetNumber().ToString(Inv),
            var v => v.ToString(Inv),
        }).ToList()).Where(r => r.Any(x => x.Trim().Length > 0)).ToList();
    }
}
