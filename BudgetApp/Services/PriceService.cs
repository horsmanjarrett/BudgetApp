using System.Text.Json;
using BudgetApp.Data;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Services;

public record PriceQuote(string Symbol, decimal Price, string? Currency, DateTime MarketTime);
public record RefreshResult(int Updated, List<string> Failed);

/// <summary>
/// Latest prices from Yahoo Finance's public chart endpoint (no API key; quotes may be delayed ~15 min).
/// Symbols use Yahoo's format: RY.TO for the TSX, AAPL for US listings.
/// </summary>
public class PriceService(HttpClient http, IDbContextFactory<BudgetDb> factory, ILogger<PriceService> log)
{
    public async Task<PriceQuote?> FetchAsync(string symbol, CancellationToken ct = default)
    {
        try
        {
            using var resp = await http.GetAsync($"v8/finance/chart/{Uri.EscapeDataString(symbol)}?range=1d&interval=1d", ct);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            if (!doc.RootElement.TryGetProperty("chart", out var chart)
                || !chart.TryGetProperty("result", out var result)
                || result.ValueKind != JsonValueKind.Array || result.GetArrayLength() == 0) return null;

            var meta = result[0].GetProperty("meta");
            if (!meta.TryGetProperty("regularMarketPrice", out var p) || p.ValueKind != JsonValueKind.Number) return null;
            var currency = meta.TryGetProperty("currency", out var c) ? c.GetString() : null;
            var time = meta.TryGetProperty("regularMarketTime", out var t) && t.ValueKind == JsonValueKind.Number
                ? DateTimeOffset.FromUnixTimeSeconds(t.GetInt64()).LocalDateTime
                : DateTime.Now;
            return new PriceQuote(symbol, p.GetDecimal(), currency, time);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException)
        {
            log.LogWarning(ex, "Price lookup failed for {Symbol}", symbol);
            return null;
        }
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime At, Dictionary<(int Year, int Month), decimal> Closes)> MonthlyCache = new();

    /// <summary>
    /// Month-end closing prices for the last 10 years, by (year, month); kept for 12 hours. Empty if Yahoo can't be
    /// reached or doesn't know the symbol (callers fall back to trade prices).
    /// </summary>
    public async Task<Dictionary<(int Year, int Month), decimal>> MonthlyClosesAsync(string symbol, CancellationToken ct = default)
    {
        if (MonthlyCache.TryGetValue(symbol, out var hit) && hit.At > DateTime.Now.AddHours(-12)) return hit.Closes;
        var closes = new Dictionary<(int, int), decimal>();
        try
        {
            using var resp = await http.GetAsync($"v8/finance/chart/{Uri.EscapeDataString(symbol)}?range=10y&interval=1mo", ct);
            if (!resp.IsSuccessStatusCode) return closes;
            using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            var result = doc.RootElement.GetProperty("chart").GetProperty("result")[0];
            var times = result.GetProperty("timestamp");
            var close = result.GetProperty("indicators").GetProperty("quote")[0].GetProperty("close");
            for (var i = 0; i < times.GetArrayLength() && i < close.GetArrayLength(); i++)
            {
                if (close[i].ValueKind != JsonValueKind.Number) continue;
                // Monthly bars are stamped at the start of the month; the close is that month's last price.
                var d = DateTimeOffset.FromUnixTimeSeconds(times[i].GetInt64()).UtcDateTime.AddDays(1);
                closes[(d.Year, d.Month)] = Math.Round(close[i].GetDecimal(), 4);
            }
            MonthlyCache[symbol] = (DateTime.Now, closes);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
        {
            log.LogWarning(ex, "Price history lookup failed for {Symbol}", symbol);
        }
        return closes;
    }

    public async Task<RefreshResult> RefreshAsync(IEnumerable<string> symbols, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await RefreshAsync(db, symbols, ct);
    }

    /// <summary>Fetches the latest price of every symbol you hold, into the given database (used at startup for both databases).</summary>
    public async Task<RefreshResult> RefreshHeldAsync(BudgetDb db, CancellationToken ct = default)
    {
        var symbols = (await db.StockTrades.AsNoTracking().ToListAsync(ct))
            .GroupBy(t => t.Symbol).Where(g => g.Sum(t => t.Side == TradeSide.Buy ? t.Quantity : -t.Quantity) > 0.000001m).Select(g => g.Key).ToList();
        return symbols.Count == 0 ? new RefreshResult(0, []) : await RefreshAsync(db, symbols, ct);
    }

    public async Task<RefreshResult> RefreshAsync(BudgetDb db, IEnumerable<string> symbols, CancellationToken ct = default)
    {
        var list = symbols.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var quotes = await Task.WhenAll(list.Select(s => FetchAsync(s, ct)));

        var existing = await db.SymbolPrices.Where(p => list.Contains(p.Symbol)).ToDictionaryAsync(p => p.Symbol, ct);
        var failed = new List<string>();
        for (int i = 0; i < list.Count; i++)
        {
            if (quotes[i] is not { } q) { failed.Add(list[i]); continue; }
            if (!existing.TryGetValue(list[i], out var row))
                db.SymbolPrices.Add(row = new SymbolPrice { Symbol = list[i] });
            row.Price = q.Price;
            row.Currency = q.Currency;
            row.AsOf = DateOnly.FromDateTime(q.MarketTime);
            row.Source = "Yahoo";
            row.UpdatedAt = DateTime.Now;
        }
        await db.SaveChangesAsync(ct);
        return new RefreshResult(list.Count - failed.Count, failed);
    }
}
