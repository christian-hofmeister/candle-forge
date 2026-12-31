using CandleForge.Application.Contracts;

namespace CandleForge.Application.Ports;

public interface IRepairStore
{
    Task<RepairCounts> ApplyAsync(
        ImportRequest market, 
        Guid runId, 
        RestCandlePage response,
        bool replaceInvalid, 
        IReadOnlySet<DateTimeOffset> excluded, 
        CancellationToken cancellationToken);
}
