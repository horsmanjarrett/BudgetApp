using System.Security.Claims;
using BudgetApp.Services;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Data;

/// <summary>
/// The two databases: your real one, and a demo copy with made-up numbers for showing other people.
/// Both are SQLite files in the data folder (see AppPaths): Budget.db and Budget_Demo.db. No database server is needed.
/// </summary>
public class DbFactories
{
    readonly DbContextOptions<BudgetDb> _real, _demo;

    public DbFactories(IConfiguration config, ILoggerFactory logs)
    {
        Folder = AppPaths.DataFolder(config);
        RealPath = Path.Combine(Folder, AppPaths.RealFile);
        DemoPath = Path.Combine(Folder, AppPaths.DemoFile);
        (_real, _demo) = (Options(RealPath, logs), Options(DemoPath, logs));
    }

    /// <summary>The folder holding the databases (and, by default, backups).</summary>
    public string Folder { get; }
    public string RealPath { get; }
    public string DemoPath { get; }

    public static string ConnectionString(string file) =>
        new SqliteConnectionStringBuilder { DataSource = file, Pooling = true, DefaultTimeout = 30 }.ToString();

    // The app's logger, so EF's warnings (and its queries, when that log level is turned up) show in the app's log.
    static DbContextOptions<BudgetDb> Options(string file, ILoggerFactory logs) =>
        new DbContextOptionsBuilder<BudgetDb>().UseSqlite(ConnectionString(file)).UseLoggerFactory(logs).Options;

    /// <summary>Always the real database: users, sign-in, phone tokens and backups live here.</summary>
    public IDbContextFactory<BudgetDb> Real => new Fixed(_real);
    public IDbContextFactory<BudgetDb> Demo => new Fixed(_demo);

    sealed class Fixed(DbContextOptions<BudgetDb> options) : IDbContextFactory<BudgetDb>
    {
        public BudgetDb CreateDbContext() => new(options);
    }
}

/// <summary>Whether the current visitor signed in with "Show demo data" ticked.</summary>
public class DataMode(IHttpContextAccessor http, IServiceProvider services)
{
    public const string Claim = "data", Demo = "demo";
    bool? _isDemo;

    public bool IsDemo => _isDemo ??= Read();

    bool Read()
    {
        // A normal web request (pages, downloads, the API) carries the signed-in user directly.
        if (http.HttpContext?.User is { Identity.IsAuthenticated: true } user) return user.HasClaim(Claim, Demo);
        // An interactive page keeps the user it started with.
        try
        {
            if (services.GetService<AuthenticationStateProvider>() is { } auth)
            {
                var state = auth.GetAuthenticationStateAsync();
                if (state.IsCompletedSuccessfully) return state.Result.User.HasClaim(Claim, Demo);
            }
        }
        catch (InvalidOperationException) { } // Not an interactive page (e.g. signing in): not demo.
        return false;
    }
}

/// <summary>What pages and services get: the demo database for demo sessions, otherwise the real one.</summary>
public class ModeDbFactory(DbFactories dbs, DataMode mode) : IDbContextFactory<BudgetDb>
{
    public BudgetDb CreateDbContext() => (mode.IsDemo ? dbs.Demo : dbs.Real).CreateDbContext();
}
