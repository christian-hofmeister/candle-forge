using CandleForge.Application.Contracts;

namespace CandleForge.Application.Ports;

/// <summary>Metadata access is valid only for the operation currently owned by its lease.</summary>
public interface IMarketMaintenanceStore
{
    /// <summary>
    /// Recovers any interrupted maintenance attempts that were in progress as of the specified time.
    /// </summary>
    /// <param name="now">The current time used to determine which attempts were interrupted.</param>
    /// <param name="cancellationToken">A token to monitor for cancellation requests.</param>
    /// <returns>A task representing the asynchronous operation, containing the number of recovered attempts.</returns>
    Task<int> RecoverInterruptedAsync(DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>
    /// Selects market series that are eligible for maintenance.
    /// </summary>
    /// <param name="cancellationToken">A token to monitor for cancellation requests.</param>
    /// <returns>A task representing the asynchronous operation, containing the list of eligible market series identities.</returns>
    Task<IReadOnlyList<MarketSeriesIdentity>> SelectEligibleAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Attempts to claim a maintenance operation for the specified market series.
    /// </summary>
    /// <param name="identity">The identity of the market series.</param>
    /// <param name="attemptId">The unique identifier for the maintenance attempt.</param>
    /// <param name="startedAt">The time when the maintenance attempt started.</param>
    /// <param name="cancellationToken">A token to monitor for cancellation requests.</param>
    /// <returns>A task representing the asynchronous operation, containing the maintenance claim if successful, or null otherwise.</returns>
    Task<MaintenanceClaim?> TryClaimAsync(MarketSeriesIdentity identity, Guid attemptId, DateTimeOffset startedAt,
        CancellationToken cancellationToken);

    /// <summary>
    /// Completes the specified maintenance claim with the given result.
    /// </summary>
    /// <param name="claim">The maintenance claim to complete.</param>
    /// <param name="result">The result of the maintenance execution.</param>
    /// <param name="finishedAt">The time when the maintenance attempt finished.</param>
    /// <param name="cancellationToken">A token to monitor for cancellation requests.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    Task CompleteAsync(MaintenanceClaim claim, MaintenanceExecutionResult result, DateTimeOffset finishedAt,
        CancellationToken cancellationToken);
}
