using CandleForge.Application.Contracts;
using CandleForge.Infrastructure.Adapters.PostgreSql;
using Npgsql;
using Xunit;

namespace CandleForge.Tests;

public sealed partial class PostgresTests
{
    [PostgresFact]
    public async Task AuditTimestampsInitializeNewMetadataAndLeaveEventTablesUnchanged()
    {
        await WithBulkDatabase(async source =>
        {
            var before = await AuditClock(source);
            await SeedAuditMetadata(source);
            var after = await AuditClock(source);
            var times = await ReadAuditTimes(source);
            Assert.Equal(5, times.Count);
            foreach (var (table, audit) in times)
            {
                Assert.NotNull(audit.Created);
                Assert.Equal(audit.Created, audit.Updated);
                if (table != "simulation_runs") Assert.InRange(audit.Created!.Value, before, after);
            }
            Assert.Equal(AuditSimulationCreated, times["simulation_runs"].Created);
            await using var columns = source.CreateCommand("""
                SELECT count(*) FROM information_schema.columns WHERE table_schema=current_schema()
                    AND table_name IN ('candles','import_sources','import_pages','simulation_candles',
                        'simulation_decisions','simulation_orders','simulation_fills','simulation_equity','simulation_results')
                    AND column_name IN ('created_at','updated_at')
                """);
            Assert.Equal(0L, await columns.ExecuteScalarAsync());
            Assert.Equal(0L, await Scalar(source, "SELECT count(*) FROM information_schema.columns WHERE table_schema=current_schema() AND table_name='import_runs' AND column_name='updated_at'"));
        });
    }

    [PostgresFact]
    public async Task AuditTimestampsIgnoreNoOpUpsertsJsonEqualityAndAuditOnlyWrites()
    {
        await WithBulkDatabase(async source =>
        {
            await SeedAuditMetadata(source);
            var before = await ReadAuditTimes(source);
            await using (var noOps = source.CreateCommand("""
                UPDATE providers SET code=code;
                UPDATE strategy_versions SET description=description;
                UPDATE strategy_configurations SET parameters='{"b":2,"a":1.0}'::jsonb;
                UPDATE simulation_runs SET status=status, error_code=NULL;
                UPDATE import_work SET state=state, updated_at='2099-01-01Z';
                """)) await noOps.ExecuteNonQueryAsync();
            await AssertAuditTimesEqual(source, before);
            await AuditNoOpUpserts(source);
            await AssertAuditTimesEqual(source, before);
            foreach (var table in AuditTables)
            {
                // Table names are fixed test constants, never external input.
                await using var spoof = source.CreateCommand($"UPDATE {table} SET created_at='2099-01-01Z', updated_at='2099-01-01Z'");
                Assert.Equal(1, await spoof.ExecuteNonQueryAsync());
            }
            await AssertAuditTimesEqual(source, before);
        });
    }

    [PostgresFact]
    public async Task AuditTimestampsChangeOnlyForRealValuesAndHandleNullTransitions()
    {
        await WithBulkDatabase(async source =>
        {
            await SeedAuditMetadata(source);
            var before = await ReadAuditTimes(source);
            var lower = await AuditClock(source);
            await using (var edit = source.CreateCommand("""
                UPDATE providers SET code='audit-provider-edited', created_at='2099-01-01Z', updated_at='2099-01-01Z';
                UPDATE strategy_versions SET description='Edited metadata', updated_at='2099-01-01Z';
                UPDATE strategy_configurations SET parameters='{"a":2,"b":2}'::jsonb;
                UPDATE simulation_runs SET status='Failed', error_code='FixtureFailure', finished_at=clock_timestamp();
                UPDATE import_work SET state='Failed', error_code='FixtureFailure', revision=revision+1;
                """)) await edit.ExecuteNonQueryAsync();
            var upper = await AuditClock(source);
            var changed = await ReadAuditTimes(source);
            foreach (var (table, audit) in changed)
            {
                Assert.Equal(before[table].Created, audit.Created);
                Assert.NotEqual(before[table].Updated, audit.Updated);
                Assert.InRange(audit.Updated!.Value, lower, upper);
            }
            lower = await AuditClock(source);
            await using (var clear = source.CreateCommand("""
                UPDATE simulation_runs SET error_code=NULL;
                UPDATE import_work SET state='Running', error_code=NULL, revision=revision+1;
                """)) await clear.ExecuteNonQueryAsync();
            upper = await AuditClock(source);
            var cleared = await ReadAuditTimes(source);
            foreach (var table in new[] { "simulation_runs", "import_work" })
            {
                Assert.Equal(before[table].Created, cleared[table].Created);
                Assert.NotEqual(changed[table].Updated, cleared[table].Updated);
                Assert.InRange(cleared[table].Updated!.Value, lower, upper);
            }
        });
    }

    [PostgresFact]
    public async Task V5UpgradePreservesKnownTimesAndLeavesUnknownLegacyHistoryNull()
    {
        var schema = "test_" + Guid.NewGuid().ToString("N");
        var connectionString = Environment.GetEnvironmentVariable("CANDLE_FORGE_TEST_DATABASE")!;
        await using var admin = NpgsqlDataSource.Create(connectionString);
        try
        {
            await MigrateAsync(schema, "4");
            await using var source = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = schema }.ConnectionString);
            await SeedAuditMetadata(source);
            var dataBefore = await AuditDataSnapshot(source);
            await MigrateAsync(schema);
            await MigrateAsync(schema);
            Assert.Equal(dataBefore, await AuditDataSnapshot(source));
            var legacy = await ReadAuditTimes(source);
            foreach (var (table, audit) in legacy)
            {
                Assert.Equal(table == "simulation_runs" ? AuditSimulationCreated : (DateTimeOffset?)null, audit.Created);
                Assert.Equal(table == "import_work" ? AuditLegacyWorkUpdated : (DateTimeOffset?)null, audit.Updated);
            }
            await AuditNoOpUpserts(source);
            await AssertAuditTimesEqual(source, legacy);
            var lower = await AuditClock(source);
            await using (var edit = source.CreateCommand("UPDATE providers SET code='audit-provider-edited'")) await edit.ExecuteNonQueryAsync();
            var upper = await AuditClock(source);
            var edited = (await ReadAuditTimes(source))["providers"];
            Assert.Null(edited.Created);
            Assert.InRange(edited.Updated!.Value, lower, upper);
            Assert.Equal(1L, await Scalar(source, "SELECT count(*) FROM flyway_schema_history WHERE version='5' AND success"));
        }
        finally
        {
            await using var drop = admin.CreateCommand($"DROP SCHEMA IF EXISTS {schema} CASCADE");
            await drop.ExecuteNonQueryAsync();
        }
    }

    [PostgresFact]
    public async Task RecoveryAuditUsesDatabaseClockAndRollsBackWithPageFailure()
    {
        await WithBulkDatabase(async source =>
        {
            var store = new PostgresImportRecoveryStore(source, new AuditTimeProvider());
            var lower = await AuditClock(source);
            var pending = await store.GetOrCreateAsync(BulkMarket(1), RecoverySource, default);
            var upper = await AuditClock(source);
            Assert.InRange(pending.UpdatedAt, lower, upper);
            Assert.Equal(pending, await store.GetOrCreateAsync(BulkMarket(1), RecoverySource, default));
            Assert.Equal(AuditSimulationCreated, await ReadTimestamp(source, "SELECT observed_at FROM import_sources"));
            var running = await store.TransitionAsync(pending.RunId, pending.Revision, ImportWorkState.Running, null, default);
            var created = await ReadTimestamp(source, "SELECT created_at FROM import_work");
            await using (var reject = source.CreateCommand("ALTER TABLE import_work ADD CONSTRAINT reject_audit_fixture CHECK (next_source_row=0)"))
                await reject.ExecuteNonQueryAsync();
            await Assert.ThrowsAsync<PostgresException>(() => store.CommitPageAsync(running.RunId, running.Revision,
                new(0, 1, RecoveryStart, RecoveryStart.AddMinutes(1), [BulkCandle(0)], 0, true), default));
            Assert.Equal(running, await store.GetAsync(running.RunId, default));
            Assert.Equal(created, await ReadTimestamp(source, "SELECT created_at FROM import_work"));
            Assert.Equal(0L, await Scalar(source, "SELECT count(*) FROM candles"));
            Assert.Equal(0L, await Scalar(source, "SELECT count(*) FROM import_pages"));
            await using (var allow = source.CreateCommand("ALTER TABLE import_work DROP CONSTRAINT reject_audit_fixture"))
                await allow.ExecuteNonQueryAsync();
            var completed = await store.CommitPageAsync(running.RunId, running.Revision,
                new(0, 1, RecoveryStart, RecoveryStart.AddMinutes(1), [BulkCandle(0)], 0, true), default);
            Assert.Equal(ImportWorkState.Completed, completed.State);
            Assert.Equal(created, await ReadTimestamp(source, "SELECT created_at FROM import_work"));
        });
    }

    private static readonly string[] AuditTables = ["providers", "strategy_versions", "strategy_configurations", "simulation_runs", "import_work"];
    private static readonly DateTimeOffset AuditSimulationCreated = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset AuditLegacyWorkUpdated = new(2021, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private sealed record AuditTimes(DateTimeOffset? Created, DateTimeOffset? Updated);
    private sealed class AuditTimeProvider : TimeProvider { public override DateTimeOffset GetUtcNow() => AuditSimulationCreated; }

    private static async Task SeedAuditMetadata(NpgsqlDataSource source)
    {
        await using var seed = source.CreateCommand("""
            INSERT INTO providers(code) VALUES ('audit-provider');
            INSERT INTO strategy_versions(code,version,description) VALUES ('audit-strategy','1','Original metadata');
            INSERT INTO strategy_configurations(id,strategy_version_id,parameters)
              SELECT '00000000-0000-0000-0000-000000000101',id,'{"a":1,"b":2}'::jsonb FROM strategy_versions WHERE code='audit-strategy';
            INSERT INTO simulation_runs(id,configuration_id,provider_id,instrument,interval_seconds,start_time,end_time,
                initial_capital,fee_rate,slippage_rate,execution_model,engine_version,build_hash,data_hash,status,created_at)
              SELECT '00000000-0000-0000-0000-000000000102','00000000-0000-0000-0000-000000000101',id,'BTC-EUR',60,
                '2025-01-01Z','2025-01-01 00:01Z',1000,0,0,'fixture','1','fixture','fixture','Running','2020-01-01Z'
              FROM providers WHERE code='audit-provider';
            INSERT INTO import_sources(id,origin,content_sha256,checksum_status,observed_at)
              VALUES ('00000000-0000-0000-0000-000000000103','https://example.test/audit.zip',repeat('a',64),'Unavailable','2019-01-01Z');
            INSERT INTO import_runs(id,provider_id,instrument,interval_seconds,requested_start,requested_end,source_id,created_at)
              SELECT '00000000-0000-0000-0000-000000000104',id,'BTC-EUR',60,'2025-01-01Z','2025-01-01 00:01Z',
                '00000000-0000-0000-0000-000000000103','2020-02-01Z' FROM providers WHERE code='audit-provider';
            INSERT INTO import_work(run_id,state,next_source_row,revision,updated_at)
              VALUES ('00000000-0000-0000-0000-000000000104','Running',1,1,'2021-01-01Z');
            INSERT INTO candles(provider_id,instrument,interval_seconds,open_time,open,high,low,close,volume)
              SELECT id,'BTC-EUR',60,'2025-01-01Z',1,2,1,1.5,0 FROM providers WHERE code='audit-provider';
            INSERT INTO import_pages(run_id,start_time,end_time,candle_count,missing_intervals,source_row_start,source_row_end,imported_at)
              VALUES ('00000000-0000-0000-0000-000000000104','2025-01-01Z','2025-01-01 00:01Z',1,0,0,1,'2020-02-01Z');
            INSERT INTO simulation_candles(run_id,open_time,open,high,low,close,volume)
              VALUES ('00000000-0000-0000-0000-000000000102','2025-01-01Z',1,2,1,1.5,0);
            """);
        await seed.ExecuteNonQueryAsync();
    }

    private static async Task AuditNoOpUpserts(NpgsqlDataSource source)
    {
        await using var provider = source.CreateCommand("INSERT INTO providers(code) VALUES ('audit-provider') ON CONFLICT(code) DO UPDATE SET code=EXCLUDED.code RETURNING id");
        Assert.IsType<int>(await provider.ExecuteScalarAsync());
        await using var configuration = source.CreateCommand("""
            INSERT INTO strategy_configurations(id,strategy_version_id,parameters)
            SELECT '00000000-0000-0000-0000-000000000105',id,'{"b":2,"a":1.0}'::jsonb FROM strategy_versions WHERE code='audit-strategy'
            ON CONFLICT(strategy_version_id,parameters) DO UPDATE SET parameters=EXCLUDED.parameters RETURNING id
            """);
        Assert.Equal(Guid.Parse("00000000-0000-0000-0000-000000000101"), await configuration.ExecuteScalarAsync());
    }

    private static async Task<Dictionary<string, AuditTimes>> ReadAuditTimes(NpgsqlDataSource source)
    {
        var times = new Dictionary<string, AuditTimes>();
        foreach (var table in AuditTables)
        {
            await using var query = source.CreateCommand($"SELECT created_at,updated_at FROM {table}");
            await using var reader = await query.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            times.Add(table, new(reader.IsDBNull(0) ? null : reader.GetFieldValue<DateTimeOffset>(0), reader.IsDBNull(1) ? null : reader.GetFieldValue<DateTimeOffset>(1)));
            Assert.False(await reader.ReadAsync());
        }
        return times;
    }

    private static async Task AssertAuditTimesEqual(NpgsqlDataSource source, Dictionary<string, AuditTimes> expected)
    {
        var actual = await ReadAuditTimes(source);
        foreach (var (table, times) in expected) Assert.Equal(times, actual[table]);
    }

    private static Task<DateTimeOffset> AuditClock(NpgsqlDataSource source) => ReadTimestamp(source, "SELECT clock_timestamp()");
    private static async Task<DateTimeOffset> ReadTimestamp(NpgsqlDataSource source, string sql)
    {
        await using var query = source.CreateCommand(sql);
        await using var reader = await query.ExecuteReaderAsync();
        await reader.ReadAsync();
        return reader.GetFieldValue<DateTimeOffset>(0);
    }

    private static async Task<string> AuditDataSnapshot(NpgsqlDataSource source)
    {
        var rows = new List<string>();
        foreach (var table in AuditTables.Concat(["import_sources", "import_runs", "candles", "import_pages", "simulation_candles"]))
        {
            await using var query = source.CreateCommand($"SELECT (to_jsonb(t)-'created_at'-'updated_at')::text FROM {table} t ORDER BY 1");
            await using var reader = await query.ExecuteReaderAsync();
            while (await reader.ReadAsync()) rows.Add(table + ":" + reader.GetString(0));
        }
        return string.Join('\n', rows);
    }
}
