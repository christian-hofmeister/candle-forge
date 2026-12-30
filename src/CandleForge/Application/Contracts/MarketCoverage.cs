namespace CandleForge.Application.Contracts;

public sealed record MarketCoverage(
    DateTimeOffset ListedAt, 
    DateTimeOffset? DelistedAt,
    DateTimeOffset DocumentedUntil, 
    string Evidence, IReadOnlyList<CoverageWindow> Exceptions);

