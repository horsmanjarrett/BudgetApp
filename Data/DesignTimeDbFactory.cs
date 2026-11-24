using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace BudgetApp.Data;

/// <summary>Lets "dotnet ef migrations add" create the database context without starting the web app.</summary>
public class DesignTimeDbFactory : IDesignTimeDbContextFactory<BudgetDb>
{
    public BudgetDb CreateDbContext(string[] args)
    {
        // Only used to work out schema changes; the file is never written.
        return new BudgetDb(new DbContextOptionsBuilder<BudgetDb>().UseSqlite("Data Source=design-time.db").Options);
    }
}
