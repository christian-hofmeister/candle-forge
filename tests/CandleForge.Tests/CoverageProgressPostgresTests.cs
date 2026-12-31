using CandleForge.Application.Contracts;
using CandleForge.Application.UseCases;
using CandleForge.Infrastructure.Adapters.PostgreSql;
using Npgsql;
using NpgsqlTypes;
using Xunit;

namespace CandleForge.Tests;

public sealed partial class PostgresTests
{
    [PostgresFact]
    public async Task CoverageExtendsWithCommittedPagesAndStillReportsMissingCandles()
    {
        await WithBulkDatabase(async data =>
        {
            await SeedCoverageAsync(data);
            await using (var exception = data.CreateCommand("""
                INSERT INTO market_coverage_exceptions(provider_id,instrument,interval_seconds,start_time,end_time,evidence)
                SELECT id,'BTCUSDT',60,'2025-01-01 00:01Z','2025-01-01 00:02Z','documented interruption'
                FROM providers WHERE code='binance-spot'
                """)) await exception.ExecuteNonQueryAsync();
            var source = new SyncSource { Select = page => page.Start == RestSyncTests.Start ? [SyncCandle(0)] : [SyncCandle(2)] };
            var sync = SyncCase(WriterLock(data), source, 4);
            var result = await sync.ExecuteAsync("BTCUSDT", RestSyncTests.Start, default);
            Assert.Equal(3, result.ExitCode);
            Assert.Equal(RestSyncTests.Start.AddMinutes(4).UtcDateTime, await CoverageEnd(data));
            Assert.Equal("listing and calendar evidence", await Scalar(data, "SELECT evidence FROM market_coverage"));
            Assert.Equal(RestSyncTests.Start.AddMinutes(-1).UtcDateTime, await Scalar(data, "SELECT listed_at FROM market_coverage"));
            Assert.Equal("documented interruption", await Scalar(data, "SELECT evidence FROM market_coverage_exceptions"));
            Assert.Equal(2L, await Scalar(data, "SELECT count(*) FROM market_coverage_changes WHERE change_kind='RestSync'"));
            Assert.Equal(2L, await Scalar(data, """
                SELECT count(*) FROM market_coverage_changes c JOIN sync_pages p ON p.id=c.sync_page_id
                WHERE (c.new_values->>'documented_until')::timestamptz=p.end_time
                    AND c.provider_id=p.provider_id AND c.instrument=p.instrument
                """));
            Assert.Equal(RestSyncTests.Start.UtcDateTime, await Scalar(data, """
                SELECT (previous_values->>'documented_until')::timestamptz FROM market_coverage_changes
                WHERE change_kind='RestSync' ORDER BY id LIMIT 1
                """));
            var report = await new BuildMarketStatus(new PostgresVerificationReader(data),
                new RestSyncTests.Clock(RestSyncTests.Start.AddMinutes(4)))
                .ExecuteAsync("binance-spot", "BTCUSDT", 60, RestSyncTests.Start, RestSyncTests.Start.AddMinutes(4), default);
            Assert.Equal(0, report.Verification.UnknownIntervals);
            Assert.Equal(3, report.Verification.Expected);
            Assert.Equal(1, report.Verification.ExcludedIntervals);
            Assert.Equal(1, report.Verification.Missing);
            Assert.Equal(100m * 2 / 3, report.CompletenessPercentage);
            Assert.Equal(2, (await sync.ExecuteAsync("BTCUSDT", null, default)).ExitCode);
            Assert.Equal(2L, await Scalar(data, "SELECT count(*) FROM market_coverage_changes WHERE change_kind='RestSync'"));
        });
    }

    [PostgresFact]
    public async Task CoverageResumesAfterPartialSyncAndDoesNotAdvanceOnFailedFetch()
    {
        await WithBulkDatabase(async data =>
        {
            await SeedCoverageAsync(data);
            var failed = new SyncSource { Before = _ => Task.FromException(new IOException("fixture failure")) };
            await Assert.ThrowsAsync<IOException>(() => SyncCase(WriterLock(data), failed, 6)
                .ExecuteAsync("BTCUSDT", RestSyncTests.Start, default));
            Assert.Equal(RestSyncTests.Start.UtcDateTime, await CoverageEnd(data));
            Assert.Equal(0L, await Scalar(data, "SELECT count(*) FROM market_coverage_changes WHERE change_kind='RestSync'"));
            var partial = new SyncSource { Before = page => page.Start >= RestSyncTests.Start.AddMinutes(2)
                ? Task.FromException(new IOException("fixture interruption")) : Task.CompletedTask };
            await Assert.ThrowsAsync<IOException>(() => SyncCase(WriterLock(data), partial, 6)
                .ExecuteAsync("BTCUSDT", RestSyncTests.Start, default));
            Assert.Equal(RestSyncTests.Start.AddMinutes(2).UtcDateTime, await CoverageEnd(data));
            Assert.Equal(1L, await Scalar(data, "SELECT count(*) FROM market_coverage_changes WHERE change_kind='RestSync'"));
            await SyncCase(WriterLock(data), new SyncSource(), 6).ExecuteAsync("BTCUSDT", null, default);
            Assert.Equal(RestSyncTests.Start.AddMinutes(6).UtcDateTime, await CoverageEnd(data));
            Assert.Equal(6L, await Scalar(data, "SELECT count(*) FROM candles"));
            // Resume starts one minute before the cursor, producing three additional pages.
            Assert.Equal(4L, await Scalar(data, "SELECT count(*) FROM market_coverage_changes WHERE change_kind='RestSync'"));
        });
    }

    [PostgresFact]
    public async Task CoverageAuditFailureRollsBackCandlesPageAndCursorTogether()
    {
        await WithBulkDatabase(async data =>
        {
            await SeedCoverageAsync(data);
            await using (var trigger = data.CreateCommand("""
                CREATE FUNCTION reject_coverage_change() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN RAISE EXCEPTION 'fixture failure'; END $$;
                CREATE TRIGGER reject_coverage_change BEFORE INSERT ON market_coverage_changes
                    FOR EACH ROW WHEN (NEW.change_kind='RestSync') EXECUTE FUNCTION reject_coverage_change();
                """)) await trigger.ExecuteNonQueryAsync();
            await Assert.ThrowsAsync<PostgresException>(() => SyncCase(WriterLock(data), new SyncSource(), 2)
                .ExecuteAsync("BTCUSDT", RestSyncTests.Start, default));
            Assert.Equal(RestSyncTests.Start.UtcDateTime, await CoverageEnd(data));
            Assert.Equal(0L, await Scalar(data, "SELECT count(*) FROM sync_progress"));
            Assert.Equal(0L, await Scalar(data, "SELECT count(*) FROM sync_pages"));
            Assert.Equal(0L, await Scalar(data, "SELECT count(*) FROM candles"));
            Assert.Equal(0L, await Scalar(data, "SELECT count(*) FROM market_coverage_changes WHERE change_kind='RestSync'"));
            await using (var allow = data.CreateCommand("DROP TRIGGER reject_coverage_change ON market_coverage_changes"))
                await allow.ExecuteNonQueryAsync();
            await SyncCase(WriterLock(data), new SyncSource(), 2).ExecuteAsync("BTCUSDT", RestSyncTests.Start, default);
            Assert.Equal(RestSyncTests.Start.AddMinutes(2).UtcDateTime, await CoverageEnd(data));
        });
    }

    [PostgresFact]
    public async Task CoverageRespectsDelistingSeriesIsolationAndDisconnectedBaselines()
    {
        await WithBulkDatabase(async data =>
        {
            var start = RestSyncTests.Start;
            await SeedCoverageAsync(data, delisted: start.AddMinutes(3));
            await SeedCoverageAsync(data, instrument: "ETHUSDT", until: start.AddMinutes(-1), listed: start.AddMinutes(-2));
            await SeedCoverageAsync(data, interval: 300, listed: start.AddMinutes(-5));
            await SeedCoverageAsync(data, provider: MarketProviders.Coinbase, instrument: "BTC-USD");
            await SyncCase(WriterLock(data), new SyncSource(), 6).ExecuteAsync("BTCUSDT", start, default);
            Assert.Equal(start.AddMinutes(3).UtcDateTime, await CoverageEnd(data));
            Assert.Equal(start.AddMinutes(3).UtcDateTime, await Scalar(data, """
                SELECT delisted_at FROM market_coverage WHERE instrument='BTCUSDT' AND interval_seconds=60
                """));
            Assert.Equal(start.UtcDateTime, await Scalar(data, "SELECT documented_until FROM market_coverage WHERE interval_seconds=300"));
            Assert.Equal(start.UtcDateTime, await Scalar(data, "SELECT documented_until FROM market_coverage WHERE instrument='BTC-USD'"));
            await SyncCase(WriterLock(data), new SyncSource(), 4).ExecuteAsync("ETHUSDT", start, default);
            Assert.Equal(start.AddMinutes(-1).UtcDateTime, await Scalar(data, "SELECT documented_until FROM market_coverage WHERE instrument='ETHUSDT'"));
            await SyncCase(WriterLock(data), new SyncSource(), 4).ExecuteAsync("XRPUSDT", start, default);
            Assert.Equal(0L, await Scalar(data, "SELECT count(*) FROM market_coverage WHERE instrument='XRPUSDT'"));
            Assert.Equal(2L, await Scalar(data, "SELECT count(*) FROM market_coverage_changes WHERE change_kind='RestSync'"));
        });
    }

    [PostgresFact]
    public async Task CoverageDoesNotOverwriteManualCorrectionAndManualEditsRemainAuditable()
    {
        await WithBulkDatabase(async data =>
        {
            await SeedCoverageAsync(data);
            await SyncCase(WriterLock(data), new SyncSource(), 2).ExecuteAsync("BTCUSDT", RestSyncTests.Start, default);
            var changed = false;
            var rest = new SyncSource
            {
                Before = async _ =>
                {
                    if (changed) return;
                    changed = true;
                    await using var edit = data.CreateCommand("""
                        UPDATE market_coverage SET documented_until='2025-01-01 00:10Z', evidence='reviewed calendar'
                        WHERE instrument='BTCUSDT'
                        """);
                    await edit.ExecuteNonQueryAsync();
                }
            };
            await SyncCase(WriterLock(data), rest, 4).ExecuteAsync("BTCUSDT", null, default);
            Assert.Equal(RestSyncTests.Start.AddMinutes(10).UtcDateTime, await CoverageEnd(data));
            Assert.Equal("reviewed calendar", await Scalar(data, "SELECT evidence FROM market_coverage"));
            Assert.Equal(1L, await Scalar(data, "SELECT count(*) FROM market_coverage_changes WHERE change_kind='RestSync'"));
            Assert.Equal(2L, await Scalar(data, "SELECT count(*) FROM market_coverage_changes WHERE change_kind='Manual'"));
            await using (var edit = data.CreateCommand("""
                UPDATE market_coverage SET evidence=evidence;
                INSERT INTO market_coverage_exceptions(provider_id,instrument,interval_seconds,start_time,end_time,evidence)
                SELECT id,'BTCUSDT',60,'2025-01-01 00:05Z','2025-01-01 00:06Z','fixture' FROM providers WHERE code='binance-spot';
                UPDATE market_coverage_exceptions SET evidence='corrected fixture';
                DELETE FROM market_coverage_exceptions;
                """)) await edit.ExecuteNonQueryAsync();
            Assert.Equal(2L, await Scalar(data, "SELECT count(*) FROM market_coverage_changes WHERE change_kind='Manual' AND record_kind='Coverage'"));
            Assert.Equal(3L, await Scalar(data, "SELECT count(*) FROM market_coverage_changes WHERE change_kind='Manual' AND record_kind='Exception'"));
            Assert.Equal(1L, await Scalar(data, "SELECT count(*) FROM market_coverage_changes WHERE record_kind='Exception' AND new_values IS NULL"));
        });
    }

    [PostgresFact]
    public async Task CoverageV11MigrationRetainsExistingEvidenceAndRecordsBaseline()
    {
        var schema = "test_" + Guid.NewGuid().ToString("N");
        var connectionString = Environment.GetEnvironmentVariable("CANDLE_FORGE_TEST_DATABASE")!;
        await using var admin = NpgsqlDataSource.Create(connectionString);
        try
        {
            await MigrateAsync(schema, "10");
            await using var data = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = schema }.ConnectionString);
            await SeedCoverageAsync(data);
            await using (var exception = data.CreateCommand("""
                INSERT INTO market_coverage_exceptions(provider_id,instrument,interval_seconds,start_time,end_time,evidence)
                SELECT id,'BTCUSDT',60,'2024-12-31 23:59Z','2025-01-01 00:00Z','prior exception' FROM providers
                """)) await exception.ExecuteNonQueryAsync();
            await MigrateAsync(schema);
            await MigrateAsync(schema);
            Assert.Equal(2L, await Scalar(data, "SELECT count(*) FROM market_coverage_changes WHERE change_kind='Baseline' AND previous_values IS NULL"));
            Assert.Equal("listing and calendar evidence", await Scalar(data, "SELECT evidence FROM market_coverage"));
            Assert.Equal("prior exception", await Scalar(data, "SELECT evidence FROM market_coverage_exceptions"));
            Assert.Null(await Scalar(data, "SELECT last_sync_page_id FROM market_coverage"));
        }
        finally
        {
            await using var drop = admin.CreateCommand($"DROP SCHEMA IF EXISTS {schema} CASCADE");
            await drop.ExecuteNonQueryAsync();
        }
    }

    private static Task<object?> CoverageEnd(NpgsqlDataSource data) => Scalar(data, """
        SELECT m.documented_until FROM market_coverage m JOIN providers p ON p.id=m.provider_id
        WHERE p.code='binance-spot' AND instrument='BTCUSDT' AND interval_seconds=60
        """);

    private static async Task SeedCoverageAsync(NpgsqlDataSource data, string provider = MarketProviders.BinanceSpot,
        string instrument = "BTCUSDT", int interval = 60, DateTimeOffset? listed = null,
        DateTimeOffset? until = null, DateTimeOffset? delisted = null)
    {
        await using var command = data.CreateCommand("""
            WITH p AS (INSERT INTO providers(code) VALUES($1) ON CONFLICT(code) DO UPDATE SET code=EXCLUDED.code RETURNING id)
            INSERT INTO market_coverage(provider_id,instrument,interval_seconds,listed_at,documented_until,delisted_at,evidence)
            SELECT id,$2,$3,$4,$5,$6,'listing and calendar evidence' FROM p
            """);
        command.Parameters.AddWithValue(provider);
        command.Parameters.AddWithValue(instrument);
        command.Parameters.AddWithValue(interval);
        command.Parameters.AddWithValue(listed ?? RestSyncTests.Start.AddMinutes(-1));
        command.Parameters.AddWithValue(until ?? RestSyncTests.Start);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = (object?)delisted ?? DBNull.Value });
        await command.ExecuteNonQueryAsync();
    }
}
