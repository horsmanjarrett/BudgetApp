using System.Text;

namespace BudgetApp.Tests;

public class TradeImportTests
{
    static TradeFile Csv(string text, bool yahoo = true) => TradeImport.Parse(Encoding.UTF8.GetBytes(text), yahoo);

    [Fact]
    public void Reads_a_Questrade_activity_export()
    {
        var f = Csv("""
            Transaction Date,Settlement Date,Action,Symbol,Description,Quantity,Price,Gross Amount,Commission,Net Amount,Currency,Account #,Activity Type,Account Type
            2026-03-02 12:00:00 AM,2026-03-04 12:00:00 AM,Buy,XEQT,ISHARES CORE EQUITY ETF,40,31.25,-1250.00,-4.95,-1254.95,CAD,51234567,Trades,Individual TFSA
            2026-03-15 12:00:00 AM,2026-03-15 12:00:00 AM,DIV,XEQT,DISTRIBUTION,0,0,0,0,12.40,CAD,51234567,Dividends,Individual TFSA
            2026-04-10 12:00:00 AM,2026-04-11 12:00:00 AM,Sell,AAPL,APPLE INC,-5,190.50,952.50,-4.95,947.55,USD,51234567,Trades,Individual TFSA
            """);
        Assert.Equal(2, f.Trades.Count);
        Assert.Equal(new ParsedTrade(new DateOnly(2026, 3, 2), "XEQT.TO", TradeSide.Buy, 40, 31.25m, 4.95m, "CAD", "Individual TFSA", "ISHARES CORE EQUITY ETF"), f.Trades[0]);
        Assert.Equal(("AAPL", TradeSide.Sell, 5m, 190.50m, "USD"), (f.Trades[1].Symbol, f.Trades[1].Side, f.Trades[1].Quantity, f.Trades[1].Price, f.Trades[1].Currency));
        Assert.Equal(1, f.Skipped["Div"]);
    }

    [Fact]
    public void Reads_an_RBC_Direct_Investing_export_with_title_lines_above_the_header()
    {
        var f = Csv("""
            "Activity Export as of Oct 26, 2026"
            "Account: 12345678 TFSA"

            "Date","Activity","Symbol","Symbol Description","Quantity","Price","Settlement Date","Account","Value","Currency","Description"
            "October 1, 2026","Buy","RY","ROYAL BANK OF CANADA","10","150.25","October 3, 2026","12345678","-1509.75","CAD","BOUGHT 10 RY"
            "October 5, 2026","Dividends","RY","ROYAL BANK OF CANADA","0","","October 5, 2026","12345678","14.80","CAD","DIV"
            "October 8, 2026","Sell","BAM.A","BROOKFIELD ASSET MGMT","-3","","October 10, 2026","12345678","180.00","CAD","SOLD 3 BAM.A"
            """);
        Assert.Equal(2, f.Trades.Count);
        Assert.Equal((new DateOnly(2026, 10, 1), "RY.TO", TradeSide.Buy, 10m, 150.25m, "••5678"),
            (f.Trades[0].Date, f.Trades[0].Symbol, f.Trades[0].Side, f.Trades[0].Quantity, f.Trades[0].Price, f.Trades[0].Account));
        // No price column value: worked out from the total.
        Assert.Equal(("BAM-A.TO", TradeSide.Sell, 3m, 60m), (f.Trades[1].Symbol, f.Trades[1].Side, f.Trades[1].Quantity, f.Trades[1].Price));
        Assert.Equal(1, f.Skipped["Dividends"]);
    }

    [Fact]
    public void Reads_a_Wealthsimple_activities_export()
    {
        var f = Csv("""
            transaction_date,settlement_date,account_id,account_type,activity_type,activity_sub_type,direction,symbol,name,currency,quantity,unit_price,commission,net_cash_amount
            2026-09-12,2026-09-13,WK123,TFSA,Trade,BUY,LONG,VFV,Vanguard S&P 500,CAD,2.5,140.10,0,-350.25
            2026-09-20,2026-09-20,WK123,TFSA,Dividend,,,VFV,Vanguard S&P 500,CAD,0,0,0,3.10
            """);
        var t = Assert.Single(f.Trades);
        Assert.Equal(("VFV.TO", TradeSide.Buy, 2.5m, 140.10m, "TFSA"), (t.Symbol, t.Side, t.Quantity, t.Price, t.Account));
        Assert.Equal(1, f.Skipped["Dividend"]);
    }

    [Fact]
    public void Reads_an_Excel_export_with_real_dates_and_numbers()
    {
        using var wb = new ClosedXML.Excel.XLWorkbook();
        var ws = wb.AddWorksheet("Activities");
        string[] header = ["Transaction Date", "Action", "Symbol", "Description", "Quantity", "Price", "Commission", "Currency", "Account Type"];
        for (var i = 0; i < header.Length; i++) ws.Cell(1, i + 1).Value = header[i];
        ws.Cell(2, 1).Value = new DateTime(2026, 6, 3);
        ws.Cell(2, 2).Value = "Buy";
        ws.Cell(2, 3).Value = "VFV";
        ws.Cell(2, 4).Value = "VANGUARD S&P 500";
        ws.Cell(2, 5).Value = 12;
        ws.Cell(2, 6).Value = 141.37;
        ws.Cell(2, 7).Value = -9.99;
        ws.Cell(2, 8).Value = "CAD";
        ws.Cell(2, 9).Value = "Individual RRSP";
        using var ms = new MemoryStream();
        wb.SaveAs(ms);

        var t = Assert.Single(TradeImport.Parse(ms.ToArray()).Trades);
        Assert.Equal((new DateOnly(2026, 6, 3), "VFV.TO", TradeSide.Buy, 12m, 141.37m, 9.99m, "Individual RRSP"),
            (t.Date, t.Symbol, t.Side, t.Quantity, t.Price, t.Fees, t.Account));
    }

    [Fact]
    public void Can_keep_symbols_exactly_as_the_broker_wrote_them()
    {
        var f = Csv("Date,Action,Symbol,Quantity,Price,Currency\n2026-01-05,Buy,RY,1,140,CAD\n", yahoo: false);
        Assert.Equal("RY", f.Trades[0].Symbol);
    }

    [Theory]
    [InlineData("RY", "CAD", "RY.TO")]
    [InlineData("BAM.A", "CAD", "BAM-A.TO")]
    [InlineData("XEQT.TO", "CAD", "XEQT.TO")]
    [InlineData("AAPL", "USD", "AAPL")]
    [InlineData("BRK.B", "USD", "BRK.B")]
    public void Converts_to_Yahoo_symbols(string symbol, string currency, string expected) =>
        Assert.Equal(expected, TradeImport.YahooSymbol(symbol, currency));

    [Fact]
    public void Skips_trades_already_recorded_but_keeps_genuine_repeats()
    {
        var day = new DateOnly(2026, 5, 1);
        ParsedTrade Buy(decimal price) => new(day, "RY.TO", TradeSide.Buy, 10, price, 0, "CAD", null, "");
        StockTrade[] existing = [new() { TradeDate = day, Symbol = "RY.TO", Side = TradeSide.Buy, Quantity = 10, Price = 150 }];
        var fresh = TradeImport.NewOnly([Buy(150), Buy(150), Buy(151)], existing);
        Assert.Equal([150m, 151m], fresh.Select(t => t.Price)); // one of the two identical buys was already there
    }

    [Fact]
    public void Explains_a_file_that_is_not_a_trade_export() =>
        Assert.Throws<FormatException>(() => Csv("Name,Email\nSam,sam@example.com\n"));

    // RBC Direct Investing's activity export: title lines 1–7 (export date, account, trades this month, number of activities),
    // the columns on line 9 and the activity from line 10.
    const string ActivityExport = """
        Activity Export as of Dec 7 2026 9:41 AM
        ,
        Account: TFSA 12345678
        ,
        Trades this month: 2
        ,
        Number of activities: 4
        ,
        Date,Activity,Symbol,Symbol Description,Quantity,Price,Settlement Date,Account,Value,Currency,Description
        2026-12-03,Sell,AAPL,APPLE INC,-5,200.00,2026-12-04,,990.05,USD,SOLD 5 AAPL
        2026-12-01,Buy,RY,ROYAL BANK OF CANADA,10,150.25,2026-12-02,,-1512.45,CAD,BOUGHT 10 RY
        2026-11-28,Dividends,RY,ROYAL BANK OF CANADA,,,2026-11-28,,15.20,CAD,CASH DIV ON 10 SHS
        2026-11-20,Deposits,,,,,2026-11-20,,500.00,CAD,CONTRIBUTION
        """;

    [Fact]
    public void Reads_an_rbc_direct_investing_activity_export()
    {
        var f = Csv(ActivityExport);
        Assert.Equal(
            [
                new ParsedTrade(new(2026, 12, 3), "AAPL", TradeSide.Sell, 5, 200, 9.95m, "USD", "TFSA ••5678", "APPLE INC"),
                new ParsedTrade(new(2026, 12, 1), "RY.TO", TradeSide.Buy, 10, 150.25m, 9.95m, "CAD", "TFSA ••5678", "ROYAL BANK OF CANADA"),
            ],
            f.Trades);
        Assert.Equal(new Dictionary<string, int> { ["Dividends"] = 1, ["Deposits"] = 1 }, f.Skipped);
    }

    [Fact]
    public void Tells_a_stock_activity_export_from_a_bank_statement()
    {
        Assert.True(TradeImport.LooksLikeTrades("activity.csv", Encoding.UTF8.GetBytes(ActivityExport)));
        Assert.False(TradeImport.LooksLikeTrades("chequing.csv", Encoding.UTF8.GetBytes(
            "Account Type,Account Number,Transaction Date,Cheque Number,Description 1,Description 2,CAD$,USD$\nChequing,123,1/5/2026,,COSTCO,,-50.00,\n")));
    }
}
