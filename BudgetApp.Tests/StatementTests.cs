namespace BudgetApp.Tests;

public class StatementTests
{
    [Fact]
    public void Reads_an_RBC_csv_export_and_masks_account_numbers()
    {
        const string csv = """
            "Account Type","Account Number","Transaction Date","Cheque Number","Description 1","Description 2","CAD$","USD$"
            Chequing,01234-5012345,10/15/2026,,"Payroll Deposit","LAKEVIEW MANUFACTURING",2310.00,
            Chequing,01234-5012345,10/14/2026,,"Pre-authorized Debit","ENBRIDGE GAS",-48.17,
            Visa,4512010000004417,10/13/2026,,"AMAZON.CA",,,-25.99
            """;
        var rows = StatementParser.Parse(csv, "Imported");

        Assert.Equal(3, rows.Count);
        Assert.Equal(new ParsedTxn(new DateOnly(2026, 10, 15), "Payroll Deposit", "LAKEVIEW MANUFACTURING", 2310.00m, "CAD", "Chequing ••2345", null), rows[0]);
        Assert.Equal(-48.17m, rows[1].Amount);
        Assert.Equal(("USD", -25.99m, "VISA ••4417"), (rows[2].Currency, rows[2].Amount, rows[2].Account));
        Assert.DoesNotContain(rows, r => r.Account.Contains("5012345"));
    }

    [Fact]
    public void Splits_debit_and_credit_columns_into_signed_amounts()
    {
        const string csv = "Date,Description,Debit,Credit\n2026-01-05,COFFEE,4.50,\n2026-01-06,REFUND,,12.00\n";
        var rows = StatementParser.ParseCsv(csv, "Bank");
        Assert.Equal([-4.50m, 12.00m], rows.Select(r => r.Amount));
        Assert.All(rows, r => Assert.Equal("Bank", r.Account));
    }

    [Theory]
    [InlineData("$1,234.56", 1234.56)]
    [InlineData("(45.00)", -45.00)]
    [InlineData("-7.10", -7.10)]
    public void Parses_amounts(string text, decimal expected) => Assert.Equal(expected, StatementParser.ParseAmount(text));

    [Theory]
    [InlineData("2026-03-09", 2026, 3, 9)]
    [InlineData("20260309120000", 2026, 3, 9)]
    [InlineData("3/9/2026", 2026, 3, 9)]
    public void Parses_dates(string text, int y, int m, int d) => Assert.Equal(new DateOnly(y, m, d), StatementParser.ParseDate(text));

    [Fact]
    public void Reads_a_VISA_statement_including_a_year_change()
    {
        string[] lines =
        [
            "RBC Cash Back Mastercard Visa 4512 01** **** 4417",
            "STATEMENT FROM DEC 12, 2025 TO JAN 11, 2026",
            "DEC 20 DEC 22 WESTJET AIR 8382342 74064494144000000000000 $1,142.36",
            "JAN 03 JAN 04 TIM HORTONS #2214 $5.43",
            "JAN 05 JAN 05 PAYMENT - THANK YOU / PAIEMENT - MERCI -$900.00",
            "NEW BALANCE $1,247.79",
        ];
        var s = VisaStatementParser.ParseLines(lines, "Card");

        Assert.Equal((new DateOnly(2025, 12, 12), new DateOnly(2026, 1, 11)), (s.From, s.To));
        Assert.Equal("VISA ••4417", s.Account);
        Assert.Equal(1247.79m, s.NewBalance);
        Assert.Equal(3, s.Rows.Count);
        // December purchase belongs to 2025; purchases are money out, payments money in.
        Assert.Equal((new DateOnly(2025, 12, 20), -1142.36m), (s.Rows[0].Date, s.Rows[0].Amount));
        Assert.Equal("WESTJET AIR 8382342", s.Rows[0].Desc1);
        Assert.Equal(900.00m, s.Rows[2].Amount);
    }

    [Fact]
    public void Rejects_a_PDF_that_is_not_a_VISA_statement() =>
        Assert.Throws<FormatException>(() => VisaStatementParser.ParseLines(["Some other document"], "Card"));
}
