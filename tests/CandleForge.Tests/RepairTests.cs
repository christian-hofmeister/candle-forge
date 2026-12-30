using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;
using CandleForge.Application.UseCases;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CandleForge.Tests;

public sealed class RepairTests
{
    private static readonly DateTimeOffset Start = RestSyncTests.Start;
    private static readonly ImportRequest Market = RestSyncTests.Market(0, 4);
    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Start.AddDays(1);
    }
    private sealed class Reader(MarketCoverage? coverage) : IVerificationReader, IVerificationSnapshot
    {
        public int Opens { get; private set; }
        public MarketCoverage? Coverage => coverage;
        public bool UniqueIdentityEnforced => true;
        public long ProvenanceConflicts => 0;
        public long OmittedProvenance => 0;
        public IReadOnlyList<VerificationProvenance> Provenance => [];
        public Task<IVerificationSnapshot> OpenAsync(ImportRequest market, CancellationToken token)
        { Opens++; return Task.FromResult<IVerificationSnapshot>(this); }
        public Task<IReadOnlyList<VerificationRow>> ReadPageAsync(DateTimeOffset start, int limit, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<VerificationRow>>([]);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    private sealed class Writer : IMarketWriterLock, IMarketWriterLease, IRepairStore
    {
        public int Acquired { get; private set; }
        public int Writes { get; private set; }
        public int Released { get; private set; }
        public IReadOnlySet<DateTimeOffset> Excluded { get; private set; } = new HashSet<DateTimeOffset>();
        public ICandleStore Candles => throw new NotSupportedException();
        public IImportRecoveryStore Recovery => throw new NotSupportedException();
        public ISyncProgressStore Sync => throw new NotSupportedException();
        public IRepairStore Repair => this;
        public CancellationToken OwnershipLost => CancellationToken.None;
        public Task<IMarketWriterLease> AcquireAsync(ImportRequest market, CancellationToken token)
        { Acquired++; return Task.FromResult<IMarketWriterLease>(this); }
        public Task<RepairCounts> ApplyAsync(ImportRequest market, Guid runId, RestCandlePage response,
            bool replaceInvalid, IReadOnlySet<DateTimeOffset> excluded, CancellationToken token)
        { Writes++; Excluded = excluded; return Task.FromResult(new RepairCounts(0, 0, 0, 0, 0, excluded.Count)); }
        public ValueTask DisposeAsync() { Released++; return ValueTask.CompletedTask; }
    }
    private sealed class Source(bool fail = false) : IRestCandleSource
    {
        public Task<RestCandlePage> FetchAsync(ImportRequest page, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (fail) throw new IOException("Provider unavailable.");
            return Task.FromResult(new RestCandlePage(new Uri("https://example.test/klines"), Start.AddDays(1), new string('a', 64), []));
        }
    }

    [Fact]
    public async Task ExcludesDocumentedNonTradingPeriodsAndReverifies()
    {
        var reader = new Reader(new(Start.AddMinutes(1), null, Start.AddMinutes(4), "listing",
            [new(Start.AddMinutes(2), Start.AddMinutes(3), "outage")]));
        var writer = new Writer();
        var result = await new RepairHistoricalData(writer, new Source(), new(reader, new Clock()), new Clock(),
            NullLogger<RepairHistoricalData>.Instance).ExecuteAsync(Market, false, default);
        Assert.Equal(2, reader.Opens);
        Assert.Equal(2, writer.Excluded.Count);
        Assert.Contains(Start, writer.Excluded);
        Assert.Contains(Start.AddMinutes(2), writer.Excluded);
        Assert.Equal(1, writer.Released);
        Assert.Equal(2, result.ExitCode);
    }

    [Fact]
    public async Task ProviderFailureReleasesLeaseWithoutWriting()
    {
        var writer = new Writer();
        var repair = new RepairHistoricalData(writer, new Source(true), new(new Reader(null), new Clock()),
            new Clock(), NullLogger<RepairHistoricalData>.Instance);
        await Assert.ThrowsAsync<IOException>(() => repair.ExecuteAsync(Market, true, default));
        Assert.Equal(0, writer.Writes);
        Assert.Equal(1, writer.Released);
    }

    [Fact]
    public async Task RejectsOversizedAndFormingRangesBeforeAcquiringLock()
    {
        var writer = new Writer();
        var repair = new RepairHistoricalData(writer, new Source(), new(new Reader(null), new Clock()),
            new Clock(), NullLogger<RepairHistoricalData>.Instance);
        await Assert.ThrowsAsync<ArgumentException>(() => repair.ExecuteAsync(RestSyncTests.Market(0, 1001), false, default));
        await Assert.ThrowsAsync<ArgumentException>(() => repair.ExecuteAsync(RestSyncTests.Market(1440, 1441), false, default));
        Assert.Equal(0, writer.Acquired);
    }
}
