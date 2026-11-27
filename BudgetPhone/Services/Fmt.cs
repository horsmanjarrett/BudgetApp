using System.Globalization;

namespace BudgetPhone.Services;

/// <summary>Formatting shared by the pages, matching the PC app ($1,234.56, ▲ Left over / ▼ Under water).</summary>
public static class Fmt
{
    static readonly CultureInfo Ca = CultureInfo.GetCultureInfo("en-CA");

    // Colours set from code, for the current light or dark theme (same values as the PC app's).
    // Pages are rebuilt when the theme changes (see App), so reading these while building a view is enough.
    static bool Dark => ThemeChoice.IsDark;
    public static Color Good => Dark ? Color.FromArgb("#5FD3A0") : Color.FromArgb("#198754");
    public static Color Bad => Dark ? Color.FromArgb("#FF8A80") : Color.FromArgb("#B42318");
    public static Color Ink => Dark ? Color.FromArgb("#E3E8EF") : Color.FromArgb("#1D2733");
    public static Color Muted => Dark ? Color.FromArgb("#94A1B2") : Color.FromArgb("#6C757D");
    public static Color Blue => Dark ? Color.FromArgb("#5AA7F0") : Color.FromArgb("#005DAA");
    public static Color Warn => Dark ? Color.FromArgb("#F2C25C") : Color.FromArgb("#C98500");

    public static string Money(decimal v) => v.ToString("C2", Ca);
    public static string Money(decimal? v) => v is null ? "—" : Money(v.Value);
    public static string Date(DateOnly d, string format = "MMM d") => d.ToString(format, Ca);
    public static string NetLabel(decimal net) => net >= 0 ? "▲ Left over" : "▼ Under water";
    public static Color NetColor(decimal net) => net >= 0 ? Good : Bad;
    public static Color AmountColor(decimal amount) => amount > 0 ? Good : Ink;
    public static DateOnly Today => DateOnly.FromDateTime(DateTime.Today);
}
