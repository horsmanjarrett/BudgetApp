using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.Protected;

namespace BudgetApp.Tests;

/// <summary>Stock prices from Yahoo, with the web mocked out (no network) and a test database for saved prices.</summary>
public class PriceServiceTests : IDisposable
{
    readonly TestDb _db = new();
    readonly Mock<HttpMessageHandler> _web = new(MockBehavior.Strict);
    readonly Mock<ILogger<PriceService>> _log = new();
    readonly PriceService _prices;

    public PriceServiceTests() =>
        _prices = new PriceService(new HttpClient(_web.Object) { BaseAddress = new Uri("https://query1.finance.yahoo.com/") }, _db.Factory.Object, _log.Object);

    public void Dispose() => _db.Dispose();

    static string Quote(decimal price, string currency) =>
        $$$"""{"chart":{"result":[{"meta":{"regularMarketPrice":{{{price}}},"currency":"{{{currency}}}","regularMarketTime":1792000000}}]}}""";

    /// <summary>Answers requests whose URL contains <paramref name="symbol"/> with this status and body.</summary>
    void Answer(string symbol, HttpStatusCode status, string body = "") =>
        _web.Protected().Setup<Task<HttpResponseMessage>>("SendAsync",
                ItExpr.Is<HttpRequestMessage>(r => r.RequestUri!.ToString().Contains(Uri.EscapeDataString(symbol) + "?")), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(() => new HttpResponseMessage(status) { Content = new StringContent(body) });

    void VerifyWarning(Times times) => _log.Verify(l => l.Log(LogLevel.Warning, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(),
        It.IsAny<Exception?>(), It.IsAny<Func<It.IsAnyType, Exception?, string>>()), times);

    [Fact]
    public async Task Reads_the_price_and_currency()
    {
        Answer("RY.TO", HttpStatusCode.OK, Quote(181.25m, "CAD"));
        var q = await _prices.FetchAsync("RY.TO");
        Assert.Equal((181.25m, "CAD"), (q!.Price, q.Currency));
        VerifyWarning(Times.Never());
    }

    [Fact]
    public async Task An_unknown_symbol_gives_no_price()
    {
        Answer("NOPE", HttpStatusCode.NotFound);
        Assert.Null(await _prices.FetchAsync("NOPE"));
    }

    [Fact]
    public async Task A_garbled_answer_gives_no_price_and_logs_a_warning()
    {
        Answer("BAD", HttpStatusCode.OK, "{not json");
        Assert.Null(await _prices.FetchAsync("BAD"));
        VerifyWarning(Times.Once());
    }

    [Fact]
    public async Task A_network_failure_gives_no_price_and_logs_a_warning()
    {
        _web.Protected().Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("offline"));
        Assert.Null(await _prices.FetchAsync("RY.TO"));
        VerifyWarning(Times.Once());
    }

    [Fact]
    public async Task Refresh_saves_new_prices_updates_old_ones_and_lists_failures()
    {
        _db.Add(new SymbolPrice { Symbol = "RY.TO", Price = 150, Source = "Manual", AsOf = new(2026, 1, 1) });
        Answer("RY.TO", HttpStatusCode.OK, Quote(181.25m, "CAD"));
        Answer("AAPL", HttpStatusCode.OK, Quote(230.10m, "USD"));
        Answer("NOPE", HttpStatusCode.NotFound);

        var result = await _prices.RefreshAsync(["RY.TO", "AAPL", "NOPE", "aapl"]);

        Assert.Equal(2, result.Updated);
        Assert.Equal(["NOPE"], result.Failed);
        await using var db = _db.New();
        var saved = await db.SymbolPrices.OrderBy(p => p.Symbol).ToListAsync();
        Assert.Equal([("AAPL", 230.10m, "USD", "Yahoo"), ("RY.TO", 181.25m, "CAD", "Yahoo")], saved.Select(p => (p.Symbol, p.Price, p.Currency!, p.Source)));
    }

    [Fact]
    public async Task Monthly_closes_are_fetched_once_then_kept()
    {
        var symbol = "CACHE" + Guid.NewGuid().ToString("N")[..6];   // the cache is shared by every PriceService
        var sep = new DateTimeOffset(2026, 9, 1, 4, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        var oct = new DateTimeOffset(2026, 10, 1, 4, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        Answer(symbol, HttpStatusCode.OK, $$$"""{"chart":{"result":[{"timestamp":[{{{sep}}},{{{oct}}}],"indicators":{"quote":[{"close":[50.5,null]}]}}]}}""");

        var first = await _prices.MonthlyClosesAsync(symbol);
        var second = await _prices.MonthlyClosesAsync(symbol);

        Assert.Equal(new Dictionary<(int, int), decimal> { [(2026, 9)] = 50.5m }, first);
        Assert.Same(first, second);
        _web.Protected().Verify("SendAsync", Times.Once(), ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>());
    }
}
