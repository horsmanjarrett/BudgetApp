using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Tests;

/// <summary>The history scan's starting guess at which repeating charges are real bills and paycheques.</summary>
public class RecurringDbTests : IDisposable
{
    readonly TestDb _db = new();
    readonly Account _chequing;
    static readonly DateOnly Today = new(2026, 12, 6);

    public RecurringDbTests() => _chequing = _db.Account();

    public void Dispose() => _db.Dispose();

    void Monthly(string merchant, decimal amount, int months = 6)
    {
        for (var i = months; i >= 1; i--) _db.Txn(_chequing, new DateOnly(2026, 12, 1).AddMonths(-i).AddDays(14), amount, merchant);
    }

    void Weekly(string merchant, decimal amount)
    {
        for (var i = 8; i >= 1; i--) _db.Txn(_chequing, Today.AddDays(-7 * i), amount, merchant);
    }

    async Task<Dictionary<string, RecurringItem>> Scan()
    {
        using (var db = _db.New()) await Recurring.RefreshAsync(db, Today);
        using var read = _db.New();
        return await read.RecurringItems.AsNoTracking().ToDictionaryAsync(r => r.MerchantKey);
    }

    [Fact]
    public async Task A_regular_bill_or_paycheque_is_confirmed_as_a_guess()
    {
        Monthly("ROGERS", -95);
        Monthly("ACME PAYROLL", 2400);
        Weekly("TIM HORTONS", -2.15m);

        var items = await Scan();
        Assert.Equal((RecurringStatus.Confirmed, false), (items["ROGERS"].Status, items["ROGERS"].Reviewed));
        Assert.Equal(RecurringStatus.Confirmed, items["ACME PAYROLL"].Status);
        Assert.Equal(RecurringStatus.Suggested, items["TIM HORTONS"].Status); // weekly spending isn't a bill
    }

    [Fact]
    public async Task A_dismissed_item_stays_dismissed_on_the_next_scan()
    {
        Monthly("SPOTIFY", -11.99m);
        var id = (await Scan())["SPOTIFY"].Id;
        using (var db = _db.New())
            await db.RecurringItems.Where(r => r.Id == id)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, RecurringStatus.Dismissed).SetProperty(r => r.Reviewed, true));

        Assert.Equal(RecurringStatus.Dismissed, (await Scan())["SPOTIFY"].Status);
    }

    [Fact]
    public async Task A_guess_that_stops_repeating_goes_back_to_a_suggestion()
    {
        for (var i = 9; i >= 6; i--) _db.Txn(_chequing, new DateOnly(2026, 12, 15).AddMonths(-i), -40, "GYM");
        using (var db = _db.New())
        {
            db.RecurringItems.Add(new RecurringItem { AccountId = _chequing.Id, MerchantKey = "GYM", Name = "Gym", Status = RecurringStatus.Confirmed });
            await db.SaveChangesAsync();
        }

        Assert.Equal(RecurringStatus.Suggested, (await Scan())["GYM"].Status);
    }
}
