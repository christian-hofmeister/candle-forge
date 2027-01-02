using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;
using Microsoft.Extensions.Logging;

namespace CandleForge.Application.UseCases;

/// <summary>
/// Tracks the synchronization of REST data, recording the start and finish of each attempt.
/// </summary>
public sealed class TrackRestSynchronization(SynchronizeRestTail sync, ISyncAttemptStore attempts,
    TimeProvider clock, ILogger<TrackRestSynchronization> logger)
{
    /// <summary>
    /// Executes the synchronization process for the specified instrument, optionally using a bootstrap timestamp.
    /// Records the start and finish of the synchronization attempt.
    /// </summary>
    /// <param name="instrument">The instrument to synchronize.</param>
    /// <param name="bootstrap">An optional bootstrap timestamp for the synchronization.</param>
    /// <param name="cancellationToken">A cancellation token for the operation.</param>
    /// <returns>The result of the synchronization attempt.</returns>
    public Task<SyncResult> ExecuteAsync(string instrument, DateTimeOffset? bootstrap, CancellationToken cancellationToken) =>
        ExecuteTrackedAsync(instrument, bootstrap, null, cancellationToken);

    internal Task<SyncResult> ExecuteScheduledAsync(string instrument, DateTimeOffset cutoff, CancellationToken cancellationToken) =>
        ExecuteTrackedAsync(instrument, null, cutoff, cancellationToken);

    private async Task<SyncResult> ExecuteTrackedAsync(string instrument, DateTimeOffset? bootstrap,
        DateTimeOffset? scheduledCutoff, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var end = new DateTimeOffset(now.UtcTicks / TimeSpan.TicksPerMinute * TimeSpan.TicksPerMinute, TimeSpan.Zero);
        _ = new ImportRequest(instrument, 60, end.AddMinutes(-1), end, MarketProviders.BinanceSpot);
        var id = Guid.NewGuid();
        await attempts.StartAsync(id, instrument, now, cancellationToken);
        var outcome = "Failed";
        try
        {
            var result = scheduledCutoff is { } cutoff
                ? await sync.ExecuteScheduledAsync(instrument, cutoff, cancellationToken)
                : await sync.ExecuteAsync(instrument, bootstrap, cancellationToken);
            outcome = result.MissingIntervals > 0 ? "Unresolved" : "Succeeded";
            return result;
        }
        finally
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try
            {
                await attempts.FinishAsync(id, outcome, clock.GetUtcNow(), timeout.Token);
            }
            catch (Exception exception) when (outcome == "Failed")
            {
                logger.LogWarning("Could not finalize failed sync attempt {AttemptId} ({ErrorType}).", id, exception.GetType().Name);
            }
        }
    }
}
