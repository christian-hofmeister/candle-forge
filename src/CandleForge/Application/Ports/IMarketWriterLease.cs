namespace CandleForge.Application.Ports;

public interface IMarketWriterLease : IAsyncDisposable
{
    ICandleStore Candles { get; }
    IImportRecoveryStore Recovery { get; }
    ISyncProgressStore Sync { get; }
    IRepairStore Repair { get; }
    CancellationToken OwnershipLost { get; }
}
