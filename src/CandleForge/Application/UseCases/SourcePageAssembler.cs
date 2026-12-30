using System.Runtime.CompilerServices;
using CandleForge.Application.Configuration;
using CandleForge.Application.Contracts;
using CandleForge.Domain;
using Microsoft.Extensions.Options;

namespace CandleForge.Application.UseCases;

/// <summary>
/// Assembles source pages from incoming candle batches, ensuring that page boundaries and maximum candle limits are respected.
/// </summary>
public sealed class SourcePageAssembler
{
    private readonly ArchivePersistenceOptions options;

    public SourcePageAssembler(IOptions<ArchivePersistenceOptions> settings)
    {
        options = settings.Value;
        if (!options.IsValid()) throw new ArgumentException("Invalid archive persistence limits.", nameof(settings));
    }

    // Assemble source pages from incoming candle batches, respecting page boundaries and maximum candle limits.
    public async IAsyncEnumerable<SourceImportPage> AssembleAsync(
        ImportWork work,
        IAsyncEnumerable<ArchiveCandleBatch> batches,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (work.State != ImportWorkState.Running || work.NextSourceRow < 0 ||
            work.NextPageStart.Offset != TimeSpan.Zero ||
            work.NextPageStart < work.Market.Start || work.NextPageStart >= work.Market.End ||
            work.NextPageStart.Ticks % (work.Market.IntervalSeconds * TimeSpan.TicksPerSecond) != 0)
            throw new InvalidOperationException("Page assembly requires running work with valid committed boundaries.");
        var start = work.NextPageStart;
        var sourceStart = work.NextSourceRow;
        var nextRow = sourceStart;
        var candles = new List<Candle>(options.MaxCandlesPerPage);
        DateTimeOffset? previous = null;
        await using var reader = batches.GetAsyncEnumerator(cancellationToken);
        while (await reader.MoveNextAsync())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batch = reader.Current;
            ValidateBatch(batch, nextRow, work.Market, work.NextPageStart, previous);
            if (batch.IsFinal && await reader.MoveNextAsync())
                throw new InvalidDataException("Source emitted records after its final batch.");
            cancellationToken.ThrowIfCancellationRequested();
            if (candles.Count + batch.Candles.Count > options.MaxCandlesPerPage)
            {
                // Keep parser batches intact: their per-candle source offsets are not exposed.
                // The next candle is a safe exclusive boundary even when there is a gap.
                var end = batch.Candles[0].OpenTime;
                yield return Page(sourceStart, batch.SourceRowStart, start, end, candles, false, work.Market.IntervalSeconds);
                cancellationToken.ThrowIfCancellationRequested();
                start = end;
                sourceStart = batch.SourceRowStart;
                candles.Clear();
            }
            candles.AddRange(batch.Candles);
            nextRow = batch.SourceRowEnd;
            if (batch.Candles.Count != 0) previous = batch.Candles[^1].OpenTime;
            if (batch.IsFinal)
            {
                yield return Page(sourceStart, nextRow, start, work.Market.End, candles, true, work.Market.IntervalSeconds);
                yield break;
            }
        }
        throw new InvalidDataException("Source ended without validated final-batch confirmation.");
    }

    // Assemble a SourceImportPage from the given parameters, calculating the missing interval count.
    private void ValidateBatch(ArchiveCandleBatch batch, long nextRow, ImportRequest market,
        DateTimeOffset earliest, DateTimeOffset? previous)
    {
        ArgumentNullException.ThrowIfNull(batch.Candles);
        if (batch.SourceRowStart != nextRow || batch.SourceRowEnd < nextRow ||
            batch.SourceRowEnd - nextRow > options.MaxSourceBatchRecords ||
            (!batch.IsFinal && batch.SourceRowEnd == nextRow) ||
            batch.Candles.Count > batch.SourceRowEnd - nextRow || batch.Candles.Count > options.MaxCandlesPerPage)
            throw new InvalidDataException("Invalid source offsets or batch limits; configure the parser batch size within the persistence limits.");
        foreach (var candle in batch.Candles)
        {
            if (candle.OpenTime < earliest || candle.OpenTime >= market.End ||
                candle.OpenTime.Ticks % (market.IntervalSeconds * TimeSpan.TicksPerSecond) != 0 ||
                previous is not null && candle.OpenTime <= previous)
                throw new InvalidDataException("Source candles must be aligned, ordered, unique and inside the remaining requested range.");
            previous = candle.OpenTime;
        }
    }

    // Assemble a SourceImportPage from the given parameters, calculating the missing interval count.
    private static SourceImportPage Page(
        long sourceStart, 
        long sourceEnd, 
        DateTimeOffset start,
        DateTimeOffset end, 
        List<Candle> candles, 
        bool final, 
        int intervalSeconds)
    {
        var missing = (end - start).Ticks / (intervalSeconds * TimeSpan.TicksPerSecond) - candles.Count;
        if (missing is < 0 or > int.MaxValue)
            throw new InvalidDataException("Page range cannot be represented by the persisted missing-interval count.");
        return new(sourceStart, sourceEnd, start, end, candles.ToArray(), (int)missing, final);
    }
}
