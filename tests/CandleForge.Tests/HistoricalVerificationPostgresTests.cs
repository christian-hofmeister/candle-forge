using CandleForge.Application.Contracts;
using CandleForge.Application.UseCases;
using CandleForge.Infrastructure.Adapters.PostgreSql;
using Npgsql;
using Xunit;

namespace CandleForge.Tests;

public sealed partial class PostgresTests
{
    [PostgresFact]
    public async Task HistoricalVerificationReadsConsistentDataWithoutChangingProgress()
    {
        var schema = "test_" + Guid.NewGuid().ToString("N");
        var connectionString = Environment.GetEnvironmentVariable("CANDLE_FORGE_TEST_DATABASE")!;
        await using var admin = NpgsqlDataSource.Create(connectionString);
        try
        {
            await MigrateAsync(schema);
            var settings = new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = schema };
            await using var data = NpgsqlDataSource.Create(settings.ConnectionString);
            await using (var seed = data.CreateCommand("""
                INSERT INTO providers(code) VALUES ('binance-spot');
                INSERT INTO market_coverage
                    (provider_id, instrument, interval_seconds, listed_at, documented_until, evidence)
                SELECT id, 'BTCUSDT', 60, '2025-01-01Z', '2025-01-01 00:04:00Z', 'test listing'
                FROM providers WHERE code = 'binance-spot';
                INSERT INTO candles(provider_id, instrument, interval_seconds, open_time, open, high, low, close, volume)
                SELECT id, 'BTCUSDT', 60, t, 10, 11, 9, 10, 0 FROM providers
                CROSS JOIN (VALUES ('2025-01-01 00:00:00Z'::timestamptz), ('2025-01-01 00:02:00Z'::timestamptz),
                    ('2025-01-01 00:02:01Z'::timestamptz)) AS times(t) WHERE code = 'binance-spot';
                """))
                await seed.ExecuteNonQueryAsync();
            var start = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
            var market = new ImportRequest("BTCUSDT", 60, start, start.AddMinutes(4), MarketProviders.BinanceSpot);
            var report = await new VerifyHistoricalData(new PostgresVerificationReader(data), TimeProvider.System)
                .ExecuteAsync(market, default);
            Assert.True(report.UniqueIdentityEnforced);
            Assert.Equal(3, report.Actual);
            Assert.Equal(2, report.Missing);
            Assert.Equal(1, report.Invalid);
            Assert.Equal(4, report.Expected);
            Assert.Equal(2, report.ExitCode);
            await using var unchanged = data.CreateCommand("""
                SELECT (SELECT count(*) FROM candles), (SELECT count(*) FROM import_runs),
                       (SELECT count(*) FROM sync_progress), (SELECT sum(volume) FROM candles)
                """);
            await using var rows = await unchanged.ExecuteReaderAsync();
            Assert.True(await rows.ReadAsync());
            Assert.Equal(3, rows.GetInt64(0));
            Assert.Equal(0, rows.GetInt64(1));
            Assert.Equal(0, rows.GetInt64(2));
            Assert.Equal(0m, rows.GetDecimal(3));
        }
        finally
        {
            await using var drop = admin.CreateCommand($"DROP SCHEMA IF EXISTS {schema} CASCADE");
            await drop.ExecuteNonQueryAsync();
        }
    }
}
