namespace CandleForge.Application.Contracts;


/// <summary>
/// Represents the progress of archiving market series data.
/// </summary>
public sealed record MarketSeriesArchiveProgress(int ProcessedArchives = 0, int SkippedArchives = 0,
    int MissingArchives = 0, int UnpublishedArchives = 0, long CandlesCommitted = 0,
    long AuditedMissingIntervals = 0, long RepairCandlesInserted = 0)
{
    /// <summary>
    public MarketSeriesArchiveProgress Add(ArchiveImportResult batch) => new(
        ProcessedArchives + batch.ProcessedArchives, SkippedArchives + batch.SkippedArchives,
        MissingArchives + batch.MissingArchives, UnpublishedArchives + batch.UnpublishedArchives,
        CandlesCommitted + batch.CandlesCommitted, AuditedMissingIntervals + batch.MissingIntervals,
        RepairCandlesInserted + batch.RepairCandlesInserted);
}
