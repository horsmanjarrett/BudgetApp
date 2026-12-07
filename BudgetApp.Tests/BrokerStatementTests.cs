namespace BudgetApp.Tests;

/// <summary>RBC Direct Investing monthly statements (PDF), as the text lines the PDF reader produces. Names and numbers are made up.</summary>
public class BrokerStatementTests
{
    static readonly string[] Page1 =
    [
        "Order Execution Only NOV. 30",
        "Cdn. Dollar Statement 2010",
        "Page 1 of 4",
        "Your Account Number: 123-45678-9-0",
        "Date of Last Statement: OCT. 29, 2010",
        "Asset Summary",
        "Total on NOV. 30 $10,000.00-",
    ];

    static readonly string[] Page2 =
    [
        "Order Execution Only NOV. 30",
        "Account Activity",
        "DATE ACTIVITY DESCRIPTION QUANTITY PRICE DEBIT CREDIT",
        "\\RATE",
        "Opening Balance (OCT. 29, 2010) $12,000.00",
        // The PDF letter-spaces numbers, so they can come out in pieces.
        "NOV. 02 SOLD MAPLE GROWTH 1,000 - 3 . 02 3,013.05",
        "INDEX ETF",
        "UNIT CL A NO PAR",
        "WE ACTED AS PRINCIPAL",
        "CA",
        "NOV.04 WIRE TFR TRANSFER FUNDS TO RBC 450.00",
        "NOV. 09 BOUGHT MAPLE GROWTH 500 2.93 1,467.17",
        "INDEX ETF",
        "WITH DUE-BILL SPLIT",
        "NOV. 09 BOUGHT NORTHERN BANK COMMON 20 50.00 1,009.95",
    ];

    [Fact]
    public void Reads_the_buys_and_sells_from_account_activity()
    {
        var f = BrokerStatementParser.ParseLines([.. Page1, .. Page2]);

        Assert.Equal(
            [
                // 1,000 × $3.02 = $3,020 less the $3,013.05 credited: $6.95 commission.
                new ParsedTrade(new(2010, 11, 2), "", TradeSide.Sell, 1000, 3.02m, 6.95m, "CAD", "RBC DI ••7890", "MAPLE GROWTH INDEX ETF"),
                // 500 × $2.93 = $1,465 against $1,467.17 debited: the total matches the statement exactly.
                new ParsedTrade(new(2010, 11, 9), "", TradeSide.Buy, 500, 2.93m, 2.17m, "CAD", "RBC DI ••7890", "MAPLE GROWTH INDEX ETF"),
                new ParsedTrade(new(2010, 11, 9), "", TradeSide.Buy, 20, 50m, 9.95m, "CAD", "RBC DI ••7890", "NORTHERN BANK COMMON"),
            ],
            f.Trades);
        Assert.Equal(new Dictionary<string, int> { ["Wire Tfr"] = 1 }, f.Skipped);
    }

    [Fact]
    public void A_january_statement_after_a_december_one_is_the_next_year()
    {
        string[] lines = ["Order Execution Only", "Date of Last Statement: DEC. 31, 2010", "Account Activity", "JAN. 05 BOUGHT NORTHERN BANK COMMON 10 50.00 509.95"];
        Assert.Equal(new DateOnly(2011, 1, 5), Assert.Single(BrokerStatementParser.ParseLines(lines).Trades).Date);
    }

    [Fact]
    public void A_us_dollar_statement_is_in_usd()
    {
        string[] lines = ["Order Execution Only", "U.S. Dollar Statement", "Date of Last Statement: OCT. 29, 2010", "Account Activity", "NOV. 05 BOUGHT ACME CORP 10 50.00 509.95"];
        Assert.Equal("USD", Assert.Single(BrokerStatementParser.ParseLines(lines).Trades).Currency);
    }

    [Fact]
    public void Explains_a_pdf_that_is_not_a_broker_statement() =>
        Assert.Throws<FormatException>(() => BrokerStatementParser.ParseLines(["RBC Royal Bank VISA", "STATEMENT FROM OCT 1 TO OCT 31, 2026"]));

    /// <summary>A made-up statement PDF with its words placed in columns like the real one, read through the PDF reader itself.</summary>
    public static byte[] SamplePdf()
    {
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var font = builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
        var page = builder.AddPage(UglyToad.PdfPig.Content.PageSize.Letter);
        double y = 740;
        void Row(params (double X, string Text)[] cells)
        {
            foreach (var (x, text) in cells) page.AddText(text, 9, new UglyToad.PdfPig.Core.PdfPoint(x, y), font);
            y -= 14;
        }
        Row((300, "Order Execution Only"), (500, "NOV. 30"));
        Row((300, "Cdn. Dollar Statement"), (500, "2010"));
        Row((300, "Your Account Number:"), (420, "123-45678-9-0"));
        Row((300, "Date of Last Statement:"), (420, "OCT. 29, 2010"));
        y -= 10;
        Row((40, "Account Activity"));
        Row((40, "DATE"), (90, "ACTIVITY"), (160, "DESCRIPTION"), (360, "QUANTITY"), (420, "PRICE"), (480, "DEBIT"), (540, "CREDIT"));
        Row((40, "NOV. 02"), (90, "SOLD"), (160, "MAPLE GROWTH"), (360, "1,000-"), (420, "3.02"), (540, "3,013.05"));
        Row((170, "INDEX ETF"));
        Row((170, "WE ACTED AS PRINCIPAL"));
        Row((40, "NOV. 04"), (90, "WIRE TFR"), (160, "TRANSFER FUNDS TO RBC"), (480, "450.00"));
        Row((40, "NOV. 09"), (90, "BOUGHT"), (160, "MAPLE GROWTH"), (360, "500"), (420, "2.93"), (480, "1,467.17"));
        Row((170, "INDEX ETF"));
        Row((40, "NOV. 09"), (90, "BOUGHT"), (160, "NORTHERN BANK COMMON"), (360, "20"), (420, "50.00"), (480, "1,009.95"));
        return builder.Build();
    }

    [Fact]
    public void Reads_a_statement_pdf_end_to_end()
    {
        var pdf = SamplePdf();
        if (Environment.GetEnvironmentVariable("BUDGET_SAMPLE_PDF") is { Length: > 0 } path) File.WriteAllBytes(path, pdf);

        Assert.True(TradeImport.LooksLikeTrades("statement.pdf", pdf));
        var f = TradeImport.Parse(pdf);
        Assert.Equal(["MAPLE GROWTH INDEX ETF", "MAPLE GROWTH INDEX ETF", "NORTHERN BANK COMMON"], f.Trades.Select(t => t.Description));
        Assert.Equal([6.95m, 2.17m, 9.95m], f.Trades.Select(t => t.Fees));
        Assert.Equal(1, f.Skipped["Wire Tfr"]);
    }
}
