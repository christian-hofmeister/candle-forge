using CandleForge.Application.Contracts;
using CandleForge.Domain;

namespace CandleForge.Application.Ports;

public interface ICandleSource
{
    Task<IReadOnlyList<Candle>> FetchAsync(ImportRequest request, DateTimeOffset start, DateTimeOffset end,
        CancellationToken cancellationToken);
}
