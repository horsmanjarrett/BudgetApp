using BudgetApp.Data;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Services;

/// <summary>Reads and writes the key/value Settings table.</summary>
public static class AppSettings
{
    public static async Task<string?> GetAsync(BudgetDb db, string key) =>
        await db.Settings.Where(s => s.Key == key).Select(s => s.Value).FirstOrDefaultAsync();

    public static async Task<Dictionary<string, string>> GetManyAsync(BudgetDb db, params string[] keys) =>
        await db.Settings.Where(s => keys.Contains(s.Key)).ToDictionaryAsync(s => s.Key, s => s.Value);

    /// <summary>Saves a value; null removes the setting.</summary>
    public static async Task SetAsync(BudgetDb db, string key, string? value)
    {
        var row = await db.Settings.FindAsync(key);
        if (value is null) { if (row is not null) db.Settings.Remove(row); }
        else if (row is null) db.Settings.Add(new Setting { Key = key, Value = value });
        else row.Value = value;
        await db.SaveChangesAsync();
    }
}

/// <summary>The two people in the household; accounts and transactions belong to one of them or are joint.</summary>
public record People(string A, string B)
{
    const string KeyA = "PersonAName", KeyB = "PersonBName";

    public static readonly People Default = new("Person A", "Person B");

    public static async Task<People> LoadAsync(BudgetDb db)
    {
        var s = await AppSettings.GetManyAsync(db, KeyA, KeyB);
        return new(s.GetValueOrDefault(KeyA) is { Length: > 0 } a ? a : Default.A, s.GetValueOrDefault(KeyB) is { Length: > 0 } b ? b : Default.B);
    }

    public async Task SaveAsync(BudgetDb db)
    {
        await AppSettings.SetAsync(db, KeyA, A.Trim());
        await AppSettings.SetAsync(db, KeyB, B.Trim());
    }

    public string Name(Owner o) => o switch { Owner.PersonA => A, Owner.PersonB => B, _ => "Joint" };

    public IEnumerable<(Owner Owner, string Name)> All => [(Owner.Joint, "Joint"), (Owner.PersonA, A), (Owner.PersonB, B)];
}
