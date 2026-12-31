using System.Runtime.CompilerServices;
using CandleForge.Application.Configuration;
using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;
using CandleForge.Application.UseCases;
using CandleForge.Domain;
using CandleForge.Infrastructure.Adapters.PostgreSql;
using Microsoft.Extensions.Options;
using Npgsql;
using Xunit;

namespace CandleForge.Tests;

public sealed partial class PostgresTests
{
    [PostgresFact]
    public async Task BulkCopyPreservesPrecisionAndIdempotentSourceAssociations()
    {
        await WithBulkDatabase(async dataSource =>
        {
            const int count = 2500;
            var market = BulkMarket(count);
            var store = new PostgresImportRecoveryStore(dataSource, TimeProvider.System);
            var pending = await store.GetOrCreateAsync(market, RecoverySource, default);
            var work = await store.TransitionAsync(pending.RunId, pending.Revision, ImportWorkState.Running, null, default);
            var pipeline = BulkPipeline(store);
            var completed = await pipeline.ExecuteAsync(work, work.Source, BulkBatches(count), default);
            Assert.Equal(ImportWorkState.Completed, completed.State);
            Assert.Equal(count, completed.NextSourceRow);
            Assert.Equal(market.End, completed.NextPageStart);
            await using (var read = dataSource.CreateCommand("SELECT count(*), min(open), min(volume) FROM candles"))
            await using (var reader = await read.ExecuteReaderAsync())
            {
                await reader.ReadAsync();
                Assert.Equal(count, reader.GetInt64(0));
                Assert.Equal(1.1234567890123456789012345678m, reader.GetDecimal(1));
                Assert.Equal(0m, reader.GetDecimal(2));
            }
            Assert.Equal(3L, await Scalar(dataSource, "SELECT count(*) FROM import_pages"));
            Assert.Equal(completed, await store.GetOrCreateAsync(market, RecoverySource, default));
            var revised = await store.GetOrCreateAsync(market, new(RecoverySource.Origin, new string('b', 64)), default);
            revised = await store.TransitionAsync(revised.RunId, revised.Revision, ImportWorkState.Running, null, default);
            await pipeline.ExecuteAsync(revised, revised.Source, BulkBatches(count), default);
            Assert.Equal((long)count, await Scalar(dataSource, "SELECT count(*) FROM candles"));
            Assert.Equal(6L, await Scalar(dataSource, "SELECT count(*) FROM import_pages"));
            Assert.Null(await Scalar(dataSource, "SELECT to_regclass('pg_temp.candle_import_batch')::text"));
        });
    }

    [PostgresFact]
    public async Task BulkConflictAndCheckpointFailureRollBackEveryWrite()
    {
        await WithBulkDatabase(async dataSource =>
        {
            var store = new PostgresImportRecoveryStore(dataSource, TimeProvider.System);
            var pending = await store.GetOrCreateAsync(BulkMarket(3), RecoverySource, default);
            var work = await store.TransitionAsync(pending.RunId, pending.Revision, ImportWorkState.Running, null, default);
            var first = new SourceImportPage(0, 2, RecoveryStart, RecoveryStart.AddMinutes(2), [BulkCandle(0), BulkCandle(1)], 0, false);
            await using (var reject = dataSource.CreateCommand("ALTER TABLE import_work ADD CONSTRAINT reject_bulk_progress CHECK (next_source_row = 0)"))
                await reject.ExecuteNonQueryAsync();
            await Assert.ThrowsAsync<PostgresException>(() => store.CommitPageAsync(work.RunId, work.Revision, first, default));
            Assert.Equal(work, await store.GetAsync(work.RunId, default));
            Assert.Equal(0L, await Scalar(dataSource, "SELECT count(*) FROM candles"));
            Assert.Equal(0L, await Scalar(dataSource, "SELECT count(*) FROM import_pages"));
            await using (var allow = dataSource.CreateCommand("ALTER TABLE import_work DROP CONSTRAINT reject_bulk_progress"))
                await allow.ExecuteNonQueryAsync();
            await store.CommitPageAsync(work.RunId, work.Revision, first, default);
            var revised = await store.GetOrCreateAsync(BulkMarket(3), new(RecoverySource.Origin, new string('b', 64)), default);
            revised = await store.TransitionAsync(revised.RunId, revised.Revision, ImportWorkState.Running, null, default);
            var conflict = new SourceImportPage(0, 3, RecoveryStart, RecoveryStart.AddMinutes(3),
                [new(RecoveryStart, 2, 2, 2, 2, 0), BulkCandle(1), BulkCandle(2)], 0, true);
            await Assert.ThrowsAsync<InvalidDataException>(() => store.CommitPageAsync(revised.RunId, revised.Revision, conflict, default));
            Assert.Equal(revised, await store.GetAsync(revised.RunId, default));
            Assert.Equal(2L, await Scalar(dataSource, "SELECT count(*) FROM candles"));
            Assert.Equal(1L, await Scalar(dataSource, "SELECT count(*) FROM import_pages"));
            Assert.Null(await Scalar(dataSource, "SELECT to_regclass('pg_temp.candle_import_batch')::text"));
        });
    }

    [PostgresFact]
    public async Task RejectedRowsAndAffectedIntervalsCommitAtomicallyWithCheckpoint()
    {
        await WithBulkDatabase(async data =>
        {
            var market = BulkMarket(3);
            var store = new PostgresImportRecoveryStore(data, TimeProvider.System);
            var pending = await store.GetOrCreateAsync(market, RecoverySource, default);
            var work = await store.TransitionAsync(pending.RunId, pending.Revision, ImportWorkState.Running, null, default);
            var page = new SourceImportPage(0, 3, market.Start, market.End, [BulkCandle(2)], 2, true)
            {
                Rejections = [
                    new(0, market.Start, market.Start.AddSeconds(20), "short", "InvalidClosingTimestamp"),
                    new(1, market.Start.AddSeconds(20), market.Start.AddMinutes(1).AddSeconds(20), "shifted", "InvalidMinuteAlignment")
                ]
            };
            await using (var reject = data.CreateCommand("ALTER TABLE import_work ADD CONSTRAINT reject_anomaly_progress CHECK (next_source_row=0)"))
                await reject.ExecuteNonQueryAsync();
            await Assert.ThrowsAsync<PostgresException>(() => store.CommitPageAsync(work.RunId, work.Revision, page, default));
            Assert.Equal(0L, await Scalar(data, "SELECT count(*) FROM archive_rejections"));
            Assert.Equal(0L, await Scalar(data, "SELECT count(*) FROM archive_anomaly_intervals"));
            Assert.Equal(0L, await Scalar(data, "SELECT count(*) FROM candles"));
            Assert.Equal(work, await store.GetAsync(work.RunId, default));
            await using (var allow = data.CreateCommand("ALTER TABLE import_work DROP CONSTRAINT reject_anomaly_progress"))
                await allow.ExecuteNonQueryAsync();
            var committed = await store.CommitPageAsync(work.RunId, work.Revision, page, default);
            Assert.Equal(3, committed.NextSourceRow);
            Assert.Equal(ImportWorkState.Completed, committed.State);
            Assert.Equal(2L, await Scalar(data, "SELECT count(*) FROM archive_rejections"));
            Assert.Equal(2L, await Scalar(data, "SELECT count(*) FROM archive_anomaly_intervals"));
            Assert.Equal(1L, await Scalar(data, "SELECT count(*) FROM candles"));
            var summary = await store.ReadAnomalySummaryAsync(market, default);
            Assert.Equal(2, summary.UnresolvedIntervals);
            Assert.Equal(2, summary.RejectedRecords);
            var overlap = new ImportRequest(market.Instrument, 60, market.Start.AddMinutes(1), market.End, market.Provider);
            var second = await store.GetOrCreateAsync(overlap, RecoverySource, default);
            second = await store.TransitionAsync(second.RunId, second.Revision, ImportWorkState.Running, null, default);
            await store.CommitPageAsync(second.RunId, second.Revision,
                new SourceImportPage(0, 3, overlap.Start, overlap.End, [BulkCandle(2)], 1, true)
                { Rejections = [page.Rejections[1]] }, default);
            Assert.Equal(2L, await Scalar(data, "SELECT count(*) FROM archive_rejections"));
            Assert.Equal(2L, await Scalar(data, "SELECT count(*) FROM archive_anomaly_intervals"));
        });
    }

    [PostgresFact]
    public async Task RejectionOnlyCheckpointCanResumeWithoutAdvancingTimeBoundary()
    {
        await WithBulkDatabase(async data =>
        {
            var market = BulkMarket(2);
            var store = new PostgresImportRecoveryStore(data, TimeProvider.System);
            var pending = await store.GetOrCreateAsync(market, RecoverySource, default);
            var work = await store.TransitionAsync(pending.RunId, pending.Revision, ImportWorkState.Running, null, default);
            var checkpoint = await store.CommitPageAsync(work.RunId, work.Revision,
                new SourceImportPage(0, 1, market.Start, market.Start, [], 0, false)
                { Rejections = [new(0, market.Start.AddSeconds(1), market.Start.AddSeconds(10), "fixture", "InvalidMinuteAlignment")] },
                default);
            Assert.Equal(1, checkpoint.NextSourceRow);
            Assert.Equal(market.Start, checkpoint.NextPageStart);
            Assert.Equal(0, checkpoint.PageCount);
            var resumed = await store.TransitionAsync(checkpoint.RunId, checkpoint.Revision, ImportWorkState.Running, null, default);
            var final = await store.CommitPageAsync(resumed.RunId, resumed.Revision,
                new(1, 2, market.Start, market.End, [BulkCandle(1)], 1, true), default);
            Assert.Equal(ImportWorkState.Completed, final.State);
            Assert.Equal(1, final.MissingIntervals);
            Assert.Equal(1L, await Scalar(data, "SELECT count(*) FROM archive_rejections"));
        });
    }

    [PostgresFact]
    public async Task BulkCommitLostAcknowledgementReloadsBothBoundariesWithoutDuplicateAudits()
    {
        await WithBulkDatabase(async dataSource =>
        {
            var store = new PostgresImportRecoveryStore(dataSource, TimeProvider.System);
            var pending = await store.GetOrCreateAsync(BulkMarket(3), RecoverySource, default);
            var work = await store.TransitionAsync(pending.RunId, pending.Revision, ImportWorkState.Running, null, default);
            await Assert.ThrowsAsync<IOException>(() => BulkPipeline(new LostAcknowledgementStore(store), 1)
                .ExecuteAsync(work, work.Source, BulkBatches(3, 1), default));
            var reloaded = (await store.GetAsync(work.RunId, default))!;
            Assert.Equal(1, reloaded.NextSourceRow);
            Assert.Equal(RecoveryStart.AddMinutes(1), reloaded.NextPageStart);
            await Assert.ThrowsAsync<InvalidOperationException>(() => BulkPipeline(store, 1).ExecuteAsync(reloaded,
                new(reloaded.Source.Origin, new string('b', 64)), BulkBatches(3, 1, 1), default));
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.CommitPageAsync(work.RunId, work.Revision,
                new(0, 1, RecoveryStart, RecoveryStart.AddMinutes(1), [BulkCandle(0)], 0, false), default));
            var completed = await BulkPipeline(store, 1).ExecuteAsync(reloaded, reloaded.Source, BulkBatches(3, 1, 1), default);
            Assert.Equal(3, completed.NextSourceRow);
            Assert.Equal(3L, await Scalar(dataSource, "SELECT count(*) FROM candles"));
            Assert.Equal(3L, await Scalar(dataSource, "SELECT count(*) FROM import_pages"));
        });
    }

    [PostgresFact]
    public async Task ParserWaitDoesNotHoldDatabaseTransactionAndLimitsApplyBeforeWrites()
    {
        await WithBulkDatabase(async dataSource =>
        {
            var store = new PostgresImportRecoveryStore(dataSource, TimeProvider.System);
            var pending = await store.GetOrCreateAsync(BulkMarket(2), RecoverySource, default);
            var work = await store.TransitionAsync(pending.RunId, pending.Revision, ImportWorkState.Running, null, default);
            var limited = new PostgresImportRecoveryStore(dataSource, TimeProvider.System,
                Options.Create(new ArchivePersistenceOptions { MaxCandlesPerPage = 1 }));
            await Assert.ThrowsAsync<ArgumentException>(() => limited.CommitPageAsync(work.RunId, work.Revision,
                new(0, 2, RecoveryStart, RecoveryStart.AddMinutes(2), [BulkCandle(0), BulkCandle(1)], 0, true), default));
            Assert.Equal(0L, await Scalar(dataSource, "SELECT count(*) FROM candles"));
            async IAsyncEnumerable<ArchiveCandleBatch> Read()
            {
                yield return new(0, 1, [BulkCandle(0)], false);
                yield return new(1, 2, [BulkCandle(1)], false);
                await using var check = dataSource.CreateCommand("""
                    SELECT count(*) FROM pg_stat_activity WHERE application_name = current_setting('application_name')
                      AND pid <> pg_backend_pid() AND xact_start IS NOT NULL
                    """);
                Assert.Equal(0L, await check.ExecuteScalarAsync());
                yield return new(2, 2, [], true);
            }
            var completed = await BulkPipeline(limited, 1).ExecuteAsync(work, work.Source, Read(), default);
            Assert.Equal(ImportWorkState.Completed, completed.State);
        });
    }

    [PostgresFact]
    public async Task CancellationDuringAuditAfterCopyRollsBackCandlesAndProgress()
    {
        await WithBulkDatabase(async dataSource =>
        {
            var store = new PostgresImportRecoveryStore(dataSource, TimeProvider.System);
            var pending = await store.GetOrCreateAsync(BulkMarket(2), RecoverySource, default);
            var work = await store.TransitionAsync(pending.RunId, pending.Revision, ImportWorkState.Running, null, default);
            await using (var trigger = dataSource.CreateCommand("""
                CREATE FUNCTION pause_bulk_audit() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN PERFORM pg_sleep(30); RETURN NEW; END $$;
                CREATE TRIGGER pause_bulk_audit AFTER INSERT ON import_pages
                FOR EACH ROW EXECUTE FUNCTION pause_bulk_audit();
                """)) await trigger.ExecuteNonQueryAsync();
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var commit = store.CommitPageAsync(work.RunId, work.Revision,
                new(0, 2, RecoveryStart, RecoveryStart.AddMinutes(2), [BulkCandle(0), BulkCandle(1)], 0, true), cancellation.Token);
            var sleeping = false;
            for (var attempt = 0; attempt < 100; attempt++)
            {
                if ((long)(await Scalar(dataSource, """
                    SELECT count(*) FROM pg_stat_activity WHERE application_name = current_setting('application_name') AND wait_event = 'PgSleep'
                    """))! > 0) { sleeping = true; break; }
                await Task.Delay(20);
            }
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => commit);
            Assert.True(sleeping, "The audit trigger must be reached before cancelling the transaction.");
            Assert.Equal(work, await store.GetAsync(work.RunId, default));
            Assert.Equal(0L, await Scalar(dataSource, "SELECT count(*) FROM candles"));
            Assert.Equal(0L, await Scalar(dataSource, "SELECT count(*) FROM import_pages"));
        });
    }

    [PostgresFact]
    public async Task IndependentBulkTransactionsKeepStagingAndSeriesIsolated()
    {
        await WithBulkDatabase(async dataSource =>
        {
            var store = new PostgresImportRecoveryStore(dataSource, TimeProvider.System);
            var first = await store.GetOrCreateAsync(BulkMarket(50), RecoverySource, default);
            var second = await store.GetOrCreateAsync(new("ETHUSDT", 60, RecoveryStart, RecoveryStart.AddMinutes(50), MarketProviders.BinanceSpot), RecoverySource, default);
            first = await store.TransitionAsync(first.RunId, first.Revision, ImportWorkState.Running, null, default);
            second = await store.TransitionAsync(second.RunId, second.Revision, ImportWorkState.Running, null, default);
            var completed = await Task.WhenAll(BulkPipeline(store).ExecuteAsync(first, first.Source, BulkBatches(50), default),
                BulkPipeline(store).ExecuteAsync(second, second.Source, BulkBatches(50), default));
            Assert.All(completed, result => Assert.Equal(ImportWorkState.Completed, result.State));
            Assert.Equal(100L, await Scalar(dataSource, "SELECT count(*) FROM candles"));
            Assert.Equal(2L, await Scalar(dataSource, "SELECT count(DISTINCT instrument) FROM candles"));
        });
    }

    private static ImportRequest BulkMarket(int count) => new("BTCUSDT", 60, RecoveryStart, RecoveryStart.AddMinutes(count), MarketProviders.BinanceSpot);
    private static Candle BulkCandle(int minute) => new(RecoveryStart.AddMinutes(minute), 1.1234567890123456789012345678m, 2, 1, 1.5m, 0);
    private static PersistArchivePages BulkPipeline(IImportRecoveryStore store, int size = 1000) =>
        new(store, new(Options.Create(new ArchivePersistenceOptions { MaxCandlesPerPage = size })));
    private static async IAsyncEnumerable<ArchiveCandleBatch> BulkBatches(int count, int size = 1000, int from = 0)
    {
        for (var row = from; row < count; row += size)
        {
            var end = Math.Min(row + size, count);
            yield return new(row, end, Enumerable.Range(row, end - row).Select(BulkCandle).ToArray(), end == count);
        }
        await Task.CompletedTask;
    }
    private static async Task<object?> Scalar(NpgsqlDataSource source, string sql)
    {
        await using var command = source.CreateCommand(sql);
        var result = await command.ExecuteScalarAsync();
        return result is DBNull ? null : result;
    }
    private static async Task WithBulkDatabase(Func<NpgsqlDataSource, Task> test)
    {
        var schema = "test_" + Guid.NewGuid().ToString("N");
        var connectionString = Environment.GetEnvironmentVariable("CANDLE_FORGE_TEST_DATABASE")!;
        await using var admin = NpgsqlDataSource.Create(connectionString);
        try
        {
            await MigrateAsync(schema);
            var settings = new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = schema, ApplicationName = schema };
            await using var source = NpgsqlDataSource.Create(settings.ConnectionString);
            await test(source);
        }
        finally
        {
            await using var drop = admin.CreateCommand($"DROP SCHEMA IF EXISTS {schema} CASCADE");
            await drop.ExecuteNonQueryAsync();
        }
    }

    private sealed class LostAcknowledgementStore(IImportRecoveryStore inner) : IImportRecoveryStore
    {
        public Task<ImportWork> GetOrCreateAsync(ImportRequest market, ImportSource source, CancellationToken token) => inner.GetOrCreateAsync(market, source, token);
        public Task<ImportWork?> GetAsync(Guid runId, CancellationToken token) => inner.GetAsync(runId, token);
        public Task<ImportWork> TransitionAsync(Guid runId, long revision, ImportWorkState target, string? error, CancellationToken token) => inner.TransitionAsync(runId, revision, target, error, token);
        public async Task<ImportWork> CommitPageAsync(Guid runId, long revision, SourceImportPage page, CancellationToken token)
        {
            await inner.CommitPageAsync(runId, revision, page, token);
            throw new IOException("Simulated lost commit acknowledgement.");
        }
    }
}
