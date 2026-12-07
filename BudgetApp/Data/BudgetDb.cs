using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace BudgetApp.Data;

public class BudgetDb(DbContextOptions<BudgetDb> options) : DbContext(options)
{
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Reimburser> Reimbursers => Set<Reimburser>();
    public DbSet<CategoryRule> CategoryRules => Set<CategoryRule>();
    public DbSet<Transaction> Transactions => Set<Transaction>();
    public DbSet<TransactionSplit> TransactionSplits => Set<TransactionSplit>();
    public DbSet<StockTrade> StockTrades => Set<StockTrade>();
    public DbSet<SymbolPrice> SymbolPrices => Set<SymbolPrice>();
    public DbSet<SecurityAlias> SecurityAliases => Set<SecurityAlias>();
    public DbSet<Mortgage> Mortgages => Set<Mortgage>();
    public DbSet<Setting> Settings => Set<Setting>();
    public DbSet<RecurringItem> RecurringItems => Set<RecurringItem>();
    public DbSet<CategoryBudget> CategoryBudgets => Set<CategoryBudget>();
    public DbSet<Attachment> Attachments => Set<Attachment>();
    public DbSet<SavingsGoal> SavingsGoals => Set<SavingsGoal>();
    public DbSet<ContributionRoom> ContributionRooms => Set<ContributionRoom>();
    public DbSet<ManualAsset> ManualAssets => Set<ManualAsset>();
    public DbSet<ManualAssetValue> ManualAssetValues => Set<ManualAssetValue>();
    public DbSet<AppUser> AppUsers => Set<AppUser>();
    public DbSet<ApiToken> ApiTokens => Set<ApiToken>();

    /// <summary>
    /// Amounts are stored with 4 decimals; when read back, trailing zeros are dropped so edit boxes show
    /// 577.08 rather than 577.0800 (displayed amounts always go through Fmt.Money, which shows 2 decimals).
    /// </summary>
    protected override void ConfigureConventions(ModelConfigurationBuilder b)
    {
        b.Properties<decimal>().HavePrecision(18, 4).HaveConversion<TrimmedDecimal>();
        // Text compares ignoring case (as SQL Server did): user names, category and account names, unique indexes.
        b.Properties<string>().UseCollation("NOCASE");
    }

    sealed class TrimmedDecimal() : ValueConverter<decimal, decimal>(v => v, v => v / 1.0000000000000000000000000000m);

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Account>().HasIndex(a => a.Name).IsUnique();
        b.Entity<Category>().HasIndex(c => c.Name).IsUnique();
        b.Entity<Category>().HasIndex(c => c.Role).IsUnique().HasFilter("[Role] <> 0");

        b.Entity<Transaction>(t =>
        {
            t.HasIndex(x => x.ImportKey).IsUnique();
            t.HasIndex(x => x.MerchantKey);
            t.HasIndex(x => x.Date);
            t.HasIndex(x => x.TransferPairId);
            t.HasIndex(x => x.CashForId);
            t.HasOne(x => x.Category).WithMany().OnDelete(DeleteBehavior.SetNull);
            t.HasMany(x => x.Splits).WithOne(s => s.Transaction).OnDelete(DeleteBehavior.Cascade);
            t.HasMany(x => x.Attachments).WithOne(a => a.Transaction).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ContributionRoom>().HasIndex(r => new { r.Kind, r.Owner, r.Year }).IsUnique();
        b.Entity<ManualAsset>().HasMany(a => a.Values).WithOne(v => v.Asset).OnDelete(DeleteBehavior.Cascade);
        b.Entity<ManualAssetValue>().HasIndex(v => new { v.ManualAssetId, v.Date }).IsUnique();
        b.Entity<AppUser>().HasIndex(u => u.UserName).IsUnique();
        b.Entity<ApiToken>(t =>
        {
            t.HasIndex(x => x.TokenHash).IsUnique();
            t.HasOne(x => x.User).WithMany(u => u.Tokens).OnDelete(DeleteBehavior.Cascade);
        });

        // NoAction: deleting a category clears its splits in code.
        b.Entity<TransactionSplit>().HasOne(s => s.Category).WithMany().OnDelete(DeleteBehavior.NoAction);
        // Payers, categories and transactions point at each other; deleting a payer clears the links first (Reimbursements.DeleteAsync).
        b.Entity<Reimburser>().HasOne(r => r.Category).WithMany().OnDelete(DeleteBehavior.NoAction);
        b.Entity<Category>().HasOne(c => c.Reimburser).WithMany().HasForeignKey(c => c.ReimburserId).OnDelete(DeleteBehavior.NoAction);
        b.Entity<Transaction>().HasOne(t => t.Reimburser).WithMany().OnDelete(DeleteBehavior.NoAction);

        b.Entity<StockTrade>().HasIndex(x => new { x.Symbol, x.TradeDate });

        b.Entity<RecurringItem>(r =>
        {
            r.HasIndex(x => new { x.AccountId, x.MerchantKey, x.MoneyIn }).IsUnique();
            r.HasOne(x => x.Account).WithMany().OnDelete(DeleteBehavior.Cascade);
            r.HasOne(x => x.Category).WithMany().OnDelete(DeleteBehavior.SetNull);
        });

        // One budget per category; deleting the category deletes its budget.
        b.Entity<CategoryBudget>(x =>
        {
            x.HasIndex(c => c.CategoryId).IsUnique();
            x.HasOne(c => c.Category).WithMany().OnDelete(DeleteBehavior.Cascade);
        });
    }
}
