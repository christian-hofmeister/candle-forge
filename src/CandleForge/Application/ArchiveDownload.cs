namespace CandleForge.Application;

public sealed record ArchiveDownloadRequest
{
    public ImportRequest Market { get; }
    public Uri Origin { get; }
    public DateTimeOffset SourceStart { get; }
    public DateTimeOffset SourceEnd { get; }
    public DateTimeOffset PublicationWindowEnd { get; }

    public ArchiveDownloadRequest(ImportRequest market, Uri origin, DateTimeOffset sourceStart,
        DateTimeOffset sourceEnd, DateTimeOffset publicationWindowEnd)
    {
        ArgumentNullException.ThrowIfNull(market);
        ArgumentNullException.ThrowIfNull(origin);
        if (!origin.IsAbsoluteUri || origin.Scheme != "https" || origin.UserInfo.Length != 0 || origin.Fragment.Length != 0)
            throw new ArgumentException("Archive origin must be HTTPS without credentials or a fragment.", nameof(origin));
        if (sourceStart.Offset != TimeSpan.Zero || sourceEnd.Offset != TimeSpan.Zero ||
            publicationWindowEnd.Offset != TimeSpan.Zero || sourceStart >= sourceEnd || publicationWindowEnd < sourceEnd ||
            market.Start < sourceStart || market.End > sourceEnd)
            throw new ArgumentException("Archive boundaries must be UTC and contain the selected market range.");
        Market = market;
        Origin = origin;
        SourceStart = sourceStart;
        SourceEnd = sourceEnd;
        PublicationWindowEnd = publicationWindowEnd;
    }
}

public enum ArchiveAvailability
{
    Available,
    Missing,
    NotYetPublished,
    // Requires independent authoritative evidence; HTTP absence alone cannot produce this outcome.
    ConfirmedNoTradingHistory
}

public interface IArchiveArtifact : IAsyncDisposable
{
    ImportSource Source { get; }
    Stream Content { get; }
}

public sealed record ArchiveDownloadResult
{
    public ArchiveAvailability Availability { get; }
    public IArchiveArtifact? Artifact { get; }

    public ArchiveDownloadResult(ArchiveAvailability availability, IArchiveArtifact? artifact)
    {
        if (!Enum.IsDefined(availability) || (availability == ArchiveAvailability.Available) != (artifact is not null))
            throw new ArgumentException("Only an available archive may carry a completed artifact.");
        Availability = availability;
        Artifact = artifact;
    }
}

public interface IArchiveDownloader
{
    Task<ArchiveDownloadResult> DownloadAsync(ArchiveDownloadRequest request, CancellationToken cancellationToken);
}
