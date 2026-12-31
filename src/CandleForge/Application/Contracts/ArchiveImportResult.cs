namespace CandleForge.Application.Contracts;

public sealed record ArchiveImportResult(int ProcessedArchives, int SkippedArchives, int MissingArchives,
    int UnpublishedArchives, long CandlesCommitted, long MissingIntervals)
{
    public ArchiveAnomalySummary ArchiveAnomalies { get; init; } = ArchiveAnomalySummary.Empty;
    public long RepairCandlesInserted { get; init; }
    public int ExitCode => MissingArchives + UnpublishedArchives > 0 || MissingIntervals > 0 ||
        ArchiveAnomalies.UnresolvedIntervals > 0 ? 3 : 0;
    public bool NoNewData => ProcessedArchives == 0 && MissingArchives == 0 && UnpublishedArchives == 0 && RepairCandlesInserted == 0;
}
