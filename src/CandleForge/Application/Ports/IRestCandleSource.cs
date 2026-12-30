using CandleForge.Application.Contracts;

namespace CandleForge.Application.Ports;

public interface IRestCandleSource
{
    Task<RestCandlePage> FetchAsync(ImportRequest page, CancellationToken cancellationToken);
}
