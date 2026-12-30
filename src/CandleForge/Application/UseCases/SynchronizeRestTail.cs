using CandleForge.Application.Configuration;
using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CandleForge.Application.UseCases;

public sealed class SynchronizeRestTail(IMarketWriterLock writer, IRestCandleSource source,
    TimeProvider time, IOptions<RestSyncOptions> settings, ILogger<SynchronizeRestTail> logger)
{
    public async Task<SyncResult> ExecuteAsync(string instrument, DateTimeOffset? bootstrap, CancellationToken cancellationToken)
    {
        var options = settings.Value;
        if (!options.IsValid()) throw new ArgumentException("Invalid RestSync settings.");
        var now = time.GetUtcNow();
        var cutoff = new DateTimeOffset(now.Ticks - now.Ticks % TimeSpan.TicksPerMinute, TimeSpan.Zero);
        var initial = bootstrap ?? options.BootstrapStart;
        if (initial is not null && (initial < DateTimeOffset.UnixEpoch || initial.Value.Offset != TimeSpan.Zero || initial.Value.Ticks % TimeSpan.TicksPerMinute != 0 || initial >= cutoff))
            throw new ArgumentException("Bootstrap must be an aligned UTC minute before the completed-minute cutoff.");
        var market = new ImportRequest(instrument, 60, initial ?? cutoff.AddMinutes(-1), cutoff, MarketProviders.BinanceSpot);
        await using var lease = await writer.AcquireAsync(market, cancellationToken);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lease.OwnershipLost);
        var token = linked.Token;
        var progress = await lease.Sync.LoadAsync(market, initial, token);
        var runId = Guid.NewGuid();
        if (progress.Cursor > cutoff) throw new InvalidOperationException("Committed cursor is ahead of the selected cutoff.");
        if (progress.Cursor == cutoff) return new(runId, 0, 0, 0, cutoff);
        var start = progress.Cursor.AddMinutes(-options.OverlapMinutes);
        if (start < progress.Start) start = progress.Start;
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
        return new(runId, pages, candles, missing, cutoff);
    }
}
