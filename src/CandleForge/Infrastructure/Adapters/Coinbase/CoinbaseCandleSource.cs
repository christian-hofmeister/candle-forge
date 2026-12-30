using System.Globalization;
using System.Net;
using System.Text.Json;
using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;
using CandleForge.Domain;

namespace CandleForge.Infrastructure.Adapters.Coinbase;

public sealed class CoinbaseCandleSource(HttpClient client, TimeProvider timeProvider) : ICandleSource
{
    public async Task<IReadOnlyList<Candle>> FetchAsync(ImportRequest request, DateTimeOffset start,
        DateTimeOffset end, CancellationToken cancellationToken)
    {
        if (request.Provider != MarketProviders.Coinbase)
            throw new ArgumentException("The Coinbase source only supports coinbase-advanced requests. Binance imports are not implemented yet.", nameof(request));
        var granularity = request.IntervalSeconds switch
        {
            60 => "ONE_MINUTE", 300 => "FIVE_MINUTE", 900 => "FIFTEEN_MINUTE", 1800 => "THIRTY_MINUTE",
            3600 => "ONE_HOUR", 7200 => "TWO_HOUR", 14400 => "FOUR_HOUR", 21600 => "SIX_HOUR",
            86400 => "ONE_DAY", _ => throw new ArgumentException("Unsupported interval.")
        };
        var path = FormattableString.Invariant(
            $"api/v3/brokerage/market/products/{request.Instrument}/candles?start={start.ToUnixTimeSeconds()}&end={end.ToUnixTimeSeconds()}&granularity={granularity}&limit=350");

        for (var attempt = 0; ; attempt++)
        {
            // A single sequential importer stays comfortably below public rate limits.
            await Task.Delay(TimeSpan.FromMilliseconds(250), timeProvider, cancellationToken);
            HttpResponseMessage response;
            try
            {
                response = await client.GetAsync(path, cancellationToken);
            }
            catch (HttpRequestException) when (attempt < 3)
            {
                await Task.Delay(TimeSpan.FromSeconds(1 << attempt), timeProvider, cancellationToken);
                continue;
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested && attempt < 3)
            {
                await Task.Delay(TimeSpan.FromSeconds(1 << attempt), timeProvider, cancellationToken);
                continue;
            }

            using (response)
            {
                if (response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500)
                {
                    if (attempt >= 3) response.EnsureSuccessStatusCode();
                    var delay = response.Headers.RetryAfter?.Delta ??
                        (response.Headers.RetryAfter?.Date - timeProvider.GetUtcNow()) ??
                        TimeSpan.FromSeconds(1 << attempt);
                    // Stop instead of retrying earlier than a long provider-requested delay.
                    if (delay > TimeSpan.FromMinutes(1))
                        throw new HttpRequestException("Coinbase requested a retry delay longer than one minute. Retry the import later.");
                    await Task.Delay(delay < TimeSpan.Zero ? TimeSpan.Zero : delay, timeProvider, cancellationToken);
                    continue;
                }
                response.EnsureSuccessStatusCode();
                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
                var rows = document.RootElement.GetProperty("candles");
                if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() > 350)
                    throw new InvalidDataException("Invalid Coinbase candle response.");
                return rows.EnumerateArray().Select(row => new Candle(
                    DateTimeOffset.FromUnixTimeSeconds(long.Parse(row.GetProperty("start").GetString()!, CultureInfo.InvariantCulture)),
                    ReadDecimal(row, "open"), ReadDecimal(row, "high"), ReadDecimal(row, "low"),
                    ReadDecimal(row, "close"), ReadDecimal(row, "volume"))).ToArray();
            }
        }
    }

    private static decimal ReadDecimal(JsonElement row, string name) =>
        decimal.Parse(row.GetProperty(name).GetString()!, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture);
}
