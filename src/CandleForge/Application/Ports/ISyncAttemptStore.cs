namespace CandleForge.Application.Ports;

/// <summary>
/// Represents a store for tracking the start and finish of synchronization attempts.
/// </summary>
public interface ISyncAttemptStore
{
    Task StartAsync(Guid id, string instrument, DateTimeOffset startedAt, CancellationToken cancellationToken);
    Task FinishAsync(Guid id, string outcome, DateTimeOffset finishedAt, CancellationToken cancellationToken);
}
