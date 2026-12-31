using CandleForge.Domain;

namespace CandleForge.Application.Contracts;

// Source offsets count all consumed data records, including filtered records and duplicates.
// IsFinal confirms validated source exhaustion, not historical coverage or persisted progress.
public sealed record ArchiveCandleBatch(long SourceRowStart, long SourceRowEnd,
    IReadOnlyList<Candle> Candles, bool IsFinal)
{
    public IReadOnlyList<ArchiveRejectedRecord> Rejections { get; init; } = [];
    public DateTimeOffset? NextRecordBoundary { get; init; }
}
