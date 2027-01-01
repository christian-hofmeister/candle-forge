namespace CandleForge.Application.Contracts;

/// <summary>
/// Represents the operations that can be performed on a market series, including synchronization, verification, repair, and status checks.
/// </summary>
public sealed record MarketSeriesOperations(bool Sync = true, bool Verify = true, bool Repair = true, bool Status = true);
