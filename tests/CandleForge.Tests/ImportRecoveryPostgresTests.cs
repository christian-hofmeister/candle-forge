using CandleForge.Application.Contracts;
using CandleForge.Domain;
using CandleForge.Infrastructure.Adapters.PostgreSql;
using Npgsql;
using Xunit;

namespace CandleForge.Tests;

public sealed partial class PostgresTests
{
    private static readonly DateTimeOffset RecoveryStart = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static ImportRequest RecoveryMarket => new("BTCUSDT", 60, RecoveryStart, RecoveryStart.AddMinutes(2), MarketProviders.BinanceSpot);
    private static ImportSource RecoverySource => new("https://example.test/month.zip", new string('a', 64), new string('a', 64));

    [PostgresFact]
    public async Task SourceIdentityStateTransitionsAndAtomicRecovery()
    {
        var schema = "test_" + Guid.NewGuid().ToString("N");
        var connectionString = Environment.GetEnvironmentVariable("CANDLE_FORGE_TEST_DATABASE")!;
        await using var admin = NpgsqlDataSource.Create(connectionString);
        try
        {
            await MigrateAsync(schema);
            await using var dataSource = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = schema }.ConnectionString);
            var store = new PostgresImportRecoveryStore(dataSource, TimeProvider.System);
            var market = RecoveryMarket;
            var pending = await store.GetOrCreateAsync(market, RecoverySource, default);
            Assert.Equal(ImportWorkState.Pending, pending.State);
            Assert.Equal(0, pending.NextSourceRow);
            Assert.Equal(pending, await store.GetOrCreateAsync(market, RecoverySource, default));
            var concurrentRegistrations = await Task.WhenAll(Enumerable.Range(0, 4)
                .Select(_ => store.GetOrCreateAsync(market, RecoverySource, default)));
            Assert.All(concurrentRegistrations, registered => Assert.Equal(pending, registered));
            Assert.Equal(RecoverySource, (await store.GetAsync(pending.RunId, default))!.Source);
            Assert.Null(await store.GetAsync(Guid.NewGuid(), default));

            var revised = new ImportSource(RecoverySource.Origin, new string('b', 64));
            var changed = await store.GetOrCreateAsync(market, revised, default);
            Assert.NotEqual(pending.RunId, changed.RunId);
            Assert.Equal("Unavailable", changed.Source.ChecksumStatus);
            Assert.Equal(0, changed.NextSourceRow);
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.GetOrCreateAsync(market,
                new(RecoverySource.Origin, RecoverySource.ContentSha256), default));
            var differentRange = new ImportRequest(market.Instrument, 60, market.Start, market.End.AddMinutes(1), market.Provider);
            Assert.NotEqual(pending.RunId, (await store.GetOrCreateAsync(differentRange, RecoverySource, default)).RunId);
            var differentSeries = new ImportRequest("ETHUSDT", 60, market.Start, market.End, market.Provider);
            Assert.NotEqual(pending.RunId, (await store.GetOrCreateAsync(differentSeries, RecoverySource, default)).RunId);

            var running = await store.TransitionAsync(pending.RunId, pending.Revision, ImportWorkState.Running, null, default);
            SourceImportPage first = new(0, 10, market.Start, market.Start.AddMinutes(1), [new(market.Start, 1, 1, 1, 1, 0)], 0, false);
            // Force a failure after the candle/page writes and before the checkpoint update can commit.
            await using (var reject = dataSource.CreateCommand("ALTER TABLE import_work ADD CONSTRAINT reject_progress CHECK (next_source_row = 0)"))
                await reject.ExecuteNonQueryAsync();
            await Assert.ThrowsAsync<PostgresException>(() => store.CommitPageAsync(running.RunId, running.Revision, first, default));
            Assert.Equal(running, await store.GetAsync(running.RunId, default));
            await using (var count = dataSource.CreateCommand("SELECT (SELECT count(*) FROM candles) + (SELECT count(*) FROM import_pages)"))
                Assert.Equal(0L, await count.ExecuteScalarAsync());
            await using (var allow = dataSource.CreateCommand("ALTER TABLE import_work DROP CONSTRAINT reject_progress"))
                await allow.ExecuteNonQueryAsync();

            var competingCommits = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
            {
                try
                {
                    await store.CommitPageAsync(running.RunId, running.Revision, first, default);
                    return true;
                }
                catch (InvalidOperationException) { return false; }
            }));
            Assert.Single(competingCommits, succeeded => succeeded);
            var committed = (await new PostgresImportRecoveryStore(dataSource, TimeProvider.System).GetAsync(running.RunId, default))!;
            Assert.Equal(10, committed.NextSourceRow);
            Assert.Equal(running.Revision + 1, committed.Revision);
            // An acknowledgement lost after commit cannot commit the page a second time.
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.CommitPageAsync(running.RunId, running.Revision, first, default));
            var failed = await store.TransitionAsync(committed.RunId, committed.Revision, ImportWorkState.Failed, "InvalidDataException", default);
            Assert.Equal(10, failed.NextSourceRow);
            Assert.Equal("InvalidDataException", failed.ErrorCode);
            var resumed = await store.TransitionAsync(failed.RunId, failed.Revision, ImportWorkState.Running, null, default);
            Assert.Null(resumed.ErrorCode);
            // Reclaim Running work after process death. The previous revision can no longer write.
            var reclaimed = await store.TransitionAsync(resumed.RunId, resumed.Revision, ImportWorkState.Running, null, default);
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.TransitionAsync(resumed.RunId, resumed.Revision, ImportWorkState.Cancelled, null, default));
            var cancelled = await store.TransitionAsync(reclaimed.RunId, reclaimed.Revision, ImportWorkState.Cancelled, null, default);
            var restarted = await store.TransitionAsync(cancelled.RunId, cancelled.Revision, ImportWorkState.Running, null, default);
            SourceImportPage final = new(10, 12, market.Start.AddMinutes(1), market.End, [], 1, true);
            using (var cancellation = new CancellationTokenSource())
            {
                cancellation.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.CommitPageAsync(restarted.RunId, restarted.Revision, final, cancellation.Token));
            }
            Assert.Equal(restarted, await store.GetAsync(restarted.RunId, default));
            var completed = await store.CommitPageAsync(restarted.RunId, restarted.Revision, final, default);
            Assert.Equal(ImportWorkState.Completed, completed.State);
            Assert.Equal(12, completed.NextSourceRow);
            Assert.Equal(completed, await store.GetOrCreateAsync(market, RecoverySource, default));
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.TransitionAsync(completed.RunId, completed.Revision, ImportWorkState.Running, null, default));
            // Completed processing deliberately retains an audited missing interval.
            await using (var audit = dataSource.CreateCommand("SELECT sum(missing_intervals), max(source_row_end) FROM import_pages"))
            await using (var reader = await audit.ExecuteReaderAsync())
            {
                await reader.ReadAsync();
                Assert.Equal(1L, reader.GetInt64(0));
                Assert.Equal(12L, reader.GetInt64(1));
            }
            // Legacy persistence must not bypass the recovery state's revision guard.
            await Assert.ThrowsAsync<InvalidOperationException>(() => new PostgresCandleStore(dataSource).SavePageAsync(
                market, completed.RunId, market.Start, market.End, [], 2, default));
        }
        finally
        {
            await using var drop = admin.CreateCommand($"DROP SCHEMA IF EXISTS {schema} CASCADE");
            await drop.ExecuteNonQueryAsync();
        }
    }

    [PostgresFact]
    public async Task SourceConflictDoesNotOverwriteCandlesOrAdvanceCheckpoint()
    {
        var schema = "test_" + Guid.NewGuid().ToString("N");
        var connectionString = Environment.GetEnvironmentVariable("CANDLE_FORGE_TEST_DATABASE")!;
        await using var admin = NpgsqlDataSource.Create(connectionString);
        try
        {
            await MigrateAsync(schema);
            await using var dataSource = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = schema }.ConnectionString);
            var store = new PostgresImportRecoveryStore(dataSource, TimeProvider.System);
            var market = RecoveryMarket;
            var work = await store.GetOrCreateAsync(market, RecoverySource, default);
            work = await store.TransitionAsync(work.RunId, work.Revision, ImportWorkState.Running, null, default);
            SourceImportPage page = new(0, 2, market.Start, market.End,
                [new(market.Start, 1, 1, 1, 1, 0), new(market.Start.AddMinutes(1), 2, 2, 2, 2, 0)], 0, true);
            var original = await store.CommitPageAsync(work.RunId, work.Revision, page, default);
            var changed = await store.GetOrCreateAsync(market, new(RecoverySource.Origin, new string('b', 64)), default);
            changed = await store.TransitionAsync(changed.RunId, changed.Revision, ImportWorkState.Running, null, default);
            var conflicting = page with { Candles = [page.Candles[0], new(market.Start.AddMinutes(1), 3, 3, 3, 3, 0)] };
            await Assert.ThrowsAsync<InvalidDataException>(() => store.CommitPageAsync(changed.RunId, changed.Revision, conflicting, default));
            Assert.Equal(changed, await store.GetAsync(changed.RunId, default));
            Assert.Equal(original, await store.GetAsync(original.RunId, default));
            await using (var candle = dataSource.CreateCommand("SELECT max(close) FROM candles"))
                Assert.Equal(2m, await candle.ExecuteScalarAsync());
            // Identical values from a different source revision can be safely associated with their own audit.
            var identical = await store.CommitPageAsync(changed.RunId, changed.Revision, page, default);
            Assert.Equal(ImportWorkState.Completed, identical.State);
            await using var counts = dataSource.CreateCommand("SELECT count(*) FROM candles");
            Assert.Equal(2L, await counts.ExecuteScalarAsync());
        }
        finally
        {
            await using var drop = admin.CreateCommand($"DROP SCHEMA IF EXISTS {schema} CASCADE");
            await drop.ExecuteNonQueryAsync();
        }
    }

    [PostgresFact]
    public async Task V4UpgradePreservesV3AuditsAndSimulationSnapshots()
    {
        var schema = "test_" + Guid.NewGuid().ToString("N");
        var connectionString = Environment.GetEnvironmentVariable("CANDLE_FORGE_TEST_DATABASE")!;
        await using var admin = NpgsqlDataSource.Create(connectionString);
        try
        {
            await MigrateAsync(schema, "3");
            await using var dataSource = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = schema }.ConnectionString);
            await using (var seed = dataSource.CreateCommand("""
                INSERT INTO providers(code) VALUES ('coinbase-advanced');
                INSERT INTO candles(provider_id,instrument,interval_seconds,open_time,open,high,low,close,volume)
                SELECT id,'BTC-EUR',60,'2025-01-01Z',1,1,1,1,0 FROM providers;
                INSERT INTO import_runs(id,provider_id,instrument,interval_seconds,requested_start,requested_end)
                SELECT '11111111-1111-1111-1111-111111111111',id,'BTC-EUR',60,'2025-01-01Z','2025-01-01 00:01Z' FROM providers;
                INSERT INTO import_pages(run_id,start_time,end_time,candle_count,missing_intervals)
                VALUES ('11111111-1111-1111-1111-111111111111','2025-01-01Z','2025-01-01 00:01Z',1,0);
                """))
                await seed.ExecuteNonQueryAsync();
            var request = new SimulationRequest(new("BTC-EUR", 60, RecoveryStart, RecoveryStart.AddMinutes(1)), 1000, new BreakoutParameters(1, 1, 50));
            var snapshot = await new PostgresSimulationStore(dataSource).StartAsync(request, RecoveryStart.AddDays(1), default);
            await MigrateAsync(schema);
            await MigrateAsync(schema);
            await using (var preserved = dataSource.CreateCommand("""
                SELECT (SELECT count(*) FROM candles), (SELECT count(*) FROM import_pages WHERE source_row_start IS NULL AND source_row_end IS NULL),
                    (SELECT count(*) FROM import_runs WHERE source_id IS NULL), (SELECT count(*) FROM simulation_candles),
                    (SELECT count(*) FROM simulation_runs WHERE instrument = 'BTC-EUR'), (SELECT count(*) FROM import_work)
                """))
            await using (var reader = await preserved.ExecuteReaderAsync())
            {
                await reader.ReadAsync();
                for (var index = 0; index < 5; index++) Assert.Equal(1L, reader.GetInt64(index));
                Assert.Equal(0L, reader.GetInt64(5));
            }
            await using var retained = dataSource.CreateCommand("SELECT close FROM simulation_candles WHERE run_id = $1");
            retained.Parameters.AddWithValue(snapshot.RunId);
            Assert.Equal(Assert.Single(snapshot.Candles).Close, await retained.ExecuteScalarAsync());
        }
        finally
        {
            await using var drop = admin.CreateCommand($"DROP SCHEMA IF EXISTS {schema} CASCADE");
            await drop.ExecuteNonQueryAsync();
        }
    }
}
