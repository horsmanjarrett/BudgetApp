using System.Text;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace BudgetApp.Tests;

/// <summary>Importing bank files into a test database through a mocked IDbContextFactory.</summary>
public class ImportServiceTests : IDisposable
{
    readonly TestDb _db = new();
    readonly ImportService _service;

    const string Csv = """
        "Account Type","Account Number","Transaction Date","Cheque Number","Description 1","Description 2","CAD$","USD$"
        Chequing,01234-5012345,10/15/2026,,"Payroll Deposit","LAKEVIEW MANUFACTURING",2310.00,
        Chequing,01234-5012345,10/14/2026,,"Pre-authorized Debit","ENBRIDGE GAS",-48.17,
        Chequing,01234-5012345,10/14/2026,,"Interac purchase","TIM HORTONS #22",-2.10,
        Chequing,01234-5012345,10/14/2026,,"Interac purchase","TIM HORTONS #22",-2.10,
        """;

    public ImportServiceTests() => _service = new ImportService(_db.Factory.Object);

    public void Dispose() => _db.Dispose();

    static (string, byte[]) File(string name, string text) => (name, Encoding.UTF8.GetBytes(text));

    [Fact]
    public async Task Imports_a_statement_creates_its_account_and_keeps_identical_purchases()
    {
        var result = await _service.ImportAsync([File("oct.csv", Csv)], "Imported");

        Assert.Equal((4, 0), (result.Added, result.Duplicates));
        Assert.Empty(result.Errors);
        await using var db = _db.New();
        Assert.Equal("Chequing ••2345", (await db.Accounts.SingleAsync()).Name);
        Assert.Equal(2, await db.Transactions.CountAsync(t => t.Amount == -2.10m));
    }

    [Fact]
    public async Task Importing_the_same_file_again_adds_nothing()
    {
        await _service.ImportAsync([File("oct.csv", Csv)], "Imported");
        var again = await _service.ImportAsync([File("oct-again.csv", Csv)], "Imported");

        Assert.Equal((0, 4), (again.Added, again.Duplicates));
        await using var db = _db.New();
        Assert.Equal(4, await db.Transactions.CountAsync());
    }

    [Fact]
    public async Task Keyword_rules_categorize_new_merchants()
    {
        var utilities = _db.Category("Utilities");
        _db.Add(new CategoryRule { Pattern = "ENBRIDGE", CategoryId = utilities.Id });

        await _service.ImportAsync([File("oct.csv", Csv)], "Imported");

        await using var db = _db.New();
        var gas = await db.Transactions.SingleAsync(t => t.Amount == -48.17m);
        Assert.Equal((utilities.Id, CategorySource.Rule), (gas.CategoryId, gas.CategorySource));
    }

    [Fact]
    public async Task A_file_with_no_transactions_is_reported_and_the_rest_still_import()
    {
        var result = await _service.ImportAsync([File("notes.txt", "hello"), File("oct.csv", Csv)], "Imported");

        Assert.Equal(4, result.Added);
        Assert.Contains(result.Errors, e => e.StartsWith("notes.txt"));
    }

    [Fact]
    public async Task Uses_one_database_context_per_import()
    {
        await _service.ImportAsync([File("oct.csv", Csv)], "Imported");
        _db.Factory.Verify(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>()), Times.Once);
    }
}
