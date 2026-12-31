using System.Security.Cryptography;
using System.Text.Json;
using CandleForge.Application.Configuration;
using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;
using CandleForge.Domain;
using Microsoft.Extensions.Options;

namespace CandleForge.Infrastructure.Adapters.Binance;

public sealed class BinanceRestCandleSource(HttpClient client, TimeProvider time, IOptions<RestSyncOptions> settings) : IRestCandleSource
{
    public Task<RestCandlePage> FetchAsync(ImportRequest page, CancellationToken cancellationToken) =>
        FetchAsync(page, false, cancellationToken);

    public Task<RestCandlePage> FetchForAnomalyRepairAsync(ImportRequest page, CancellationToken cancellationToken) =>
        FetchAsync(page, true, cancellationToken);

    private async Task<RestCandlePage> FetchAsync(ImportRequest page, bool skipTimingAnomalies, CancellationToken cancellationToken)
    {
        var options = settings.Value;
        if (!options.IsValid() || page.Provider != MarketProviders.BinanceSpot || page.IntervalSeconds != 60 || page.Start < DateTimeOffset.UnixEpoch ||
            (page.End - page.Start).TotalMinutes > 1000 || page.End > time.GetUtcNow())
            throw new ArgumentException("REST requests require a completed Binance one-minute range of at most 1000 minutes.");
        // REST uses milliseconds explicitly. endTime is inclusive; Application end is exclusive.
        var origin = new Uri(FormattableString.Invariant($"https://api.binance.com/api/v3/klines?symbol={page.Instrument}&interval=1m&startTime={page.Start.ToUnixTimeMilliseconds()}&endTime={page.End.ToUnixTimeMilliseconds() - 1}&limit=1000&timeZone=0"));
        for (int attempt = 1; ; attempt++)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30), time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, origin);
                request.Headers.Add("X-MBX-TIME-UNIT", "MILLISECOND");
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token);
                if (((int)response.StatusCode is 418 or 429 or >= 500) && attempt < options.MaxAttempts) continue;
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength > 1024 * 1024)
                    throw new InvalidDataException("REST response exceeds one MiB.");
                await using var stream = await response.Content.ReadAsStreamAsync(linked.Token);
                using var bytes = new MemoryStream();
                var buffer = new byte[16384];
                int read;
                while ((read = await stream.ReadAsync(buffer, linked.Token)) != 0)
                {
                    if (bytes.Length + read > 1024 * 1024) throw new InvalidDataException("REST response exceeds one MiB.");
                    bytes.Write(buffer, 0, read);
                }
                var content = bytes.ToArray();
                using var document = JsonDocument.Parse(content, new JsonDocumentOptions { MaxDepth = 8 });
                var rows = document.RootElement;
                if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() > 1000)
                    throw new InvalidDataException("Invalid REST kline response shape.");
                var candles = new List<Candle>();
                RestRecord? previous = null;
                foreach (var row in rows.EnumerateArray())
                {
                    if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() != 12)
                        throw new InvalidDataException("A REST kline must contain twelve fields.");
                    var open = DateTimeOffset.FromUnixTimeMilliseconds(row[0].GetInt64());
                    var close = row[6].GetInt64();
                    var next = open.AddMinutes(1).ToUnixTimeMilliseconds();
                    var timingValid = open.Ticks % TimeSpan.TicksPerMinute == 0 &&
                        (close == next - 1 || skipTimingAnomalies && close == next);
                    if (!timingValid && !skipTimingAnomalies)
                        throw new InvalidDataException("REST timestamps must describe an aligned millisecond minute.");
                    var candle = new Candle(open, ReadDecimal(row[1]), ReadDecimal(row[2]), ReadDecimal(row[3]), ReadDecimal(row[4]), ReadDecimal(row[5]));
                    var record = new RestRecord(candle, close, ReadDecimal(row[7]), row[8].GetInt64(), ReadDecimal(row[9]), ReadDecimal(row[10]), ReadDecimal(row[11]));
                    if (record.Trades < 0) throw new InvalidDataException("REST trade count cannot be negative.");
                    if (previous is not null && (open < previous.Candle.OpenTime || open == previous.Candle.OpenTime && record != previous))
                        throw new InvalidDataException("REST records are out of order or conflicting duplicates.");
                    if (previous?.Candle.OpenTime == open) continue;
                    previous = record;
                    // A provider may include boundary overlap or the current forming candle.
                    if (!timingValid || open < page.Start || open >= page.End) continue;
                    candles.Add(candle);
                }
                return new(origin, time.GetUtcNow(), Convert.ToHexStringLower(SHA256.HashData(content)), candles);
            }
            catch (HttpRequestException exception) when (exception.StatusCode is null && attempt < options.MaxAttempts) { }
            catch (IOException) when (attempt < options.MaxAttempts) { }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && attempt < options.MaxAttempts) { }
        }
    }

    private static decimal ReadDecimal(JsonElement value) => BinanceDecimal.Parse(value.GetString()!);
    private sealed record RestRecord(Candle Candle, long CloseTime, decimal QuoteVolume, long Trades, decimal TakerBase, decimal TakerQuote, decimal Ignore);
}
