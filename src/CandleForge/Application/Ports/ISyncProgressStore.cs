using CandleForge.Application.Contracts;

namespace CandleForge.Application.Ports;

public interface ISyncProgressStore
{
    Task<SyncProgress> LoadAsync(ImportRequest market, DateTimeOffset? bootstrap, CancellationToken cancellationToken);
    Task<SyncProgress> CommitAsync(ImportRequest page, SyncProgress expected, Guid runId,
        RestCandlePage response, CancellationToken cancellationToken);
}
