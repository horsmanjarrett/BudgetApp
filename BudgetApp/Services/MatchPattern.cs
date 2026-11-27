using System.Text.RegularExpressions;

namespace BudgetApp.Services;

/// <summary>
/// The text a rule looks for in a transaction's description or merchant name (upper/lower case never matters):
/// <list type="bullet">
/// <item><c>*horton*</c> — wildcards: <c>*</c> is any text, <c>?</c> any one character. Matched against the whole
/// merchant name or the whole description, so <c>*horton*</c> means "contains horton" and <c>tim*</c> "starts with tim".</item>
/// <item><c>/tim ?hortons?/</c> — between slashes: a regular expression, found anywhere in either.</item>
/// <item><c>COSTCO GAS</c> — plain words (the original keyword rules): a word in the description starting with them.</item>
/// </list>
/// </summary>
public sealed class MatchPattern
{
    static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(250);
    readonly Regex _regex;

    MatchPattern(Regex regex) => _regex = regex;

    /// <summary>The pattern as given, trimmed; null if it's empty or not a valid pattern (see <see cref="Problem"/>).</summary>
    public static MatchPattern? Parse(string? pattern) => Problem(pattern) is null ? new(Build(pattern!.Trim())) : null;

    /// <summary>Why a pattern can't be used, or null if it can.</summary>
    public static string? Problem(string? pattern)
    {
        var p = pattern?.Trim() ?? "";
        if (p.Length == 0) return "Type what to look for, e.g. *horton*.";
        if (p.Length > 100) return "Keep the pattern under 100 characters.";
        if (p.Trim('*', '?', ' ').Length == 0) return "That would match every transaction; add some letters, e.g. *horton*.";
        if (!IsRegex(p)) return null;
        if (p.Length <= 2) return "Put the regular expression between the slashes, e.g. /tim ?hortons?/.";
        try { _ = new Regex(p[1..^1], RegexOptions.None, Timeout); return null; }
        catch (ArgumentException ex) { return $"That regular expression isn't valid: {ex.Message}"; }
    }

    /// <summary>Wildcards or a regular expression, as opposed to the plain words of the original keyword rules.</summary>
    public static bool IsAdvanced(string pattern)
    {
        var p = pattern.Trim();
        return IsRegex(p) || p.IndexOfAny(['*', '?']) >= 0;
    }

    /// <summary>How a pattern is stored: plain words in capitals (as the keyword rules always were), others as typed.</summary>
    public static string Normalize(string pattern)
    {
        var p = pattern.Trim();
        return IsAdvanced(p) ? p : p.ToUpperInvariant();
    }

    public bool IsMatch(string description, string merchantKey)
    {
        try { return _regex.IsMatch(merchantKey) || _regex.IsMatch(description); }
        catch (RegexMatchTimeoutException) { return false; }
    }

    static bool IsRegex(string p) => p.Length >= 2 && p[0] == '/' && p[^1] == '/';

    static Regex Build(string p)
    {
        const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        if (IsRegex(p)) return new Regex(p[1..^1], options, Timeout);
        if (p.IndexOfAny(['*', '?']) >= 0)
            return new Regex("^" + Regex.Escape(p).Replace(@"\*", ".*").Replace(@"\?", ".") + "$", options | RegexOptions.Singleline, Timeout);
        return new Regex(@"(^|\s)" + Regex.Escape(p), options, Timeout);
    }
}
