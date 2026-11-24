using BudgetApp.Data;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Services;

/// <summary>An attachment without its file contents, for lists.</summary>
public record AttachmentInfo(int Id, int TransactionId, string FileName, string ContentType, long Size, string? Note, DateOnly? KeepUntil, DateTime UploadedAt)
{
    public string Url => $"attachments/{Id}";
    public bool IsImage => ContentType.StartsWith("image/");
}

/// <summary>Receipts, warranties and tax slips attached to transactions.</summary>
public class AttachmentService(IDbContextFactory<BudgetDb> factory)
{
    public const long MaxBytes = 15 * 1024 * 1024;

    public static readonly string Accept = "image/*,.pdf,.heic,.txt";

    public async Task<Dictionary<int, List<AttachmentInfo>>> ForTransactionsAsync(IReadOnlyCollection<int> transactionIds)
    {
        await using var db = await factory.CreateDbContextAsync();
        var ids = transactionIds.ToList();
        var list = await Query(db.Attachments.Where(a => ids.Contains(a.TransactionId))).ToListAsync();
        return list.GroupBy(a => a.TransactionId).ToDictionary(g => g.Key, g => g.ToList());
    }

    public async Task<List<(AttachmentInfo File, Transaction Txn)>> AllAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        var files = await Query(db.Attachments).ToListAsync();
        var ids = files.Select(f => f.TransactionId).Distinct().ToList();
        var txns = await db.Transactions.AsNoTracking().Include(t => t.Account).Include(t => t.Category)
            .Where(t => ids.Contains(t.Id)).ToDictionaryAsync(t => t.Id);
        return files.Select(f => (f, txns[f.TransactionId])).OrderByDescending(x => x.Item2.Date).ToList();
    }

    public async Task<AttachmentInfo> AddAsync(int transactionId, string fileName, string contentType, byte[] data)
    {
        await using var db = await factory.CreateDbContextAsync();
        var a = new Attachment
        {
            TransactionId = transactionId, FileName = Path.GetFileName(fileName), ContentType = string.IsNullOrEmpty(contentType) ? "application/octet-stream" : contentType,
            Size = data.Length, Data = data, UploadedAt = DateTime.Now,
        };
        db.Attachments.Add(a);
        await db.SaveChangesAsync();
        return new(a.Id, a.TransactionId, a.FileName, a.ContentType, a.Size, null, null, a.UploadedAt);
    }

    public async Task UpdateAsync(int id, string? note, DateOnly? keepUntil)
    {
        await using var db = await factory.CreateDbContextAsync();
        await db.Attachments.Where(a => a.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(a => a.Note, string.IsNullOrWhiteSpace(note) ? null : note.Trim())
            .SetProperty(a => a.KeepUntil, keepUntil));
    }

    public async Task DeleteAsync(int id)
    {
        await using var db = await factory.CreateDbContextAsync();
        await db.Attachments.Where(a => a.Id == id).ExecuteDeleteAsync();
    }

    /// <summary>Everything but the file contents. Filter before calling: EF can't filter on the projected record.</summary>
    static IQueryable<AttachmentInfo> Query(IQueryable<Attachment> q) => q.AsNoTracking()
        .Select(a => new AttachmentInfo(a.Id, a.TransactionId, a.FileName, a.ContentType, a.Size, a.Note, a.KeepUntil, a.UploadedAt));

    public static string SizeLabel(long bytes) => bytes switch
    {
        >= 1024 * 1024 => $"{bytes / 1024d / 1024:0.0} MB",
        >= 1024 => $"{bytes / 1024d:0} KB",
        _ => $"{bytes} B",
    };
}
