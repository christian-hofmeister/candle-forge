using CandleForge.Domain;
using System.Text.RegularExpressions;

namespace CandleForge.Application.Contracts;

public sealed record RestCandlePage(Uri Origin, DateTimeOffset ObservedAt, string ResponseSha256,
    IReadOnlyList<Candle> Candles)
{
    public void Validate(ImportRequest page, SyncProgress expected)
    {
        if (
            page.Provider != MarketProviders.BinanceSpot || 
            page.IntervalSeconds != 60 ||
            page.Start < expected.Start || 
            page.Start > expected.Cursor || 
            (page.End - page.Start).TotalMinutes > 1000 ||
            !Origin.IsAbsoluteUri || 
            Origin.Scheme != "https" || 
            !string.IsNullOrEmpty(Origin.UserInfo) ||
            ObservedAt.Offset != TimeSpan.Zero || 
            page.End > ObservedAt ||
            !Regex.IsMatch(ResponseSha256, "^[0-9a-f]{64}$", RegexOptions.CultureInvariant))
        throw new InvalidDataException("Invalid REST page provenance or progress boundary.");
        
        DateTimeOffset? previous = null;
        foreach (var candle in Candles)
        {
            if (candle.OpenTime < page.Start || candle.OpenTime >= page.End ||
                candle.OpenTime.Ticks % TimeSpan.TicksPerMinute != 0 || previous >= candle.OpenTime)
                throw new InvalidDataException("REST candles must be ordered, unique, completed and inside the selected range.");
            previous = candle.OpenTime;
        }
    }
}
