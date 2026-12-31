namespace CandleForge.Application.Configuration;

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
