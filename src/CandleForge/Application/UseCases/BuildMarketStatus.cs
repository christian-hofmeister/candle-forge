using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;

namespace CandleForge.Application.UseCases;

/// <summary>
/// Builds a market status report based on historical data and verification.
/// </summary>
public sealed class BuildMarketStatus(IMarketStatusReader reader, TimeProvider clock)
{
    /// <summary>
    /// Executes the process of building a market status report for the specified provider, instrument, and interval within the given time range.    /// </summary>
    /// <param name="provider"></param>
    /// <param name="instrument"></param>
    /// <param name="interval"></param>
    /// <param name="start"></param>
    /// <param name="end"></param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    /// <exception cref="ArgumentException"></exception>
    public async Task<MarketStatusReport> ExecuteAsync(string provider, string instrument, int interval,
        DateTimeOffset? start, DateTimeOffset? end, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var ticks = interval * TimeSpan.TicksPerSecond;
        if (ticks <= 0) throw new ArgumentException("Invalid interval.");
        var cutoff = new DateTimeOffset(now.UtcTicks / ticks * ticks, TimeSpan.Zero);
        var request = new ImportRequest(instrument, interval, start ?? cutoff.AddTicks(-ticks), end ?? cutoff, provider);
        if (request.End > cutoff) throw new ArgumentException("Status requires completed intervals.");
        var (scope, metadata, snapshot) = await reader.OpenStatusAsync(request, cutoff, start is null, cancellationToken);
        await using var ownedSnapshot = snapshot;
        var verification = await VerifyHistoricalData.VerifySnapshotAsync(scope, snapshot, now, cancellationToken);
        return new(verification, metadata);
    }
}
