using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace BudgetApp.Tests;

/// <summary>
/// A throwaway database for tests of services that read and write: the real schema in an in-memory SQLite database,
/// handed out through a mocked IDbContextFactory exactly as the app's services receive it. Uses the same SQLite engine as the app, in memory.
/// </summary>
public sealed class TestDb : IDisposable
{
    readonly SqliteConnection _connection = new("DataSource=:memory:");

    /// <summary>The mock the services get; verify calls on it to check how often a service opened the database.</summary>
    public Mock<IDbContextFactory<BudgetDb>> Factory { get; } = new();

    public TestDb()
    {
        _connection.Open();
        using (var db = New()) db.Database.EnsureCreated();
        Factory.Setup(f => f.CreateDbContext()).Returns(New);
        Factory.Setup(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(New);
    }

    /// <summary>A fresh context on the same database, e.g. to arrange data or to check what a service saved.</summary>
    public BudgetDb New() => new(new DbContextOptionsBuilder<BudgetDb>().UseSqlite(_connection).Options);

    public Account Account(string name = "Chequing", AccountRole role = AccountRole.Chequing) => Add(new Account { Name = name, Role = role });

    public Category Category(string name, CategoryKind kind = CategoryKind.Expense, int? reimburserId = null) =>
        Add(new Category { Name = name, Kind = kind, ReimburserId = reimburserId });

    public Transaction Txn(Account account, DateOnly date, decimal amount, string merchant, int? categoryId = null,
        CategorySource source = CategorySource.None, bool review = false) => Add(new Transaction
    {
        AccountId = account.Id, Date = date, Amount = amount, Description = merchant, MerchantKey = merchant,
        CategoryId = categoryId, CategorySource = source, NeedsReview = review, ImportKey = Guid.NewGuid().ToString("N"),
    });

    public T Add<T>(T entity) where T : class
    {
        using var db = New();
        db.Add(entity);
        db.SaveChanges();
        return entity;
    }

    public void Dispose() => _connection.Dispose();
}
