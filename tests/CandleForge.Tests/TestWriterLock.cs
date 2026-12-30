using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;

namespace CandleForge.Tests;

internal sealed class TestWriterLock(ICandleStore? candles = null, IImportRecoveryStore? recovery = null) : IMarketWriterLock
{
    public int Acquisitions { get; private set; }
    public int Releases { get; private set; }
    public Task<IMarketWriterLease> AcquireAsync(ImportRequest market, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Acquisitions++;
        return Task.FromResult<IMarketWriterLease>(new Lease(candles, recovery, () => Releases++));
    }
    private sealed class Lease(ICandleStore? candles, IImportRecoveryStore? recovery, Action release) : IMarketWriterLease
    {
        public ICandleStore Candles => candles ?? throw new NotSupportedException();
        public IImportRecoveryStore Recovery => recovery ?? throw new NotSupportedException();
        public ISyncProgressStore Sync => throw new NotSupportedException();
        public IRepairStore Repair => throw new NotSupportedException();
        public CancellationToken OwnershipLost => CancellationToken.None;
        public ValueTask DisposeAsync() { release(); return ValueTask.CompletedTask; }
    }
}
