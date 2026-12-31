using CandleForge.Application.Contracts;

namespace CandleForge.Application.Ports;

public interface IMarketStatusReader
{
    Task<(ImportRequest Scope, MarketStatusMetadata Metadata, IVerificationSnapshot Snapshot)> OpenStatusAsync(
        ImportRequest market, DateTimeOffset completedCutoff, bool automaticScope, CancellationToken cancellationToken);
}
