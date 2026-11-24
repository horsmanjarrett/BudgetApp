using System.Security.Cryptography;

namespace BudgetApp.Services;

/// <summary>
/// Password storage and rules, following current OWASP / NIST guidance:
/// a unique random salt per password, PBKDF2-HMAC-SHA512 with 210,000 iterations, constant-time comparison,
/// and the algorithm and iteration count stored with the hash so they can be raised later (old hashes are
/// upgraded on the next successful sign-in). Rules favour length over symbol requirements and block common passwords.
/// </summary>
public static class PasswordHasher
{
    public const int MinLength = 12, MaxLength = 128;
    const int Iterations = 210_000, SaltBytes = 16, HashBytes = 32;
    const string Prefix = "pbkdf2-sha512";

    /// <summary>Format: pbkdf2-sha512$iterations$salt$hash (base64).</summary>
    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA512, HashBytes);
        return $"{Prefix}${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    /// <summary>Checks a password; NeedsUpgrade means it matched but was stored with older, weaker settings.</summary>
    public static (bool Ok, bool NeedsUpgrade) Verify(string password, string stored)
    {
        try
        {
            if (stored.Split('$') is [Prefix, var iter, var salt, var hash] && int.TryParse(iter, out var n))
                return (Matches(password, salt, hash, n, HashAlgorithmName.SHA512), n < Iterations);
            // The first version: "salt:hash", PBKDF2-SHA256 with 200,000 iterations.
            if (stored.Split(':') is [var oldSalt, var oldHash])
                return (Matches(password, oldSalt, oldHash, 200_000, HashAlgorithmName.SHA256), true);
        }
        catch (FormatException) { }
        return (false, false);
    }

    static bool Matches(string password, string salt64, string hash64, int iterations, HashAlgorithmName algorithm)
    {
        var expected = Convert.FromBase64String(hash64);
        var actual = Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromBase64String(salt64), iterations, algorithm, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    /// <summary>A hash to check against when the user name doesn't exist, so the response takes just as long.</summary>
    public static readonly string Decoy = Hash(Convert.ToBase64String(RandomNumberGenerator.GetBytes(18)));

    /// <summary>Why a new password isn't acceptable, or null if it's fine.</summary>
    public static string? Problem(string userName, string? password)
    {
        if (password is null || password.Length < MinLength)
            return $"Use at least {MinLength} characters. A few unrelated words make a strong, memorable password.";
        if (password.Length > MaxLength) return $"Use at most {MaxLength} characters.";
        if (password.Distinct().Count() < 4) return "That password is too repetitive.";
        var lower = password.ToLowerInvariant();
        if (userName.Length >= 3 && lower.Contains(userName.Trim().ToLowerInvariant())) return "Don't include your user name in the password.";
        if (Common.Any(c => lower.Contains(c))) return "That password is too common or easy to guess.";
        return null;
    }

    /// <summary>Parts of the most commonly breached passwords; anything containing one is refused.</summary>
    static readonly string[] Common =
    [
        "password", "passw0rd", "p@ssword", "123456", "12345678", "qwerty", "qwertyuiop", "asdfgh", "zxcvbn", "111111", "000000",
        "abc123", "letmein", "welcome", "iloveyou", "monkey", "dragon", "sunshine", "princess", "football", "baseball", "hockey",
        "master", "shadow", "superman", "batman", "trustno1", "admin", "login", "starwars", "whatever", "freedom", "budget",
        "changeme", "secret", "canada", "maplelea", "1q2w3e", "qazwsx", "987654321", "123123", "654321", "michael", "jennifer",
    ];
}
