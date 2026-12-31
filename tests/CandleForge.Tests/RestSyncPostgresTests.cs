using CandleForge.Application.Configuration;
using CandleForge.Application.Contracts;
using CandleForge.Application.Exceptions;
using CandleForge.Application.Ports;
using CandleForge.Application.UseCases;
using CandleForge.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace CandleForge.Tests;

public sealed partial class PostgresTests
{
    [PostgresFact]
    public async Task RestSyncRequiresExplicitBootstrapRatherThanLatestCandle()
    {
        await WithBulkDatabase(async source =>
        {
            var market = RestSyncTests.Market(0, 1);
            await new Infrastructure.Adapters.PostgreSql.PostgresCandleStore(source).SavePageAsync(market,
                Guid.NewGuid(), market.Start, market.End, [SyncCandle(0)], 0, default);
            var rest = new SyncSource();
            var useCase = SyncCase(WriterLock(source), rest, 4);
            await Assert.ThrowsAsync<SyncBootstrapRequiredException>(() => useCase.ExecuteAsync("BTCUSDT", null, default));
            Assert.Empty(rest.Requests);
            Assert.Equal(0L, await Scalar(source, "SELECT count(*) FROM sync_progress"));
            await Assert.ThrowsAsync<ArgumentException>(() => useCase.ExecuteAsync("BTCUSDT", RestSyncTests.Start.AddSeconds(1), default));
            await Assert.ThrowsAsync<ArgumentException>(() => useCase.ExecuteAsync("btc/usdt", RestSyncTests.Start, default));
            await Assert.ThrowsAsync<ArgumentException>(() => useCase.ExecuteAsync("BTCUSDT", RestSyncTests.Start.AddMinutes(4), default));
        });
    }

    [PostgresFact]
    public async Task RestSyncCatchesUpInBoundedPagesRetainsArchiveGapAndDoesNotHoldTransactionsWhileFetching()
    {
        await WithBulkDatabase(async source =>
        {
            var old = new ImportRequest("BTCUSDT", 60, RestSyncTests.Start.AddMinutes(-3), RestSyncTests.Start, MarketProviders.BinanceSpot);
            var recovery = new Infrastructure.Adapters.PostgreSql.PostgresImportRecoveryStore(source, TimeProvider.System);
            var work = await recovery.GetOrCreateAsync(old, RecoverySource, default);
            work = await recovery.TransitionAsync(work.RunId, work.Revision, ImportWorkState.Running, null, default);
            await recovery.CommitPageAsync(work.RunId, work.Revision,
                new(0, 2, old.Start, old.End, [SyncCandle(-3), SyncCandle(-1)], 1, true), default);
            var rest = new SyncSource
            {
                Before = async _ => Assert.Equal(0L, await Scalar(source, """
                    SELECT count(*) FROM pg_stat_activity WHERE application_name=current_setting('application_name')
                        AND pid<>pg_backend_pid() AND xact_start IS NOT NULL
                    """))
            };
            var result = await SyncCase(WriterLock(source), rest, 7).ExecuteAsync("BTCUSDT", RestSyncTests.Start, default);
            Assert.Equal(4, result.Pages);
            Assert.Equal(7, result.Candles);
            Assert.Equal(0, result.ExitCode);
            Assert.All(rest.Requests, page => Assert.InRange((page.End - page.Start).TotalMinutes, 1, 2));
            Assert.Equal(9L, await Scalar(source, "SELECT count(*) FROM candles"));
            Assert.Equal(1L, await Scalar(source, "SELECT sum(missing_intervals)::bigint FROM import_pages"));
            Assert.Equal(4L, await Scalar(source, "SELECT count(*) FROM sync_pages WHERE length(response_sha256)=64"));
            Assert.Equal(RestSyncTests.Start.AddMinutes(7).UtcDateTime, await Scalar(source, "SELECT cursor_time FROM sync_progress"));
            var noChange = await SyncCase(WriterLock(source), rest, 7).ExecuteAsync("BTCUSDT", null, default);
            Assert.Equal(2, noChange.ExitCode);
            Assert.Equal(4, rest.Requests.Count);
        });
    }

    [PostgresFact]
    public async Task RestSyncRestartsAfterPartialCatchUpAndReconcilesOverlapWithoutDuplicates()
    {
        await WithBulkDatabase(async source =>
        {
            var interrupted = new SyncSource { Before = page => page.Start >= RestSyncTests.Start.AddMinutes(2)
                ? Task.FromException(new IOException("Interrupted after committed page.")) : Task.CompletedTask };
            await Assert.ThrowsAsync<IOException>(() => SyncCase(WriterLock(source), interrupted, 6)
                .ExecuteAsync("BTCUSDT", RestSyncTests.Start, default));
            Assert.Equal(RestSyncTests.Start.AddMinutes(2).UtcDateTime, await Scalar(source, "SELECT cursor_time FROM sync_progress"));
            Assert.Equal(2L, await Scalar(source, "SELECT count(*) FROM candles"));
            var resumed = new SyncSource();
            var result = await SyncCase(WriterLock(source), resumed, 6).ExecuteAsync("BTCUSDT", null, default);
            Assert.Equal(RestSyncTests.Start.AddMinutes(1), resumed.Requests[0].Start);
            Assert.Equal(0, result.ExitCode);
            Assert.Equal(6L, await Scalar(source, "SELECT count(*) FROM candles"));
            Assert.Equal(RestSyncTests.Start.AddMinutes(6).UtcDateTime, await Scalar(source, "SELECT cursor_time FROM sync_progress"));
        });
    }

    [PostgresFact]
    public async Task RestSyncEmptyAndShortPagesPreserveUnresolvedObservationsAndAdvanceOnlyAuditedRanges()
    {
        await WithBulkDatabase(async source =>
        {
            var rest = new SyncSource { Select = page => page.Start == RestSyncTests.Start ? [] : [SyncCandle(2)] };
            var result = await SyncCase(WriterLock(source), rest, 4).ExecuteAsync("BTCUSDT", RestSyncTests.Start, default);
            Assert.Equal(3, result.ExitCode);
            Assert.Equal(3, result.MissingIntervals);
            Assert.Equal(2L, await Scalar(source, "SELECT count(*) FROM sync_pages"));
            Assert.Equal(3L, await Scalar(source, "SELECT sum(missing_intervals)::bigint FROM sync_pages"));
            Assert.Equal(RestSyncTests.Start.AddMinutes(4).UtcDateTime, await Scalar(source, "SELECT cursor_time FROM sync_progress"));
            var next = await SyncCase(WriterLock(source), new SyncSource(), 5).ExecuteAsync("BTCUSDT", null, default);
            Assert.Equal(0, next.ExitCode);
            Assert.Equal(3L, await Scalar(source, "SELECT sum(missing_intervals)::bigint FROM sync_pages"));
        });
    }

    [PostgresFact]
    public async Task RestSyncConflictAndProgressFailureRollBackCandlesAuditAndCursor()
    {
        await WithBulkDatabase(async source =>
        {
            await SyncCase(WriterLock(source), new SyncSource(), 2).ExecuteAsync("BTCUSDT", RestSyncTests.Start, default);
            var conflict = new SyncSource { Select = page => [new(page.Start, 2, 2, 2, 2, 0), SyncCandle(2)] };
            await Assert.ThrowsAsync<InvalidDataException>(() => SyncCase(WriterLock(source), conflict, 3).ExecuteAsync("BTCUSDT", null, default));
            await using (var reject = source.CreateCommand("ALTER TABLE sync_progress ADD CONSTRAINT reject_sync_revision CHECK(revision=1)"))
                await reject.ExecuteNonQueryAsync();
            await Assert.ThrowsAnyAsync<Exception>(() => SyncCase(WriterLock(source), new SyncSource(), 3).ExecuteAsync("BTCUSDT", null, default));
            Assert.Equal(2L, await Scalar(source, "SELECT count(*) FROM candles"));
            Assert.Equal(1L, await Scalar(source, "SELECT count(*) FROM sync_pages"));
            Assert.Equal(RestSyncTests.Start.AddMinutes(2).UtcDateTime, await Scalar(source, "SELECT cursor_time FROM sync_progress"));
        });
    }

    [PostgresFact]
    public async Task RestSyncLostAcknowledgementReloadsCommittedStateOnNextInvocation()
    {
        await WithBulkDatabase(async source =>
        {
            await SeedCoverageAsync(source);
            await Assert.ThrowsAsync<IOException>(() => SyncCase(new LostSyncAckLock(WriterLock(source)), new SyncSource(), 4)
                .ExecuteAsync("BTCUSDT", RestSyncTests.Start, default));
            Assert.Equal(RestSyncTests.Start.AddMinutes(2).UtcDateTime, await Scalar(source, "SELECT cursor_time FROM sync_progress"));
            Assert.Equal(RestSyncTests.Start.AddMinutes(2).UtcDateTime, await CoverageEnd(source));
            await SyncCase(WriterLock(source), new SyncSource(), 4).ExecuteAsync("BTCUSDT", null, default);
            Assert.Equal(4L, await Scalar(source, "SELECT count(*) FROM candles"));
            Assert.Equal(3L, await Scalar(source, "SELECT count(*) FROM sync_pages"));
            Assert.Equal(RestSyncTests.Start.AddMinutes(4).UtcDateTime, await CoverageEnd(source));
            Assert.Equal(3L, await Scalar(source, "SELECT count(*) FROM market_coverage_changes WHERE change_kind='RestSync'"));
        });
    }

    [PostgresFact]
    public async Task RestSyncSharesArchiveWriterLockAndLostSessionCannotReconnect()
    {
        await WithBulkDatabase(async source =>
        {
            var market = RestSyncTests.Market(0, 2);
            await using var archiveOwner = await WriterLock(source).AcquireAsync(market, default);
            var rest = new SyncSource();
            await Assert.ThrowsAsync<WriterLockTimeoutException>(() => SyncCase(WriterLock(source, TimeSpan.FromMilliseconds(100)), rest, 2)
                .ExecuteAsync("BTCUSDT", RestSyncTests.Start, default));
            Assert.Empty(rest.Requests);
            var progress = await archiveOwner.Sync.LoadAsync(market, RestSyncTests.Start, default);
            Assert.True((bool)(await Scalar(source, """
                SELECT pg_terminate_backend(pid) FROM pg_stat_activity
                WHERE application_name=current_setting('application_name') AND pid<>pg_backend_pid()
                    AND pid IN (SELECT pid FROM pg_locks WHERE locktype='advisory' AND granted) LIMIT 1
                """))!);
            await Assert.ThrowsAnyAsync<Exception>(() => archiveOwner.Sync.LoadAsync(market, null, default));
            await using var replacement = await WriterLock(source).AcquireAsync(market, default);
            await Assert.ThrowsAsync<WriterLockLostException>(() => archiveOwner.Sync.CommitAsync(market, progress, Guid.NewGuid(), SyncResponse(market, [SyncCandle(0)]), default));
            await replacement.Sync.CommitAsync(market, progress, Guid.NewGuid(), SyncResponse(market, [SyncCandle(0)]), default);
            Assert.Equal(1L, await Scalar(source, "SELECT count(*) FROM candles"));
        });
    }

    [PostgresFact]
    public async Task RestSyncCancellationInsideAuditRollsBackAndReleasesWriter()
    {
        await WithBulkDatabase(async source =>
        {
            await using (var trigger = source.CreateCommand("""
                CREATE FUNCTION pause_sync_audit() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN PERFORM pg_sleep(30); RETURN NEW; END $$;
                CREATE TRIGGER pause_sync_audit AFTER INSERT ON sync_pages FOR EACH ROW EXECUTE FUNCTION pause_sync_audit();
                """)) await trigger.ExecuteNonQueryAsync();
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var pending = SyncCase(WriterLock(source), new SyncSource(), 2).ExecuteAsync("BTCUSDT", RestSyncTests.Start, cancel.Token);
            bool sleeping = false;
            for (int attempt = 0; attempt < 100; attempt++)
            {
                if ((long)(await Scalar(source, "SELECT count(*) FROM pg_stat_activity WHERE application_name=current_setting('application_name') AND wait_event='PgSleep'"))! > 0)
                { sleeping = true; break; }
                await Task.Delay(20);
            }
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
            Assert.True(sleeping);
            Assert.Equal(0L, await Scalar(source, "SELECT count(*) FROM candles"));
            Assert.Equal(0L, await Scalar(source, "SELECT count(*) FROM sync_progress"));
            Assert.Equal(0L, await Scalar(source, "SELECT count(*) FROM sync_pages"));
            await using var released = await WriterLock(source).AcquireAsync(RestSyncTests.Market(0, 2), default);
        });
    }

    private static Candle SyncCandle(int minute) => new(RestSyncTests.Start.AddMinutes(minute), 1.5m, 2, 1, 1.5m, 0);
    private static RestCandlePage SyncResponse(ImportRequest page, IReadOnlyList<Candle> candles) =>
        new(new($"https://api.binance.com/api/v3/klines?symbol={page.Instrument}&interval=1m&startTime={page.Start.ToUnixTimeMilliseconds()}&endTime={page.End.ToUnixTimeMilliseconds() - 1}"),
            RestSyncTests.Start.AddDays(1), new string('a', 64), candles);
    private static SynchronizeRestTail SyncCase(IMarketWriterLock writer, IRestCandleSource rest, int cutoff) =>
        new(writer, rest, new RestSyncTests.Clock(RestSyncTests.Start.AddMinutes(cutoff).AddSeconds(30)),
            Options.Create(new RestSyncOptions { PageMinutes = 2, OverlapMinutes = 1 }), NullLogger<SynchronizeRestTail>.Instance);
    private sealed class SyncSource : IRestCandleSource
    {
        public List<ImportRequest> Requests { get; } = [];
        public Func<ImportRequest, Task>? Before { get; init; }
        public Func<ImportRequest, IReadOnlyList<Candle>>? Select { get; init; }
        public async Task<RestCandlePage> FetchAsync(ImportRequest page, CancellationToken cancellationToken)
        {
            Requests.Add(page);
            if (Before is not null) await Before(page);
            cancellationToken.ThrowIfCancellationRequested();
            var candles = Select?.Invoke(page) ?? Enumerable.Range((int)(page.Start - RestSyncTests.Start).TotalMinutes,
                (int)(page.End - page.Start).TotalMinutes).Select(SyncCandle).ToArray();
            return SyncResponse(page, candles);
        }
    }
    private sealed class LostSyncAckLock(IMarketWriterLock inner) : IMarketWriterLock
    {
        public async Task<IMarketWriterLease> AcquireAsync(ImportRequest market, CancellationToken cancellationToken) =>
            new LostSyncAckLease(await inner.AcquireAsync(market, cancellationToken));
    }
    private sealed class LostSyncAckLease(IMarketWriterLease inner) : IMarketWriterLease
    {
        public ICandleStore Candles => inner.Candles;
        public IImportRecoveryStore Recovery => inner.Recovery;
        public ISyncProgressStore Sync => new LostSyncAckStore(inner.Sync);
        public IRepairStore Repair => inner.Repair;
        public CancellationToken OwnershipLost => inner.OwnershipLost;
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
    private sealed class LostSyncAckStore(ISyncProgressStore inner) : ISyncProgressStore
    {
        public Task<SyncProgress> LoadAsync(ImportRequest market, DateTimeOffset? bootstrap, CancellationToken cancellationToken) => inner.LoadAsync(market, bootstrap, cancellationToken);
        public async Task<SyncProgress> CommitAsync(ImportRequest page, SyncProgress expected, Guid runId, RestCandlePage response, CancellationToken cancellationToken)
        {
            await inner.CommitAsync(page, expected, runId, response, cancellationToken);
            throw new IOException("Simulated lost commit acknowledgement.");
        }
    }
}
