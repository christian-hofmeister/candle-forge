namespace CandleForge.Application.Contracts;

public sealed record ArchiveAnomalySummary(long RejectedRecords, long AffectedIntervals,
    long RepairedIntervals, long CoveredIntervals, long ExcludedIntervals, long UnresolvedIntervals,
    IReadOnlyList<DateTimeOffset> UnresolvedOpeningTimes)
{
    public static ArchiveAnomalySummary Empty { get; } = new(0, 0, 0, 0, 0, 0, []);
    public long OmittedUnresolvedIntervals => Math.Max(0, UnresolvedIntervals - UnresolvedOpeningTimes.Count);
}
