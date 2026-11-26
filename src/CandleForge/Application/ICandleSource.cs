using CandleForge.Domain;

namespace CandleForge.Application;

public interface ICandleSource
{
    Task<IReadOnlyList<Candle>> FetchAsync(ImportRequest request, DateTimeOffset start, DateTimeOffset end,
        CancellationToken cancellationToken);
}
