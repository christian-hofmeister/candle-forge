namespace CandleForge.Application.Contracts;

/// <summary>
/// Represents the readiness state of a market series, including verification timestamps, missing intervals, unresolved anomalies, and an optional note.
/// </summary>
public sealed record MarketSeriesReadiness(DateTimeOffset VerifiedAt, DateTimeOffset VerifiedUntil,
    long MissingIntervals, long UnresolvedAnomalyIntervals, string? Note)
{
    /// <summary>
    /// Validates the readiness state against the requested start time.
    /// </summary>
    /// <param name="requestedStart">The requested start time for the market series.</param>
    /// <exception cref="ArgumentException">Thrown if the readiness state is invalid.</exception>
    public void Validate(DateTimeOffset requestedStart)
    {
        if (VerifiedAt.Offset != TimeSpan.Zero || VerifiedUntil.Offset != TimeSpan.Zero ||
            VerifiedUntil.Ticks % TimeSpan.TicksPerMinute != 0 || VerifiedUntil <= requestedStart || VerifiedUntil > VerifiedAt)
            throw new ArgumentException("Readiness requires a completed, aligned UTC range after the historical baseline.");
        if (MissingIntervals < 0 || UnresolvedAnomalyIntervals < 0)
            throw new ArgumentException("Readiness finding counts must be nonnegative.");
        if (Note is not null && (string.IsNullOrWhiteSpace(Note) || Note.Length > 1024) ||
            (MissingIntervals > 0 || UnresolvedAnomalyIntervals > 0) && Note is null)
            throw new ArgumentException("Unresolved findings require an explicit acceptance note of at most 1024 characters.");
    }
}
