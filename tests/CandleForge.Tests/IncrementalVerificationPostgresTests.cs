using CandleForge.Application.Contracts;
using CandleForge.Application.UseCases;
using CandleForge.Infrastructure.Adapters.PostgreSql;
using Npgsql;
using Xunit;

namespace CandleForge.Tests;

public sealed partial class PostgresTests
{
    [PostgresFact]
    public async Task IncrementalVerificationReusesMonthsAndReclassifiesCoverageWithIdenticalFindings()
    {
        await WithBulkDatabase(async data =>
        {
            var start = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
            var end = start.AddMonths(2);
            await using (var seed = data.CreateCommand("""
                INSERT INTO providers(code) VALUES('binance-spot');
                INSERT INTO market_coverage(provider_id,instrument,interval_seconds,listed_at,documented_until,evidence)
                SELECT id,'BTCUSDT',60,'2025-01-01Z','2025-03-01Z','fixture' FROM providers;
                INSERT INTO candles(provider_id,instrument,interval_seconds,open_time,open,high,low,close,volume)
                SELECT id,'BTCUSDT',60,t,10,11,9,10,0 FROM providers
                CROSS JOIN generate_series('2025-01-01Z'::timestamptz,'2025-02-28 23:59Z'::timestamptz,interval '1 minute') t
                WHERE t NOT IN ('2025-01-01 00:01Z','2025-02-01 00:01Z');
                """)) await seed.ExecuteNonQueryAsync();
            var status = new BuildMarketStatus(new PostgresVerificationReader(data), new RestSyncTests.Clock(end));
            var initial = (await status.ExecuteAsync("binance-spot", "BTCUSDT", 60, start, end, default)).Verification;
            Assert.Equal(2, initial.Missing);
            Assert.Equal("Full", initial.Execution!.Mode);
            Assert.Equal(2, initial.Execution.ScannedMonths);
            Assert.Equal(0, initial.Execution.ReusedMonths);
            Assert.Equal(2L, await Scalar(data, "SELECT count(*) FROM market_verification_months WHERE facts IS NOT NULL"));
            Assert.True((long)(await Scalar(data, "SELECT sum(pg_column_size(facts))::bigint FROM market_verification_months"))! < 2000);

            var repeated = (await status.ExecuteAsync("binance-spot", "BTCUSDT", 60, start, end, default)).Verification;
            Assert.Equal("Incremental", repeated.Execution!.Mode);
            Assert.Equal(2, repeated.Execution.ReusedMonths);
            Assert.Equal(0, repeated.Execution.ScannedMonths);
            Assert.Equal(initial.Findings, repeated.Findings);
            Assert.NotNull(repeated.Execution.LastFullVerification);
            Assert.NotNull(repeated.Execution.LastIncrementalVerification);

            await using (var changes = data.CreateCommand("""
                INSERT INTO market_coverage_exceptions(provider_id,instrument,interval_seconds,start_time,end_time,evidence)
                SELECT id,'BTCUSDT',60,'2025-01-01 00:01Z','2025-01-01 00:02Z','fixture interruption' FROM providers;
                INSERT INTO candles(provider_id,instrument,interval_seconds,open_time,open,high,low,close,volume)
                SELECT id,'BTCUSDT',60,'2025-02-01 00:01Z',10,11,9,10,0 FROM providers;
                DELETE FROM candles WHERE open_time='2025-02-02 00:00Z';
                UPDATE candles SET open_time='2025-02-02 00:01:01Z' WHERE open_time='2025-02-02 00:01Z';
                """)) await changes.ExecuteNonQueryAsync();
            var incremental = (await status.ExecuteAsync("binance-spot", "BTCUSDT", 60, start, end, default)).Verification;
            Assert.Equal(1, incremental.Execution!.ReusedMonths);
            Assert.Equal(1, incremental.Execution.ScannedMonths);
            Assert.Equal(1, incremental.Execution.InvalidatedMonths);
            Assert.Equal(2, incremental.Missing);
            Assert.Equal(1, incremental.ExcludedIntervals);
            Assert.Equal(1, incremental.Invalid);
            var full = await new VerifyHistoricalData(new PostgresVerificationReader(data), new RestSyncTests.Clock(end))
                .ExecuteAsync(new("BTCUSDT", 60, start, end, "binance-spot"), default);
            Assert.Equal(2, full.Execution!.ScannedMonths);
            Assert.Equal(0, full.Execution.ReusedMonths);
            Assert.Equal(full.Actual, incremental.Actual);
            Assert.Equal(full.Expected, incremental.Expected);
            Assert.Equal(full.Missing, incremental.Missing);
            Assert.Equal(full.Invalid, incremental.Invalid);
            Assert.Equal(full.ExcludedIntervals, incremental.ExcludedIntervals);
            Assert.Equal(full.UnknownIntervals, incremental.UnknownIntervals);
            Assert.Equal(full.Unexpected, incremental.Unexpected);
            Assert.Equal(full.ProvenanceConflicts, incremental.ProvenanceConflicts);
            Assert.Equal(full.ExitCode, incremental.ExitCode);
            Assert.Equal(full.Findings, incremental.Findings);
        });
    }

    [PostgresFact]
    public async Task IncrementalVerificationCannotPublishStaleFactsAfterConcurrentMutation()
    {
        await WithBulkDatabase(async data =>
        {
            var start = RestSyncTests.Start;
            var end = start.AddMinutes(2);
            await SeedCoverageAsync(data, listed: start, until: end);
            var reader = new PostgresVerificationReader(data);
            var market = new ImportRequest("BTCUSDT", 60, start, end, "binance-spot");
            await using (var snapshot = await reader.OpenAsync(market, default))
            {
                // OpenAsync has established its repeatable-read snapshot before the insert.
                await using var mutation = data.CreateCommand("""
                    INSERT INTO candles(provider_id,instrument,interval_seconds,open_time,open,high,low,close,volume)
                    SELECT id,'BTCUSDT',60,'2025-01-01Z',10,11,9,10,0 FROM providers
                    """);
                await mutation.ExecuteNonQueryAsync();
                Assert.Empty(await snapshot.ReadPageAsync(start, 2000, default));
            }
            Assert.Equal(0L, await Scalar(data, "SELECT count(*) FROM market_verification_months WHERE facts IS NOT NULL"));
            var status = new BuildMarketStatus(reader, new RestSyncTests.Clock(end));
            var first = (await status.ExecuteAsync("binance-spot", "BTCUSDT", 60, start, end, default)).Verification;
            Assert.Equal(1, first.Actual);
            Assert.Equal(1, first.Missing);
            await using (var mutation = data.CreateCommand("TRUNCATE candles")) await mutation.ExecuteNonQueryAsync();
            var afterTruncate = (await status.ExecuteAsync("binance-spot", "BTCUSDT", 60, start, end, default)).Verification;
            Assert.Equal(0, afterTruncate.Actual);
            Assert.Equal(2, afterTruncate.Missing);
            Assert.Equal(1, afterTruncate.Execution!.InvalidatedMonths);
        });
    }
}
