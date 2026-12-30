using CandleForge.Application.Contracts;
using CandleForge.Domain;

namespace CandleForge.Application.Ports;

public interface ICandleStore
{
    Task SavePageAsync(ImportRequest request, Guid runId, DateTimeOffset start, DateTimeOffset end,
        IReadOnlyList<Candle> candles, int missingIntervals, CancellationToken cancellationToken);
}
