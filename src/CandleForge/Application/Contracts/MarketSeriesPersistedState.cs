namespace CandleForge.Application.Contracts;

public sealed record MarketSeriesPersistedState(MarketCoverage? Coverage, SyncProgress? Sync);
