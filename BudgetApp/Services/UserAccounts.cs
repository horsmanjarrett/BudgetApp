using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using BudgetApp.Data;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Services;

public record UserInfo(int Id, string UserName, DateTime CreatedAt, DateTime? LastSignIn, int Devices, bool Locked);

public record DeviceInfo(int Id, string UserName, string DeviceName, DateTime CreatedAt, DateTime LastUsed, DateTime ExpiresAt);

/// <summary>
/// The app's own users (not Windows accounts). Everyone signs in, on this PC too. Browsers get a cookie;
/// the phone app gets a token that's stored only as a hash and can be revoked.
/// These always live in the real database, never the demo one.
/// </summary>
public static class UserAccounts
{
    public static readonly TimeSpan TokenLifetime = TimeSpan.FromDays(90);
    /// <summary>Wrong passwords in a row before an account locks, and for how long.</summary>
    const int AccountLimit = 5, DeviceLimit = 20;
    static readonly TimeSpan LockFor = TimeSpan.FromMinutes(15);
    static readonly ConcurrentDictionary<string, (int Fails, DateTime LockedUntil)> Devices = new();

    public static Task<bool> AnyAsync(BudgetDb db) => db.AppUsers.AnyAsync();

    public static async Task<string?> CreateAsync(BudgetDb db, string userName, string password)
    {
        userName = userName.Trim();
        if (userName.Length is < 2 or > 50) return "Use a user name of 2 to 50 characters.";
        if (PasswordHasher.Problem(userName, password) is { } bad) return bad;
        if (await db.AppUsers.AnyAsync(u => u.UserName == userName)) return "That user name is taken.";
        db.AppUsers.Add(new AppUser { UserName = userName, PasswordHash = PasswordHasher.Hash(password), CreatedAt = DateTime.Now });
        await db.SaveChangesAsync();
        return null;
    }

    /// <summary>Sets a new password, signs the user out everywhere (browsers and phones), and clears any lockout.</summary>
    public static async Task<string?> SetPasswordAsync(BudgetDb db, int userId, string password)
    {
        if (await db.AppUsers.FindAsync(userId) is not { } user) return "That user no longer exists.";
        if (PasswordHasher.Problem(user.UserName, password) is { } bad) return bad;
        (user.PasswordHash, user.SecurityStamp, user.FailedSignIns, user.LockedUntil) = (PasswordHasher.Hash(password), NewStamp(), 0, null);
        await db.ApiTokens.Where(t => t.AppUserId == userId).ExecuteDeleteAsync();
        await db.SaveChangesAsync();
        return null;
    }

    /// <summary>For changing your own password: the current one must be right first.</summary>
    public static async Task<string?> ChangeOwnPasswordAsync(BudgetDb db, int userId, string current, string replacement)
    {
        if (await db.AppUsers.FindAsync(userId) is not { } user) return "That user no longer exists.";
        if (!PasswordHasher.Verify(current, user.PasswordHash).Ok) return "Your current password isn't right.";
        return await SetPasswordAsync(db, userId, replacement);
    }

    public static async Task<string?> DeleteAsync(BudgetDb db, int userId)
    {
        if (await db.AppUsers.CountAsync() <= 1) return "Keep at least one user, or no one could sign in.";
        await db.AppUsers.Where(u => u.Id == userId).ExecuteDeleteAsync();
        return null;
    }

    public static async Task UnlockAsync(BudgetDb db, int userId) =>
        await db.AppUsers.Where(u => u.Id == userId).ExecuteUpdateAsync(s => s.SetProperty(u => u.FailedSignIns, 0).SetProperty(u => u.LockedUntil, (DateTime?)null));

    public static Task<List<UserInfo>> ListAsync(BudgetDb db) => db.AppUsers.OrderBy(u => u.UserName)
        .Select(u => new UserInfo(u.Id, u.UserName, u.CreatedAt, u.LastSignIn, u.Tokens.Count, u.LockedUntil > DateTime.Now)).ToListAsync();

    public static Task<List<DeviceInfo>> DevicesAsync(BudgetDb db) => db.ApiTokens.OrderByDescending(t => t.LastUsed)
        .Select(t => new DeviceInfo(t.Id, t.User.UserName, t.DeviceName, t.CreatedAt, t.LastUsed, t.ExpiresAt)).ToListAsync();

    public static Task RevokeAsync(BudgetDb db, int tokenId) => db.ApiTokens.Where(t => t.Id == tokenId).ExecuteDeleteAsync();

    /// <summary>
    /// Checks a user name and password. Five wrong passwords lock that account for 15 minutes; twenty from one device
    /// lock the device out. The message never says whether the user name exists.
    /// </summary>
    public static async Task<(AppUser? User, string? Error)> SignInAsync(BudgetDb db, string? userName, string? password, string device)
    {
        const string Wrong = "That user name or password isn't right.";
        if (Devices.TryGetValue(device, out var d) && d.LockedUntil > DateTime.UtcNow)
            return (null, "Too many wrong tries from this device. Try again in a few minutes.");
        if (!await db.AppUsers.AnyAsync()) return (null, "No one can sign in yet. Create the first user on the PC.");

        var user = await db.AppUsers.FirstOrDefaultAsync(u => u.UserName == (userName ?? "").Trim());
        // Always run the slow check, even for unknown names, so timing doesn't reveal which names exist.
        var (ok, upgrade) = PasswordHasher.Verify(password ?? "", user?.PasswordHash ?? PasswordHasher.Decoy);
        if (user is { LockedUntil: { } until } && until > DateTime.Now)
            return (null, "This account is locked for a few minutes after too many wrong passwords.");

        if (user is null || !ok)
        {
            var fails = (Devices.TryGetValue(device, out var prev) ? prev.Fails : 0) + 1;
            Devices[device] = (fails, fails >= DeviceLimit ? DateTime.UtcNow + LockFor : DateTime.MinValue);
            if (user is not null)
            {
                user.FailedSignIns++;
                if (user.FailedSignIns >= AccountLimit) (user.LockedUntil, user.FailedSignIns) = (DateTime.Now + LockFor, 0);
                await db.SaveChangesAsync();
            }
            return (null, Wrong);
        }

        Devices.TryRemove(device, out _);
        (user.FailedSignIns, user.LockedUntil, user.LastSignIn) = (0, null, DateTime.Now);
        if (upgrade) user.PasswordHash = PasswordHasher.Hash(password!);
        await db.SaveChangesAsync();
        return (user, null);
    }

    /// <summary>Whether a signed-in browser is still valid: the user exists and hasn't changed password since.</summary>
    public static async Task<bool> SessionValidAsync(BudgetDb db, int userId, string? stamp) =>
        await db.AppUsers.AnyAsync(u => u.Id == userId && u.SecurityStamp == stamp);

    /// <summary>Creates a token for a phone. The token itself is only returned here, never stored.</summary>
    public static async Task<(string Token, DateTime ExpiresAt)> IssueTokenAsync(BudgetDb db, AppUser user, string? deviceName)
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var now = DateTime.Now;
        var name = string.IsNullOrWhiteSpace(deviceName) ? "Phone" : deviceName.Trim();
        db.ApiTokens.Add(new ApiToken
        {
            AppUserId = user.Id, TokenHash = TokenHash(token), DeviceName = name.Length > 100 ? name[..100] : name,
            CreatedAt = now, LastUsed = now, ExpiresAt = now + TokenLifetime,
        });
        await db.SaveChangesAsync();
        return (token, now + TokenLifetime);
    }

    /// <summary>The token's row if it's valid and not expired; notes when it was last used.</summary>
    public static async Task<ApiToken?> ValidateTokenAsync(BudgetDb db, string token)
    {
        var hash = TokenHash(token);
        var t = await db.ApiTokens.Include(x => x.User).FirstOrDefaultAsync(x => x.TokenHash == hash);
        if (t is null || t.ExpiresAt < DateTime.Now) return null;
        if (t.LastUsed < DateTime.Now.AddMinutes(-5))
        {
            t.LastUsed = DateTime.Now;
            await db.SaveChangesAsync();
        }
        return t;
    }

    static string NewStamp() => Guid.NewGuid().ToString("N");

    static string TokenHash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
