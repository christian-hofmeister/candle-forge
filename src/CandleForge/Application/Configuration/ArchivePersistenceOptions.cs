namespace CandleForge.Application.Configuration;

public sealed class ArchivePersistenceOptions
{
    public int MaxCandlesPerPage { get; set; } = 1000;
    public int MaxSourceBatchRecords { get; set; } = 1000;

    public bool IsValid() => MaxCandlesPerPage is >= 1 and <= 100_000 && MaxSourceBatchRecords is >= 1 and <= 100_000;
}
