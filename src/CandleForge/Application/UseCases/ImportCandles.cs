using CandleForge.Application.Contracts;
using CandleForge.Application.Exceptions;
using CandleForge.Application.Ports;
using CandleForge.Domain;
using Microsoft.Extensions.Logging;

namespace CandleForge.Application.UseCases;

public sealed class ImportCandles(
    ICandleSource source, 
    IMarketWriterLock writerLock, 
    TimeProvider timeProvider,
    ILogger<ImportCandles> logger)
{
    // Stay below the provider's 350-bucket limit even when its end boundary is inclusive.
    public const int PageSize = 300;

    public async Task<ImportResult> ExecuteAsync(ImportRequest request, CancellationToken cancellationToken)
    {
        if (request.End > timeProvider.GetUtcNow())
            throw new ArgumentException("The end boundary must not include an unfinished candle.");
        await using var lease = await writerLock.AcquireAsync(request, cancellationToken);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lease.OwnershipLost);
        try { return await ImportAsync(request, lease.Candles, linked.Token); }
        catch (OperationCanceledException exception) when (lease.OwnershipLost.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new WriterLockLostException("Writer ownership was lost during candle import.", exception);
        }
    }

    private async Task<ImportResult> ImportAsync(ImportRequest request, ICandleStore store, CancellationToken cancellationToken)
    {
        var runId = Guid.NewGuid();
        long total = 0;
        long missingTotal = 0;
        var pageCount = 0;
        for (var start = request.Start; start < request.End;)
        {
            var end = start.AddSeconds((long)request.IntervalSeconds * PageSize);
            if (end > request.End) end = request.End;
            var response = await source.FetchAsync(request, start, end, cancellationToken);
            var byTime = new SortedDictionary<DateTimeOffset, Candle>();
            foreach (var candle in response)
            {
                // Providers can return overlapping buckets outside the requested range.
                if (candle.OpenTime < start || candle.OpenTime >= end) continue;
                if (candle.OpenTime.Ticks % (request.IntervalSeconds * TimeSpan.TicksPerSecond) != 0)
                    throw new InvalidDataException("The provider returned an unaligned candle timestamp.");
                if (byTime.TryGetValue(candle.OpenTime, out var existing) && existing != candle)
                    throw new InvalidDataException("The provider returned conflicting duplicate candles.");
                byTime[candle.OpenTime] = candle;
            }

            var candles = byTime.Values.ToArray();
            var missing = (int)((end - start).TotalSeconds / request.IntervalSeconds) - candles.Length;
            await store.SavePageAsync(request, runId, start, end, candles, missing, cancellationToken);
            total += candles.Length;
            missingTotal += missing;
            pageCount++;
            logger.LogInformation(
                "Run {RunId}: {Provider} {Instrument} {IntervalSeconds}s [{Start}, {End}): {Count} candles, {Missing} missing intervals",
                runId, request.Provider, request.Instrument, request.IntervalSeconds, start, end, candles.Length, missing);
            start = end;
        }
        return new(runId, total, missingTotal, pageCount);
    }
}
