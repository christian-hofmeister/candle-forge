using CandleForge.Application.Configuration;
using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CandleForge.Application.UseCases;

public sealed class SynchronizeRestTail(IMarketWriterLock writer, IRestCandleSource source,
    TimeProvider time, IOptions<RestSyncOptions> settings, ILogger<SynchronizeRestTail> logger)
{
    public Task<SyncResult> ExecuteAsync(string instrument, DateTimeOffset? bootstrap, CancellationToken cancellationToken) =>
        ExecuteCoreAsync(instrument, bootstrap, null, cancellationToken);

    internal Task<SyncResult> ExecuteScheduledAsync(string instrument, DateTimeOffset cutoff, CancellationToken cancellationToken) =>
        ExecuteCoreAsync(instrument, null, cutoff, cancellationToken);

    private async Task<SyncResult> ExecuteCoreAsync(string instrument, DateTimeOffset? bootstrap,
        DateTimeOffset? scheduledCutoff, CancellationToken cancellationToken)
    {
        var options = settings.Value;
        if (!options.IsValid()) throw new ArgumentException("Invalid RestSync settings.");
        var now = time.GetUtcNow();
        var currentCutoff = new DateTimeOffset(now.UtcTicks - now.UtcTicks % TimeSpan.TicksPerMinute, TimeSpan.Zero);
        var cutoff = scheduledCutoff ?? currentCutoff;
        if (cutoff > currentCutoff) throw new InvalidOperationException("Scheduled cutoff is ahead of the current completed cutoff.");
        // Scheduled work requires existing progress; never initialize from the global fallback.
        var initial = scheduledCutoff is null ? bootstrap ?? options.BootstrapStart : null;
        if (initial is not null && (initial < DateTimeOffset.UnixEpoch || initial.Value.Offset != TimeSpan.Zero || initial.Value.Ticks % TimeSpan.TicksPerMinute != 0 || initial >= cutoff))
            throw new ArgumentException("Bootstrap must be an aligned UTC minute before the completed-minute cutoff.");
        var market = new ImportRequest(instrument, 60, initial ?? cutoff.AddMinutes(-1), cutoff, MarketProviders.BinanceSpot);
        await using var lease = await writer.AcquireAsync(market, cancellationToken);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lease.OwnershipLost);
        var token = linked.Token;
        var progress = await lease.Sync.LoadAsync(market, initial, token);
        var runId = Guid.NewGuid();
        var latestCutoff = scheduledCutoff is null ? cutoff : time.GetUtcNow();
        latestCutoff = latestCutoff.AddTicks(-(latestCutoff.UtcTicks % TimeSpan.TicksPerMinute));
        if (progress.Cursor > latestCutoff) throw new InvalidOperationException("Committed cursor is ahead of the selected cutoff.");
        // A manual sync may have advanced the cursor after this batch captured its window.
        if (progress.Cursor >= cutoff) return new(runId, 0, 0, 0, cutoff);
        var start = progress.Cursor.AddMinutes(-options.OverlapMinutes);
        if (start < progress.Start) start = progress.Start;
        var scope = scheduledCutoff is null ? null : new MaintenanceScope(start, cutoff);
        int pages = 0;
        long candles = 0, missing = 0;
        while (start < cutoff)
        {
            var end = start.AddMinutes(Math.Min(options.PageMinutes, (cutoff - start).TotalMinutes));
            var request = new ImportRequest(instrument, 60, start, end, MarketProviders.BinanceSpot);
            var response = await source.FetchAsync(request, token);
            response.Validate(request, progress);
            // A failed/uncertain commit aborts this invocation. The next invocation reloads
            // the authoritative cursor under a newly acquired session; it never guesses.
            progress = await lease.Sync.CommitAsync(request, progress, runId, response, token);
            pages++;
            candles += response.Candles.Count;
            missing += (long)(end - start).TotalMinutes - response.Candles.Count;
            logger.LogInformation("REST sync {RunId} {Provider} {Instrument} {IntervalSeconds} [{Start}, {End}) committed {Cursor}; missing {MissingIntervals}",
                runId, request.Provider, instrument, 60, start, end, progress.Cursor, missing);
            start = end;
        }
        return new(runId, pages, candles, missing, cutoff) { EvaluatedScope = scope };
    }
}
