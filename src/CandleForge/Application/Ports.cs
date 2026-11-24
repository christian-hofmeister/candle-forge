using CandleForge.Domain;

namespace CandleForge.Application;

public interface ICandleSource
{
    Task<IReadOnlyList<Candle>> FetchAsync(ImportRequest request, DateTimeOffset start, DateTimeOffset end,
        CancellationToken cancellationToken);
}

public interface ICandleStore
{
    Task SavePageAsync(ImportRequest request, Guid runId, DateTimeOffset start, DateTimeOffset end,
        IReadOnlyList<Candle> candles, int missingIntervals, CancellationToken cancellationToken);
}
