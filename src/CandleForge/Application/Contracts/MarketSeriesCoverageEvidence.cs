namespace CandleForge.Application.Contracts;

/// <summary>
/// Represents evidence of market series coverage, including listing and documentation periods.
/// </summary>
/// <param name="ListedAt">The UTC timestamp when the series was listed.</param>
/// <param name="DocumentedUntil">The UTC timestamp until which the series is documented.</param>
/// <param name="Evidence">The textual evidence supporting the coverage.</param>
public sealed record MarketSeriesCoverageEvidence(DateTimeOffset ListedAt, DateTimeOffset DocumentedUntil, string Evidence)
{
    public void Validate(DateTimeOffset requestedStart)
    {
        if (ListedAt.Offset != TimeSpan.Zero || DocumentedUntil.Offset != TimeSpan.Zero ||
            ListedAt < DateTimeOffset.UnixEpoch || ListedAt.Ticks % TimeSpan.TicksPerMinute != 0 ||
            DocumentedUntil.Ticks % TimeSpan.TicksPerMinute != 0 || DocumentedUntil <= ListedAt ||
            ListedAt > requestedStart || DocumentedUntil < requestedStart || string.IsNullOrWhiteSpace(Evidence))
            throw new ArgumentException("Supply documented listing and coverage evidence with aligned UTC boundaries including the historical baseline.");
    }
}
