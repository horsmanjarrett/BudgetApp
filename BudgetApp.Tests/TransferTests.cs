using System.Text;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Tests;

/// <summary>
/// Transfers between your own accounts: importing one account's statement fills in the other side, and importing the
/// other account later replaces what was filled in rather than counting it twice. Also how imports find accounts.
/// </summary>
public class TransferTests : IDisposable
{
    readonly TestDb _db = new();
    readonly ImportService _import;
    readonly Account _savings, _visa;
    readonly int _transfersCat, _savingsCat, _cardCat;

    const string Header = "\"Account Type\",\"Account Number\",\"Transaction Date\",\"Cheque Number\",\"Description 1\",\"Description 2\",\"CAD$\",\"USD$\"\n";

    public TransferTests()
    {
        _import = new ImportService(_db.Factory.Object);
        _transfersCat = _db.Add(new Category { Name = "Transfers", Kind = CategoryKind.Transfer, Role = CategoryRole.Transfers }).Id;
        _savingsCat = _db.Add(new Category { Name = "Savings", Kind = CategoryKind.Transfer, Role = CategoryRole.Savings }).Id;
        _cardCat = _db.Add(new Category { Name = "Credit Card Payments", Kind = CategoryKind.Transfer, Role = CategoryRole.CardPayment }).Id;
        _savings = _db.Add(new Account { Name = "Savings ••5518", ImportName = "Savings ••5518", Role = AccountRole.Savings, CategoryId = _savingsCat });
        _visa = _db.Add(new Account { Name = "VISA ••4417", ImportName = "VISA ••4417", Role = AccountRole.CreditCard, CategoryId = _cardCat });
    }

    public void Dispose() => _db.Dispose();

    static (string, byte[]) Csv(params string[] rows) => ("file.csv", Encoding.UTF8.GetBytes(Header + string.Join("\n", rows)));

    static string Chequing(string date, string d1, string d2, decimal amount) => $"Chequing,01234-5012345,{date},,\"{d1}\",\"{d2}\",{amount:F2},";
    static string Savings(string date, string d1, string d2, decimal amount) => $"Savings,01234-5015518,{date},,\"{d1}\",\"{d2}\",{amount:F2},";
    static string Visa(string date, string d1, decimal amount) => $"Visa,4510123412344417,{date},,\"{d1}\",\"\",{amount:F2},";

    async Task<List<Transaction>> In(Account a)
    {
        await using var db = _db.New();
        return await db.Transactions.Where(t => t.AccountId == a.Id).OrderBy(t => t.Date).ToListAsync();
    }

    [Fact]
    public async Task Importing_chequing_fills_in_the_transfer_on_savings()
    {
        var result = await _import.ImportAsync([Csv(Chequing("11/14/2026", "Online Banking transfer", "WWW TRF DDA - 5518", -250))], "x");

        Assert.Equal(1, result.TransfersFilledIn);
        var filled = Assert.Single(await In(_savings));
        Assert.True(filled.AddedFromTransfer);
        Assert.Equal((250m, new DateOnly(2026, 11, 14), _transfersCat), (filled.Amount, filled.Date, filled.CategoryId));
        Assert.Equal("Transfer from Chequing ••2345", filled.Description);
        await using var db = _db.New();
        var source = await db.Transactions.SingleAsync(t => t.Amount == -250);
        Assert.Equal((filled.Id, source.Id), (source.TransferPairId, filled.TransferPairId));
    }

    [Fact]
    public async Task Importing_savings_later_replaces_the_filled_in_transfer_instead_of_adding_it_twice()
    {
        await _import.ImportAsync([Csv(Chequing("11/14/2026", "Online Banking transfer", "WWW TRF DDA - 5518", -250))], "x");

        // The savings account posted it the next business day.
        var result = await _import.ImportAsync([Csv(
            Savings("11/16/2026", "Online Banking transfer", "WWW TRF DDA - 2345", 250),
            Savings("11/20/2026", "Interest", "", 1.12m))], "x");

        Assert.Equal((2, 0), (result.Added, result.TransfersFilledIn));
        var rows = await In(_savings);
        Assert.Equal(2, rows.Count);
        var transfer = rows.Single(t => t.Amount == 250);
        Assert.False(transfer.AddedFromTransfer);
        Assert.Equal(new DateOnly(2026, 11, 16), transfer.Date);
        Assert.Contains("WWW TRF DDA - 2345", transfer.Description);
        Assert.NotNull(transfer.TransferPairId);

        var again = await _import.ImportAsync([Csv(Savings("11/16/2026", "Online Banking transfer", "WWW TRF DDA - 2345", 250))], "x");
        Assert.Equal((0, 1), (again.Added, again.Duplicates));
    }

    [Fact]
    public async Task Importing_savings_first_then_chequing_pairs_them_without_filling_anything_in()
    {
        await _import.ImportAsync([Csv(Chequing("11/01/2026", "Payroll Deposit", "ACME", 2000))], "x"); // creates the chequing account
        var first = await _import.ImportAsync([Csv(Savings("11/14/2026", "Online Banking transfer", "WWW TRF DDA - 2345", 250))], "x");
        Assert.Equal(1, first.TransfersFilledIn); // savings → chequing direction: chequing gets the other side

        var second = await _import.ImportAsync([Csv(Chequing("11/14/2026", "Online Banking transfer", "WWW TRF DDA - 5518", -250))], "x");

        Assert.Equal((1, 0), (second.Added, second.TransfersFilledIn));
        await using var db = _db.New();
        Assert.Equal(3, await db.Transactions.CountAsync());
        Assert.False(await db.Transactions.AnyAsync(t => t.AddedFromTransfer));
        Assert.Equal(0, await db.Transactions.CountAsync(t => t.TransferPairId == null && t.Amount != 2000));
    }

    [Fact]
    public async Task A_card_payment_from_chequing_updates_the_card_until_its_statement_is_imported()
    {
        await _import.ImportAsync([Csv(Chequing("11/21/2026", "Online Banking payment - 4417", "RBC VISA", -812.40m))], "x");

        var filled = Assert.Single(await In(_visa));
        Assert.Equal((812.40m, _cardCat, true), (filled.Amount, filled.CategoryId, filled.AddedFromTransfer));
        Assert.StartsWith("Payment from", filled.Description);

        await _import.ImportAsync([Csv(Visa("11/22/2026", "PAYMENT - THANK YOU / PAIEMENT - MERCI", 812.40m), Visa("11/22/2026", "COSTCO WHOLESALE W512", -210.55m))], "x");

        var rows = await In(_visa);
        Assert.Equal(2, rows.Count);
        Assert.False(rows.Single(t => t.Amount > 0).AddedFromTransfer);
    }

    [Fact]
    public async Task Money_moved_to_an_account_you_put_in_another_category_is_left_alone()
    {
        await _import.ImportAsync([Csv(Chequing("11/14/2026", "Online Banking transfer", "WWW TRF DDA - 5518", -250))], "x");
        await using (var db = _db.New())
        {
            // Undo the fill-in and recategorize the chequing side as something else, as if done by hand.
            await db.Transactions.Where(t => t.AddedFromTransfer).ExecuteDeleteAsync();
            var gift = db.Categories.Add(new Category { Name = "Gifts" }).Entity;
            await db.SaveChangesAsync();
            await db.Transactions.ExecuteUpdateAsync(s => s.SetProperty(t => t.TransferPairId, (int?)null).SetProperty(t => t.CategoryId, gift.Id));
        }

        Assert.Equal(0, await new TransactionService(_db.Factory.Object).PairTransfersAsync());
        Assert.Empty(await In(_savings));
    }

    [Fact]
    public async Task Pairing_existing_transactions_fills_in_transfers_once()
    {
        var chq = _db.Add(new Account { Name = "Chequing ••2345", Role = AccountRole.Chequing, CategoryId = _transfersCat });
        _db.Add(new Transaction { AccountId = chq.Id, Date = new(2026, 11, 3), Amount = -300, Description = "WWW TRF DDA - 5518", MerchantKey = "WWW TRF DDA", CategoryId = _savingsCat, ImportKey = "a" });
        var service = new TransactionService(_db.Factory.Object);

        Assert.Equal(1, await service.PairTransfersAsync());
        Assert.Equal(0, await service.PairTransfersAsync());
        Assert.Single(await In(_savings));
    }

    [Fact]
    public async Task A_renamed_account_still_gets_its_imports()
    {
        await _import.ImportAsync([Csv(Chequing("11/01/2026", "Payroll Deposit", "ACME", 2000))], "x");
        await using (var db = _db.New())
            await db.Accounts.Where(a => a.Name == "Chequing ••2345").ExecuteUpdateAsync(s => s.SetProperty(a => a.Name, "Joint chequing"));

        await _import.ImportAsync([Csv(Chequing("11/15/2026", "Payroll Deposit", "ACME", 2000))], "x");

        await using var check = _db.New();
        Assert.Equal(3, await check.Accounts.CountAsync());
        Assert.Equal(2, await check.Transactions.CountAsync(t => t.Account.Name == "Joint chequing"));
    }

    [Fact]
    public void Different_kinds_of_file_find_the_same_account_by_its_last_digits()
    {
        Account chq = new() { Id = 1, Name = "My chequing", ImportName = "Chequing ••2345", Role = AccountRole.Chequing };
        Account sav = new() { Id = 2, Name = "Savings ••2345", ImportName = "Savings ••2345", Role = AccountRole.Savings };
        Account card = new() { Id = 3, Name = "VISA ••4417", ImportName = "VISA ••4417", Role = AccountRole.CreditCard };
        var accounts = new[] { chq, sav, card };

        Assert.Same(chq, ImportService.FindAccount(accounts, "Checking ••2345")); // OFX says CHECKING; same digits as savings, so by type
        Assert.Same(card, ImportService.FindAccount(accounts, "Credit Card ••4417"));
        Assert.Same(chq, ImportService.FindAccount(accounts, "my CHEQUING"));
        Assert.Null(ImportService.FindAccount(accounts, "Chequing ••9999"));
    }

    [Fact]
    public async Task A_new_purchase_listed_before_an_already_imported_one_is_not_lost()
    {
        var chq = Chequing("11/14/2026", "Interac purchase", "TIM HORTONS #22", -2.10m);
        await _import.ImportAsync([Csv(chq)], "x");

        // The next download also has a second coffee from another Tim Hortons, listed first.
        var result = await _import.ImportAsync([Csv(Chequing("11/14/2026", "Interac purchase", "TIM HORTONS #45", -2.10m), chq)], "x");

        Assert.Equal((1, 1), (result.Added, result.Duplicates));
        await using var db = _db.New();
        Assert.Equal(2, await db.Transactions.CountAsync());
    }
}
