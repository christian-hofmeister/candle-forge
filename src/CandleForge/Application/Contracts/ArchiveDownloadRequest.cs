namespace CandleForge.Application.Contracts;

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
