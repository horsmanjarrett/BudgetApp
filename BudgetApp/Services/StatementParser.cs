using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace BudgetApp.Services;

public record ParsedTxn(DateOnly Date, string Desc1, string Desc2, decimal Amount, string Currency, string Account, string? FitId);

/// <summary>Reads RBC CSV exports (and most other bank CSVs) plus OFX/QFX files.</summary>
public static class StatementParser
{
    public static List<ParsedTxn> Parse(string text, string fallbackAccount) =>
        Regex.IsMatch(text, "OFXHEADER|<OFX>", RegexOptions.IgnoreCase)
            ? ParseOfx(text, fallbackAccount)
            : ParseCsv(text, fallbackAccount);

    // RBC header: "Account Type","Account Number","Transaction Date","Cheque Number","Description 1","Description 2","CAD$","USD$"
    public static List<ParsedTxn> ParseCsv(string text, string fallbackAccount)
    {
        var rows = CsvRows(text.TrimStart('﻿'));
        if (rows.Count < 2) throw new FormatException("No data rows found.");

        var h = rows[0].Select(x => x.Trim().ToLowerInvariant()).ToList();
        int Find(params string[] keys) => h.FindIndex(c => keys.Any(c.Contains));
        int iDate = Find("date");
        var iDesc = h.Select((c, i) => Regex.IsMatch(c, "desc|payee|name|memo|details") ? i : -1).Where(i => i >= 0).ToList();
        int iAmt = h.FindIndex(c => c == "cad$" || c.Contains("amount"));
        int iUsd = h.IndexOf("usd$");
        int iDebit = Find("debit", "withdraw"), iCredit = Find("credit", "deposit");
        int iType = h.IndexOf("account type");
        int iAcct = h.IndexOf("account number");
        if (iAcct < 0 && iType < 0) iAcct = Find("account");
        if (iDate < 0 || (iAmt < 0 && iUsd < 0 && iDebit < 0 && iCredit < 0))
            throw new FormatException("Couldn't find date and amount columns.");

        string Col(List<string> r, int i) => i >= 0 && i < r.Count ? r[i].Trim() : "";
        var result = new List<ParsedTxn>();
        foreach (var r in rows.Skip(1))
        {
            if (ParseDate(Col(r, iDate)) is not { } date) continue;
            var descs = iDesc.Select(i => Col(r, i)).ToList();
            var desc1 = descs.FirstOrDefault(d => d.Length > 0) ?? "(no description)";
            var desc2 = string.Join(" ", descs.Where(d => d.Length > 0).Skip(1));

            decimal? amount; var currency = "CAD";
            if (ParseAmount(Col(r, iAmt)) is { } cad) amount = cad;
            else if (ParseAmount(Col(r, iUsd)) is { } usd) { amount = usd; currency = "USD"; }
            else
            {
                var credit = ParseAmount(Col(r, iCredit)); var debit = ParseAmount(Col(r, iDebit));
                amount = credit is null && debit is null ? null : Math.Abs(credit ?? 0) - Math.Abs(debit ?? 0);
            }
            if (amount is null) continue;

            var account = MaskAccount(Col(r, iType), Col(r, iAcct), fallbackAccount);
            result.Add(new ParsedTxn(date, desc1, desc2, Math.Round(amount.Value, 2), currency, account, null));
        }
        return result;
    }

    public static List<ParsedTxn> ParseOfx(string text, string fallbackAccount)
    {
        static string Tag(string s, string t)
        {
            var m = Regex.Match(s, "<" + t + @">([^<\r\n]*)", RegexOptions.IgnoreCase);
            return m.Success ? WebUtility.HtmlDecode(m.Groups[1].Value.Trim()) : "";
        }

        var segments = Regex.Split(text, "<(?:CC)?STMTRS>", RegexOptions.IgnoreCase);
        var result = new List<ParsedTxn>();
        foreach (var seg in segments.Length > 1 ? segments.Skip(1) : segments)
        {
            var type = Tag(seg, "ACCTTYPE");
            if (type == "") type = Regex.IsMatch(seg, "<CCACCTFROM>", RegexOptions.IgnoreCase) ? "Credit card" : "";
            var account = MaskAccount(type, Tag(seg, "ACCTID"), fallbackAccount);
            var currency = Tag(seg, "CURDEF") is { Length: 3 } c ? c : "CAD";

            foreach (var block in Regex.Split(seg, "<STMTTRN>", RegexOptions.IgnoreCase).Skip(1))
            {
                var body = Regex.Split(block, "</STMTTRN>", RegexOptions.IgnoreCase)[0];
                if (ParseDate(Tag(body, "DTPOSTED")) is not { } date || ParseAmount(Tag(body, "TRNAMT")) is not { } amount) continue;
                var name = Tag(body, "NAME"); var memo = Tag(body, "MEMO");
                result.Add(new ParsedTxn(date, name.Length > 0 ? name : memo, memo != name && name.Length > 0 ? memo : "",
                    Math.Round(amount, 2), currency, account, Tag(body, "FITID") is { Length: > 0 } fit ? fit : null));
            }
        }
        return result;
    }

    /// <summary>Closing balances (LEDGERBAL) from an OFX/QFX file, one per account. CSV exports don't include balances.</summary>
    public static List<(string Account, decimal Balance, DateOnly AsOf)> OfxBalances(string text, string fallbackAccount)
    {
        var result = new List<(string, decimal, DateOnly)>();
        if (!Regex.IsMatch(text, "OFXHEADER|<OFX>", RegexOptions.IgnoreCase)) return result;
        foreach (var seg in Regex.Split(text, "<(?:CC)?STMTRS>", RegexOptions.IgnoreCase).Skip(1))
        {
            var m = Regex.Match(seg, @"<LEDGERBAL>.*?<BALAMT>([^<\r\n]*).*?<DTASOF>([^<\r\n]*)", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (!m.Success || ParseAmount(m.Groups[1].Value) is not { } bal || ParseDate(m.Groups[2].Value) is not { } asOf) continue;
            var type = Regex.Match(seg, @"<ACCTTYPE>([^<\r\n]*)", RegexOptions.IgnoreCase).Groups[1].Value.Trim();
            if (type == "") type = Regex.IsMatch(seg, "<CCACCTFROM>", RegexOptions.IgnoreCase) ? "Credit card" : "";
            var id = Regex.Match(seg, @"<ACCTID>([^<\r\n]*)", RegexOptions.IgnoreCase).Groups[1].Value;
            result.Add((MaskAccount(type, id, fallbackAccount), Math.Round(bal, 2), asOf));
        }
        return result;
    }

    public static DateOnly? ParseDate(string s)
    {
        s = s.Trim();
        Match m;
        try
        {
            if ((m = Regex.Match(s, @"^(\d{4})[-/](\d{1,2})[-/](\d{1,2})")).Success) return D(m, 1, 2, 3);
            if ((m = Regex.Match(s, @"^(\d{4})(\d{2})(\d{2})")).Success) return D(m, 1, 2, 3);          // OFX 20240115120000
            if ((m = Regex.Match(s, @"^(\d{1,2})/(\d{1,2})/(\d{4})")).Success) return D(m, 3, 1, 2);    // RBC M/D/YYYY
        }
        catch (ArgumentOutOfRangeException) { }
        return null;

        static DateOnly D(Match m, int y, int mo, int d) =>
            new(int.Parse(m.Groups[y].Value), int.Parse(m.Groups[mo].Value), int.Parse(m.Groups[d].Value));
    }

    public static decimal? ParseAmount(string s)
    {
        s = s.Trim();
        if (s.Length == 0) return null;
        var negative = s.StartsWith('(') && s.EndsWith(')');
        var cleaned = Regex.Replace(s, @"[()$,\s]", "");
        if (!decimal.TryParse(cleaned, NumberStyles.Number, CultureInfo.InvariantCulture, out var v)) return null;
        return negative ? -v : v;
    }

    /// <summary>"Chequing", "01234-5012345" → "Chequing ••2345" so full account numbers are never stored.</summary>
    public static string MaskAccount(string type, string number, string fallback)
    {
        var digits = new string(number.Where(char.IsDigit).ToArray());
        type = AccountRoles.TidyName(CultureInfo.GetCultureInfo("en-CA").TextInfo.ToTitleCase(type.Trim().ToLowerInvariant()));
        if (digits.Length == 0) return type.Length > 0 ? type : fallback;
        return $"{(type.Length > 0 ? type : "Account")} ••{digits[^Math.Min(4, digits.Length)..]}";
    }

    /// <summary>Rows of a CSV file (quoted fields, "" escapes, CRLF or LF), blank rows dropped.</summary>
    public static List<List<string>> CsvRows(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>(); var f = new StringBuilder(); var q = false;
        for (int i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (q)
            {
                if (c == '"') { if (i + 1 < text.Length && text[i + 1] == '"') { f.Append('"'); i++; } else q = false; }
                else f.Append(c);
            }
            else if (c == '"') q = true;
            else if (c == ',') { row.Add(f.ToString()); f.Clear(); }
            else if (c is '\n' or '\r')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(f.ToString()); f.Clear(); rows.Add(row); row = [];
            }
            else f.Append(c);
        }
        if (f.Length > 0 || row.Count > 0) { row.Add(f.ToString()); rows.Add(row); }
        return rows.Where(r => r.Any(x => x.Trim().Length > 0)).ToList();
    }
}
