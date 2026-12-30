namespace CandleForge.Application.Ports;

public interface IMarketWriterLease : IAsyncDisposable
{
    ICandleStore Candles { get; }
    IImportRecoveryStore Recovery { get; }
    CancellationToken OwnershipLost { get; }
}
