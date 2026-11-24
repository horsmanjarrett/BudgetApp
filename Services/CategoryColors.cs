using BudgetApp.Data;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Services;

/// <summary>Category colours: the choices offered, sensible defaults, and lookups for pages.</summary>
public static class CategoryColors
{
    /// <summary>The colours you can pick from: easy to tell apart, dark enough to read on white.</summary>
    public static readonly (string Hex, string Name)[] Palette =
    [
        ("#2a78d6", "Blue"), ("#eb6834", "Orange"), ("#1baf7a", "Mint"), ("#eda100", "Gold"),
        ("#e87ba4", "Pink"), ("#008300", "Green"), ("#7a5cd6", "Purple"), ("#e34948", "Red"),
        ("#14a3b8", "Teal"), ("#a0662b", "Brown"), ("#6c7a89", "Slate"), ("#9aa827", "Olive"),
    ];

    public const string Uncategorized = "#9aa3ad";

    static readonly Dictionary<string, string> Defaults = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Paycheque"] = "#008300", ["Other Income"] = "#1baf7a",
        ["Groceries"] = "#1baf7a", ["Dining"] = "#eb6834", ["Gas & Transport"] = "#6c7a89", ["Housing"] = "#a0662b",
        ["Utilities"] = "#eda100", ["Phone & Internet"] = "#14a3b8", ["Subscriptions"] = "#e87ba4", ["Shopping"] = "#2a78d6",
        ["Kids"] = "#e87ba4", ["Health"] = "#e34948", ["Insurance"] = "#6c7a89", ["Entertainment"] = "#7a5cd6",
        ["Travel"] = "#14a3b8", ["Fees & Interest"] = "#6c7a89", ["Other"] = Uncategorized,
        ["Credit Card Payments"] = "#2a78d6", ["Mortgage"] = "#7a5cd6", ["Savings"] = "#e87ba4", ["TFSA"] = "#1baf7a",
        ["RRSP"] = "#eda100", ["Investments"] = "#008300", ["Transfers"] = Uncategorized, ["Donations"] = "#e34948",
        ["Childcare"] = "#9aa827", ["Kids' Activities"] = "#eb6834",
    };

    /// <summary>A default colour: by name for the usual categories, otherwise one from the palette.</summary>
    public static string Default(string name, int index) =>
        Defaults.TryGetValue(name, out var c) ? c : Palette[Math.Abs(index) % Palette.Length].Hex;

    public static string For(Category c) => c.Color ?? Default(c.Name, c.Id);

    /// <summary>Gives every category without a colour its default (run at startup, so new databases get them too).</summary>
    public static async Task FillMissingAsync(BudgetDb db)
    {
        var missing = await db.Categories.Where(c => c.Color == null).ToListAsync();
        foreach (var c in missing) c.Color = For(c);
        if (missing.Count > 0) await db.SaveChangesAsync();
    }

    /// <summary>Every category's colour by id, for pages that colour things by category.</summary>
    public static async Task<Dictionary<int, string>> LoadAsync(BudgetDb db) =>
        (await db.Categories.AsNoTracking().ToListAsync()).ToDictionary(c => c.Id, For);

    /// <summary>The colour for a ranked item: category keys are ids ("0" = uncategorized); merchants get none.</summary>
    public static string? ForKey(IReadOnlyDictionary<int, string> colors, string key) =>
        int.TryParse(key, out var id) ? id == 0 ? Uncategorized : colors.GetValueOrDefault(id) : null;
}
