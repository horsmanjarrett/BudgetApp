using System.Text.RegularExpressions;
using BudgetApp.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Services;

public record BackupInfo(DateTime Finished, string File, long Size);

public record BackupSettings(bool Enabled, string? Folder, int EveryDays, int KeepDays);

/// <summary>
/// Backs the database up to a copy of its SQLite file (receipts are stored in the database, so they're included).
/// Runs in the background while the app is open: checks hourly and backs up when the last backup is older than the interval.
/// </summary>
public class BackupService(DbFactories dbs, ILogger<BackupService> log) : BackgroundService
{
    /// <summary>Backups are of the real database only; the demo one can be regenerated any time.</summary>
    readonly IDbContextFactory<BudgetDb> factory = dbs.Real;

    const string KeyEnabled = "Backup:Enabled", KeyFolder = "Backup:Folder", KeyEvery = "Backup:EveryDays", KeyKeep = "Backup:KeepDays", KeyError = "Backup:LastError";
    readonly SemaphoreSlim _gate = new(1, 1);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(1), stop); } catch (OperationCanceledException) { return; }
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var s = await LoadSettingsAsync();
                var last = (await HistoryAsync(1)).FirstOrDefault();
                if (s.Enabled && (last is null || last.Finished < DateTime.Now.AddDays(-s.EveryDays)))
                    await BackUpNowAsync(stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception ex) { log.LogWarning(ex, "Scheduled backup check failed"); }
            try { await Task.Delay(TimeSpan.FromHours(1), stop); } catch (OperationCanceledException) { return; }
        }
    }

    public async Task<BackupSettings> LoadSettingsAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        var s = await AppSettings.GetManyAsync(db, KeyEnabled, KeyFolder, KeyEvery, KeyKeep);
        return new(s.GetValueOrDefault(KeyEnabled) != "false", s.GetValueOrDefault(KeyFolder),
            int.TryParse(s.GetValueOrDefault(KeyEvery), out var e) && e > 0 ? e : 1,
            int.TryParse(s.GetValueOrDefault(KeyKeep), out var k) && k > 0 ? k : 30);
    }

    public async Task SaveSettingsAsync(BackupSettings s)
    {
        await using var db = await factory.CreateDbContextAsync();
        await AppSettings.SetAsync(db, KeyEnabled, s.Enabled ? "true" : "false");
        await AppSettings.SetAsync(db, KeyFolder, string.IsNullOrWhiteSpace(s.Folder) ? null : s.Folder.Trim());
        await AppSettings.SetAsync(db, KeyEvery, s.EveryDays.ToString());
        await AppSettings.SetAsync(db, KeyKeep, s.KeepDays.ToString());
    }

    public async Task<string?> LastErrorAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        return await AppSettings.GetAsync(db, KeyError);
    }

    /// <summary>A "Backups" folder next to the databases.</summary>
    public Task<string> DefaultFolderAsync() => Task.FromResult(Path.Combine(dbs.Folder, "Backups"));

    const string Prefix = "Budget_", Extension = ".db";

    /// <summary>Backs up now (a consistent copy, even while the app is in use). Returns the file written, or throws. Stopping the app cancels it.</summary>
    public async Task<string> BackUpNowAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var s = await LoadSettingsAsync();
            var folder = string.IsNullOrWhiteSpace(s.Folder) ? await DefaultFolderAsync() : s.Folder!;
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, $"{Prefix}{DateTime.Now:yyyyMMdd_HHmmss}{Extension}");

            await Task.Run(() =>
            {
                using var source = new SqliteConnection(DbFactories.ConnectionString(dbs.RealPath));
                using var target = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString());
                source.Open();
                target.Open();
                source.BackupDatabase(target);
            }, ct);
            log.LogInformation("Backed up to {File}", file);

            // Remove this app's backups older than the retention period.
            foreach (var old in Files(folder).Where(f => f.LastWriteTime < DateTime.Now.AddDays(-s.KeepDays)))
                try { old.Delete(); } catch (Exception ex) { log.LogInformation(ex, "Couldn't remove old backup {File}", old.FullName); }

            await using var db = await factory.CreateDbContextAsync();
            await AppSettings.SetAsync(db, KeyError, null);
            return file;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            var message = $"{DateTime.Now:yyyy-MM-dd HH:mm}: {ex.Message}";
            await using var db = await factory.CreateDbContextAsync();
            await AppSettings.SetAsync(db, KeyError, message.Length > 400 ? message[..400] : message);
            throw;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Recent backups in the backup folder, newest first.</summary>
    public async Task<List<BackupInfo>> HistoryAsync(int take = 20)
    {
        var s = await LoadSettingsAsync();
        var folder = string.IsNullOrWhiteSpace(s.Folder) ? await DefaultFolderAsync() : s.Folder!;
        return Files(folder).OrderByDescending(f => f.LastWriteTime).Take(take)
            .Select(f => new BackupInfo(f.LastWriteTime, f.FullName, f.Length)).ToList();
    }

    static IEnumerable<FileInfo> Files(string folder) =>
        Directory.Exists(folder)
            ? new DirectoryInfo(folder).EnumerateFiles($"{Prefix}*{Extension}").Where(f => Regex.IsMatch(f.Name, @"^Budget_\d{8}_\d{6}\.db$"))
            : [];
}
