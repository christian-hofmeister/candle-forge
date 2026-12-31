using CandleForge.Application.Contracts;
using CandleForge.Application.UseCases;
using CandleForge.Application.Exceptions;
using CandleForge.Infrastructure.Adapters.PostgreSql;
using CandleForge.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CandleForge.Tests;

public sealed partial class PostgresTests
{
    private static RepairHistoricalData RepairCase(Npgsql.NpgsqlDataSource data, SyncSource source) =>
        new(WriterLock(data), source, new(new PostgresVerificationReader(data),
            new RestSyncTests.Clock(RestSyncTests.Start.AddDays(1))),
            new RestSyncTests.Clock(RestSyncTests.Start.AddDays(1)), NullLogger<RepairHistoricalData>.Instance);

    [PostgresFact]
    public async Task RepairProtectsValidValuesAuditsCorrectionsAndPreservesSnapshots()
    {
        await WithBulkDatabase(async data =>
        {
            var market = RestSyncTests.Market(0, 4);
            await new PostgresCandleStore(data).SavePageAsync(market, Guid.NewGuid(), market.Start, market.End,
                [SyncCandle(0), SyncCandle(1)], 2, default);
            var simulations = new PostgresSimulationStore(data);
            var snapshot = await simulations.StartAsync(new(market, 1000, new BreakoutParameters(1, 1, 50)),
                market.End, default);
            await using (var seed = data.CreateCommand("""
                ALTER TABLE candles DROP CONSTRAINT candles_check;
                UPDATE candles SET volume = -1 WHERE open_time = '2025-01-01 00:01:00Z';
                ALTER TABLE candles ADD CONSTRAINT valid_volume CHECK(volume >= 0) NOT VALID;
                INSERT INTO market_coverage(provider_id,instrument,interval_seconds,listed_at,documented_until,evidence)
                SELECT id,'BTCUSDT',60,'2025-01-01Z','2025-01-01 00:04:00Z','fixture' FROM providers WHERE code='binance-spot';
                """)) await seed.ExecuteNonQueryAsync();

            var source = new SyncSource { Select = _ => [new(market.Start, 2, 2, 1, 2, 0), SyncCandle(1), SyncCandle(2)] };
            var first = await RepairCase(data, source).ExecuteAsync(market, false, default);
            Assert.Equal(new RepairCounts(1, 0, 0, 2, 1, 0), first.Counts);
            Assert.Equal(2, first.ExitCode);
            var second = await RepairCase(data, source).ExecuteAsync(market, true, default);
            Assert.Equal(new RepairCounts(0, 1, 1, 1, 1, 0), second.Counts);
            Assert.Equal(1L, await Scalar(data, "SELECT count(*) FROM repair_changes WHERE action='ReplacedInvalid' AND before_values->>'volume'='-1'"));
            Assert.Equal(1.5m, await Scalar(data, "SELECT close FROM candles WHERE open_time='2025-01-01Z'"));
            var third = await RepairCase(data, new SyncSource()).ExecuteAsync(market, true, default);
            Assert.Equal(new RepairCounts(1, 0, 3, 0, 0, 0), third.Counts);
            var repeat = await RepairCase(data, new SyncSource()).ExecuteAsync(market, true, default);
            Assert.Equal(new RepairCounts(0, 0, 4, 0, 0, 0), repeat.Counts);
            Assert.Equal(0, repeat.ExitCode);
            var quality = await new BuildMarketStatus(new PostgresVerificationReader(data),
                new RestSyncTests.Clock(market.End))
                .ExecuteAsync(market.Provider, market.Instrument, 60, market.Start, market.End, default);
            Assert.Equal(100m, quality.CompletenessPercentage);
            Assert.Equal(4, quality.Verification.Actual);
            Assert.Equal(0, quality.Verification.Invalid);
            Assert.Equal(0, quality.Verification.Missing);
            Assert.Equal(2L, await Scalar(data, "SELECT count(*) FROM repair_changes WHERE action='Inserted'"));
            Assert.Equal(0L, await Scalar(data, "SELECT count(*) FROM sync_progress"));
            Assert.Equal(2, snapshot.Candles.Count);
            Assert.Equal(2L, await Scalar(data, "SELECT count(*) FROM simulation_candles"));
        });
    }

    [PostgresFact]
    public async Task RepairAuditFailureRollsBackAndWriterLockPreventsOverlap()
    {
        await WithBulkDatabase(async data =>
        {
            var market = RestSyncTests.Market(0, 2);
            await using (var trigger = data.CreateCommand("""
                CREATE FUNCTION reject_repair_change() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN RAISE EXCEPTION 'fixture failure'; END $$;
                CREATE TRIGGER reject_repair_change BEFORE INSERT ON repair_changes
                    FOR EACH ROW EXECUTE FUNCTION reject_repair_change();
                """)) await trigger.ExecuteNonQueryAsync();
            await Assert.ThrowsAnyAsync<Exception>(() => RepairCase(data, new SyncSource()).ExecuteAsync(market, false, default));
            Assert.Equal(0L, await Scalar(data, "SELECT count(*) FROM candles"));
            Assert.Equal(0L, await Scalar(data, "SELECT count(*) FROM repair_runs"));
            Assert.Equal(0L, await Scalar(data, "SELECT count(*) FROM repair_changes"));
            await using var owner = await WriterLock(data).AcquireAsync(market, default);
            var source = new SyncSource();
            var repair = new RepairHistoricalData(WriterLock(data, TimeSpan.FromMilliseconds(100)), source,
                new(new PostgresVerificationReader(data), TimeProvider.System), TimeProvider.System,
                NullLogger<RepairHistoricalData>.Instance);
            await Assert.ThrowsAsync<WriterLockTimeoutException>(() => repair.ExecuteAsync(market, false, default));
            Assert.Empty(source.Requests);
        });
    }
}

