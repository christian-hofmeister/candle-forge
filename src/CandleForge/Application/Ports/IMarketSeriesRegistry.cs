using CandleForge.Application.Contracts;

namespace CandleForge.Application.Ports;

/// <summary>
/// Defines the contract for a market series registry, including registration, lookup, listing, and updating of market data series.
/// </summary>
public interface IMarketSeriesRegistry
{
    Task<MarketDataSeries> RegisterAsync(MarketSeriesIdentity identity, DateTimeOffset requestedStart,
        CancellationToken cancellationToken);

    Task<MarketDataSeries?> FindAsync(MarketSeriesIdentity identity, CancellationToken cancellationToken);

    Task<IReadOnlyList<MarketDataSeries>> ListAsync(CancellationToken cancellationToken);

    // The application must establish readiness from persisted market data before saving it.
    Task<MarketDataSeries> UpdateAsync(MarketDataSeries series, CancellationToken cancellationToken);
}
