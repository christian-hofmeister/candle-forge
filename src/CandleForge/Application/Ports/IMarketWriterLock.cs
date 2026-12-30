using CandleForge.Application.Contracts;

namespace CandleForge.Application.Ports;

public interface IMarketWriterLock
{
    Task<IMarketWriterLease> AcquireAsync(ImportRequest market, CancellationToken cancellationToken);
}
