using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace BudgetApp.Tests;

/// <summary>Which database a visitor gets: the real one, or the demo one when they signed in with demo data.</summary>
public class DataModeTests
{
    static ClaimsPrincipal User(bool demo) => new(new ClaimsIdentity(
        demo ? [new Claim(ClaimTypes.Name, "pat"), new Claim(DataMode.Claim, DataMode.Demo)] : [new Claim(ClaimTypes.Name, "pat")], "Cookies"));

    static Mock<IHttpContextAccessor> Request(ClaimsPrincipal? user)
    {
        var http = new Mock<IHttpContextAccessor>();
        http.Setup(h => h.HttpContext).Returns(user is null ? null : new DefaultHttpContext { User = user });
        return http;
    }

    /// <summary>An interactive page: no HTTP request, but a signed-in user from the authentication state.</summary>
    static (Mock<IServiceProvider> Services, Mock<AuthenticationStateProvider> Auth) LivePage(ClaimsPrincipal user)
    {
        var auth = new Mock<AuthenticationStateProvider>();
        auth.Setup(a => a.GetAuthenticationStateAsync()).ReturnsAsync(new AuthenticationState(user));
        var services = new Mock<IServiceProvider>();
        services.Setup(s => s.GetService(typeof(AuthenticationStateProvider))).Returns(auth.Object);
        return (services, auth);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_web_request_uses_the_signed_in_users_choice(bool demo)
    {
        var services = new Mock<IServiceProvider>(MockBehavior.Strict);
        Assert.Equal(demo, new DataMode(Request(User(demo)).Object, services.Object).IsDemo);
        services.VerifyNoOtherCalls();   // the request alone is enough
    }

    [Fact]
    public void An_interactive_page_uses_the_user_it_started_with_and_asks_only_once()
    {
        var (services, auth) = LivePage(User(demo: true));
        var mode = new DataMode(Request(null).Object, services.Object);

        Assert.True(mode.IsDemo);
        Assert.True(mode.IsDemo);
        auth.Verify(a => a.GetAuthenticationStateAsync(), Times.Once);
    }

    [Fact]
    public void Signing_in_without_a_page_or_user_is_never_demo()
    {
        var services = new Mock<IServiceProvider>();
        services.Setup(s => s.GetService(typeof(AuthenticationStateProvider))).Throws<InvalidOperationException>();
        Assert.False(new DataMode(Request(null).Object, services.Object).IsDemo);
    }

    [Theory]
    [InlineData(true, "Budget_Demo.db")]
    [InlineData(false, "Budget.db")]
    public void The_factory_opens_the_database_for_the_mode(bool demo, string database)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DataFolder"] = Path.Combine(Path.GetTempPath(), "BudgetAppTests"),
        }).Build();
        var factory = new ModeDbFactory(new DbFactories(config, NullLoggerFactory.Instance), new DataMode(Request(User(demo)).Object, Mock.Of<IServiceProvider>()));

        using var db = factory.CreateDbContext();   // only builds the connection string; nothing connects
        Assert.Equal(database, Path.GetFileName(new SqliteConnectionStringBuilder(db.Database.GetConnectionString()).DataSource));
    }

    [Fact]
    public void Without_a_data_folder_setting_the_databases_go_in_the_users_app_data()
    {
        var dbs = new DbFactories(new ConfigurationBuilder().Build(), NullLoggerFactory.Instance);
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BudgetApp"), dbs.Folder);
        Assert.Equal(Path.Combine(dbs.Folder, "Budget.db"), dbs.RealPath);
    }
}
