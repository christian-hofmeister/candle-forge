using CandleForge.Domain;

namespace CandleForge.Application.Contracts;

public sealed record SourceImportPage(long SourceRowStart, long SourceRowEnd, DateTimeOffset Start,
    DateTimeOffset End, IReadOnlyList<Candle> Candles, int MissingIntervals, bool IsFinal)
{
    public void Validate(ImportWork work)
    {
        ArgumentNullException.ThrowIfNull(Candles);
        if (work.State != ImportWorkState.Running)
            throw new InvalidOperationException("Only running import work can commit a source page.");
        if (SourceRowStart != work.NextSourceRow || SourceRowEnd < SourceRowStart ||
            (!IsFinal && SourceRowEnd == SourceRowStart) || SourceRowEnd - SourceRowStart < Candles.Count)
            throw new ArgumentException("Source pages must continue at the committed data-record offset.");
        var market = work.Market;
        if (Start != work.NextPageStart)
            throw new ArgumentException("Source pages must continue at the last committed page boundary.");
        if (IsFinal && End != market.End)
            throw new ArgumentException("The final page must account for the remainder of the requested range.");
        if (!IsFinal && End == market.End)
            throw new ArgumentException("A page reaching the requested end must finalize the work item.");
        if (Start.Offset != TimeSpan.Zero || End.Offset != TimeSpan.Zero || Start < market.Start || End > market.End || Start >= End ||
            Start.Ticks % (market.IntervalSeconds * TimeSpan.TicksPerSecond) != 0 ||
            End.Ticks % (market.IntervalSeconds * TimeSpan.TicksPerSecond) != 0)
            throw new ArgumentException("Source page must use aligned UTC boundaries within the requested range.");
        if (MissingIntervals < 0 || (End - Start).Ticks / (market.IntervalSeconds * TimeSpan.TicksPerSecond) != (long)Candles.Count + MissingIntervals)
            throw new ArgumentException("Page candle and missing-interval counts must reconcile with the page range.");
        DateTimeOffset? previous = null;
        foreach (var candle in Candles)
        {
            if (candle.OpenTime < Start || candle.OpenTime >= End ||
                candle.OpenTime.Ticks % (market.IntervalSeconds * TimeSpan.TicksPerSecond) != 0 ||
                (previous is not null && candle.OpenTime <= previous.Value))
                throw new ArgumentException("Page candles must be ordered, unique, aligned and within the page range.");
            previous = candle.OpenTime;
        }
    }
}
