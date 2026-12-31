using CandleForge.Application.Contracts;

namespace CandleForge.Application.Ports;

public interface IRestCandleSource
{
    Task<RestCandlePage> FetchAsync(ImportRequest page, CancellationToken cancellationToken);
    Task<RestCandlePage> FetchForAnomalyRepairAsync(ImportRequest page, CancellationToken cancellationToken) =>
        FetchAsync(page, cancellationToken);
}
