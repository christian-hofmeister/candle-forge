namespace CandleForge.Application.Contracts;

/// <summary>
public sealed record MarketDataSeries(MarketSeriesIdentity Identity, DateTimeOffset RequestedStart,
    bool Enabled, MarketSeriesOperations Operations, MarketSeriesReadiness? Readiness,
    long Revision, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    public bool IsReady => Readiness is not null;
}
