using System.Text.RegularExpressions;

namespace CandleForge.Application.Contracts;

public sealed record ImportRequest
{
    public string Provider { get; }
    public string Instrument { get; }
    public int IntervalSeconds { get; }
    public DateTimeOffset Start { get; }
    public DateTimeOffset End { get; }

    public ImportRequest(
        string instrument, 
        int intervalSeconds, 
        DateTimeOffset start, 
        DateTimeOffset end, 
        string provider = MarketProviders.Coinbase )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instrument);
        var pattern = provider switch
        {
            MarketProviders.Coinbase => @"^[A-Z0-9]+-[A-Z0-9]+\z",
            MarketProviders.BinanceSpot => @"^[A-Z0-9]{2,}\z",
            _ => throw new ArgumentException("Unsupported market data provider.", nameof(provider))
        };
        if (!Regex.IsMatch(instrument, pattern, RegexOptions.CultureInvariant))
            throw new ArgumentException("Instrument must match the provider: Coinbase BTC-EUR or Binance Spot BTCUSDT.");
        if (intervalSeconds is not (60 or 300 or 900 or 1800 or 3600 or 7200 or 14400 or 21600 or 86400))
            throw new ArgumentException("Unsupported candle interval.");
        if (start.Offset != TimeSpan.Zero || end.Offset != TimeSpan.Zero || start >= end)
            throw new ArgumentException("Use a nonempty UTC range [start, end).");
        if (start.Ticks % (intervalSeconds * TimeSpan.TicksPerSecond) != 0 ||
            end.Ticks % (intervalSeconds * TimeSpan.TicksPerSecond) != 0)
            throw new ArgumentException("Time boundaries must align with the candle interval.");
        Provider = provider;
        Instrument = instrument;
        IntervalSeconds = intervalSeconds;
        Start = start;
        End = end;
    }
}
