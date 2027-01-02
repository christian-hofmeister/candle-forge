using CandleForge.Application.Contracts;

namespace CandleForge.Application.Ports;

/// <summary>Administrative metadata and existing persisted progress used during onboarding.</summary>
public interface IMarketSeriesOnboardingStore
{
    // Null evidence explicitly adopts the existing coverage; otherwise insert new evidence without overwriting existing metadata.
    Task<MarketDataSeries> RegisterWithCoverageAsync(MarketSeriesIdentity identity, DateTimeOffset requestedStart,
        MarketSeriesCoverageEvidence? evidence, CancellationToken cancellationToken);

    Task<MarketSeriesPersistedState> ReadStateAsync(MarketSeriesIdentity identity, CancellationToken cancellationToken);

    Task<bool> HasCompletedArchivesAsync(MarketSeriesIdentity identity, DateTimeOffset start, DateTimeOffset end,
        CancellationToken cancellationToken);
}
