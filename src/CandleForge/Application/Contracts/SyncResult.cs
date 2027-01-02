namespace CandleForge.Application.Contracts;

public sealed record SyncResult(Guid RunId, int Pages, long Candles, long MissingIntervals, DateTimeOffset Cutoff)
{
    internal MaintenanceScope? EvaluatedScope { get; init; }

    public int ExitCode => MissingIntervals > 0 ? 3 : Pages == 0 ? 2 : 0;
}
