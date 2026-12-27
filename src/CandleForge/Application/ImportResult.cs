namespace CandleForge.Application;

/// <summary>Committed coverage of a successful import, including upserted existing candles.</summary>
public sealed record ImportResult(Guid RunId, long CandleCount, long MissingIntervals, int PageCount);
