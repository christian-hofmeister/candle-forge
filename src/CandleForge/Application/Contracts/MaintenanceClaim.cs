namespace CandleForge.Application.Contracts;

/// <summary>
/// Represents a claim for maintenance on a specific market data series, including progress and timing information.
/// </summary>
public sealed record MaintenanceClaim(
    MarketDataSeries Series, 
    SyncProgress? SyncProgress,
    Guid AttemptId, 
    DateTimeOffset StartedAt);
