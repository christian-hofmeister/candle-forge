namespace CandleForge.Application.Contracts;

/// <summary>
public sealed record MaintenanceAttemptResult(
    MarketSeriesIdentity Identity, 
    Guid AttemptId, 
    DateTimeOffset StartedAt, 
    DateTimeOffset FinishedAt, 
    MaintenanceExecutionResult Execution)
{
    public TimeSpan Duration => FinishedAt - StartedAt;
}
