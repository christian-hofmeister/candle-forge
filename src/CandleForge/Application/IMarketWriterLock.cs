namespace CandleForge.Application;

public interface IMarketWriterLock
{
    Task<IMarketWriterLease> AcquireAsync(ImportRequest market, CancellationToken cancellationToken);
}

public interface IMarketWriterLease : IAsyncDisposable
{
    ICandleStore Candles { get; }
    IImportRecoveryStore Recovery { get; }
    CancellationToken OwnershipLost { get; }
}

public sealed class WriterLockTimeoutException(string message) : TimeoutException(message);
public sealed class WriterLockLostException(string message, Exception? inner = null) : InvalidOperationException(message, inner);

public sealed class MarketWriterLockOptions
{
    public TimeSpan AcquireTimeout { get; set; } = TimeSpan.FromSeconds(30);
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(200);
    public bool IsValid() => AcquireTimeout > TimeSpan.Zero && AcquireTimeout <= TimeSpan.FromMinutes(5) &&
        PollInterval > TimeSpan.Zero && PollInterval <= AcquireTimeout;
}
