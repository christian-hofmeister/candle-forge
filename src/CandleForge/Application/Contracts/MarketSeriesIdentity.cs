namespace CandleForge.Application.Contracts;

/// <summary>
/// Represents the identity of a market series, including the provider, instrument, and interval.
/// </summary>
public sealed record MarketSeriesIdentity
{
    public string Provider { get; }
    public string Instrument { get; }
    public int IntervalSeconds { get; }


    /// <summary>
    /// Initializes a new instance of the <see cref="MarketSeriesIdentity"/> class with the specified instrument, provider, and interval.
    /// </summary>
    /// <param name="instrument">The instrument identifier.</param>
    /// <param name="provider">The market data provider. Defaults to Binance Spot.</param>
    /// <param name="intervalSeconds">The interval in seconds. Defaults to 60.</param>
    /// <exception cref="ArgumentException">Thrown if the provider or interval is not supported.</exception>
    public MarketSeriesIdentity(string instrument, string provider = MarketProviders.BinanceSpot, int intervalSeconds = 60)
    {
        if (provider != MarketProviders.BinanceSpot || intervalSeconds != 60)
            throw new ArgumentException("The market series registry currently supports Binance Spot one-minute candles.");
        _ = new ImportRequest(instrument, intervalSeconds, DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch.AddMinutes(1), provider);
        Provider = provider;
        Instrument = instrument;
        IntervalSeconds = intervalSeconds;
    }

    public void ValidateBaseline(DateTimeOffset start)
    {
        if (start < DateTimeOffset.UnixEpoch || start.Offset != TimeSpan.Zero ||
            start.Ticks % TimeSpan.TicksPerMinute != 0)
            throw new ArgumentException("The historical baseline must be an aligned UTC minute from 1970 onward.");
    }
}
