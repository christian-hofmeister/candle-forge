namespace CandleForge.Application;

public interface IArchivePlanner
{
    IEnumerable<ArchiveDownloadRequest> Plan(ImportRequest request, DateTimeOffset asOf);
}

public interface IArchiveCandleParser
{
    IAsyncEnumerable<ArchiveCandleBatch> ParseAsync(Stream stream, string source, ImportRequest market,
        DateTimeOffset sourceStart, DateTimeOffset completedThrough, int batchSize, long resumeSourceRow,
        CancellationToken cancellationToken);
}

public sealed class ArchiveImportOptions
{
    public DateTimeOffset? StartUtc { get; set; }
    public DateTimeOffset? EndUtc { get; set; }
    public int MaxArchives { get; set; } = 64;
    public int? ParserBatchSize { get; set; }
    public bool IsValid() => MaxArchives is >= 1 and <= 4096 && (ParserBatchSize is null or >= 1 and <= 100_000) &&
        (StartUtc is null || StartUtc.Value.Offset == TimeSpan.Zero && StartUtc.Value.Ticks % TimeSpan.TicksPerMinute == 0) &&
        (EndUtc is null || EndUtc.Value.Offset == TimeSpan.Zero && EndUtc.Value.Ticks % TimeSpan.TicksPerMinute == 0) &&
        (StartUtc is null || EndUtc is null || StartUtc < EndUtc);
}

public sealed record ArchiveImportResult(int ProcessedArchives, int SkippedArchives, int MissingArchives,
    int UnpublishedArchives, long CandlesCommitted, long MissingIntervals)
{
    public int ExitCode => MissingArchives + UnpublishedArchives > 0 || MissingIntervals > 0 ? 3 : 0;
    public bool NoNewData => ProcessedArchives == 0 && MissingArchives == 0 && UnpublishedArchives == 0;
}
