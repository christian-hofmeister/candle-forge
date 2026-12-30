using System.Diagnostics;
using CandleForge.Application.Contracts;
using CandleForge.Application.UseCases;
using CandleForge.Domain;
using CandleForge.Infrastructure.Adapters.PostgreSql;
using Npgsql;
using Xunit;

namespace CandleForge.Tests;

public sealed partial class PostgresTests
{
    [PostgresFact]
    public async Task ProviderAndQuoteAssetIsolation()
    {
        var schema = "test_" + Guid.NewGuid().ToString("N");
        var connectionString = Environment.GetEnvironmentVariable("CANDLE_FORGE_TEST_DATABASE")!;
        await using var admin = NpgsqlDataSource.Create(connectionString);
        try
        {
            await MigrateAsync(schema);
            var settings = new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = schema };
            await using var dataSource = NpgsqlDataSource.Create(settings.ConnectionString);
            var start = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
            var coinbase = new ImportRequest("BTC-EUR", 60, start, start.AddMinutes(1));
            var binance = new ImportRequest("BTCEUR", 60, start, coinbase.End, MarketProviders.BinanceSpot);
            var usdt = new ImportRequest("BTCUSDT", 60, start, coinbase.End, MarketProviders.BinanceSpot);
            var candles = new PostgresCandleStore(dataSource);
            await candles.SavePageAsync(coinbase, Guid.NewGuid(), start, coinbase.End, [new(start, 10, 10, 10, 10, 0)], 0, default);
            await candles.SavePageAsync(binance, Guid.NewGuid(), start, binance.End, [new(start, 20, 20, 20, 20, 0)], 0, default);
            await candles.SavePageAsync(usdt, Guid.NewGuid(), start, usdt.End, [new(start, 30, 30, 30, 30, 0)], 0, default);
            // Deliberately seed identical instrument text under a second provider to exercise the provider predicate.
            await using (var seed = dataSource.CreateCommand("""
                INSERT INTO candles(provider_id, instrument, interval_seconds, open_time, open, high, low, close, volume)
                SELECT p.id, 'BTCEUR', 60, '2025-01-01Z', 99, 99, 99, 99, 0 FROM providers p WHERE p.code = 'coinbase-advanced'
                """))
                await seed.ExecuteNonQueryAsync();
            await candles.SavePageAsync(binance, Guid.NewGuid(), start, binance.End, [new(start, 21, 21, 21, 21, 0)], 0, default);
            await using (var preserved = dataSource.CreateCommand("SELECT close FROM candles c JOIN providers p ON p.id = c.provider_id WHERE p.code = 'coinbase-advanced' AND c.instrument = 'BTCEUR'"))
                Assert.Equal(99m, await preserved.ExecuteScalarAsync());
            var simulations = new PostgresSimulationStore(dataSource);
            foreach (var (market, price) in new[] { (coinbase, 10m), (binance, 21m), (usdt, 30m) })
            {
                var snapshot = await simulations.StartAsync(new(market, 1000, new BreakoutParameters(1, 1, 50)), start.AddDays(1), default);
                Assert.Equal(price, Assert.Single(snapshot.Candles).Close);
            }
            // A quote asset without imported coverage must not fall back to another series.
            var absent = new ImportRequest("BTCGBP", 60, start, binance.End, MarketProviders.BinanceSpot);
            var empty = await simulations.StartAsync(new(absent, 1000, new BreakoutParameters(1, 1, 50)), start.AddDays(1), default);
            Assert.Empty(empty.Candles);
        }
        finally
        {
            await using var drop = admin.CreateCommand($"DROP SCHEMA IF EXISTS {schema} CASCADE");
            await drop.ExecuteNonQueryAsync();
        }
    }

    [PostgresFact]
    public async Task MigrationIdempotencyAndPageRollback()
    {
        // Use a dedicated disposable database: this test creates and drops an isolated schema.
        var schema = "test_" + Guid.NewGuid().ToString("N");
        var connectionString = Environment.GetEnvironmentVariable("CANDLE_FORGE_TEST_DATABASE")!;
        await using var admin = NpgsqlDataSource.Create(connectionString);
        await using (var create = admin.CreateCommand($"CREATE SCHEMA {schema}"))
            await create.ExecuteNonQueryAsync();
        try
        {
            var settings = new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = schema };
            await using var dataSource = NpgsqlDataSource.Create(settings.ConnectionString);
            var store = new PostgresCandleStore(dataSource);
            await MigrateAsync(schema, "1");
            await using (var seed = dataSource.CreateCommand("""
                INSERT INTO candles VALUES ('coinbase-advanced','BTC-EUR',3600,'2025-01-01Z',1.123456789012345678,2,1,1.5,0);
                INSERT INTO candles VALUES ('legacy-provider','BTC-EUR',3600,'2025-01-01Z',1,2,1,2,0);
                INSERT INTO import_pages VALUES ('11111111-1111-1111-1111-111111111111','coinbase-advanced','BTC-EUR',3600,
                    '2025-01-01Z','2025-01-01 01:00:00Z',1,0,'2025-02-01Z');
                """))
                await seed.ExecuteNonQueryAsync();
            await MigrateAsync(schema);
            await MigrateAsync(schema);
            await using (var history = dataSource.CreateCommand("SELECT count(*) FROM flyway_schema_history WHERE version IN ('1','2') AND success"))
                Assert.Equal(2L, await history.ExecuteScalarAsync());
            await using (var legacy = dataSource.CreateCommand("""
                SELECT count(*) FROM import_pages AS page
                JOIN import_runs AS run ON run.id = page.run_id
                JOIN providers AS provider ON provider.id = run.provider_id
                WHERE provider.code = 'coinbase-advanced' AND run.instrument = 'BTC-EUR'
                  AND run.requested_start IS NULL AND run.requested_end IS NULL
                  AND page.start_time = '2025-01-01Z' AND page.candle_count = 1
                """))
                Assert.Equal(1L, await legacy.ExecuteScalarAsync());
            await using (var preserved = dataSource.CreateCommand("""
                SELECT open FROM candles JOIN providers ON providers.id = candles.provider_id
                WHERE providers.code = 'coinbase-advanced'
                """))
                Assert.Equal(1.123456789012345678m, await preserved.ExecuteScalarAsync());
            var start = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
            var request = new ImportRequest("BTC-EUR", 3600, start, start.AddHours(2));
            var run = Guid.NewGuid();
            Candle[] candles = [new(start, 1, 2, 1, 2, 0)];
            await store.SavePageAsync(request, run, start, start.AddHours(1), candles, 0, default);
            await store.SavePageAsync(request, Guid.NewGuid(), start, start.AddHours(1), candles, 0, default);
            await using var count = dataSource.CreateCommand("SELECT count(*) FROM candles");
            Assert.Equal(2L, await count.ExecuteScalarAsync());
            // Duplicate audit identity forces rollback after the upsert has already executed.
            await Assert.ThrowsAsync<PostgresException>(() => store.SavePageAsync(request, run, start, request.End,
                [new(start, 2, 3, 1, 2, 0)], 0, default));
            await using var price = dataSource.CreateCommand("SELECT open FROM candles JOIN providers ON providers.id = candles.provider_id WHERE providers.code = 'coinbase-advanced'");
            Assert.Equal(1m, await price.ExecuteScalarAsync());
            // Multiple pages belong to one immutable run, including pages without candles.
            await store.SavePageAsync(request, run, start.AddHours(1), request.End, [], 1, default);
            await using var pages = dataSource.CreateCommand($"SELECT count(*) FROM import_pages WHERE run_id = '{run}'");
            Assert.Equal(2L, await pages.ExecuteScalarAsync());
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.SavePageAsync(
                new("ETH-EUR", 3600, start, request.End), run, start, request.End, [], 1, default));
            await using var invalidProvider = dataSource.CreateCommand("UPDATE candles SET provider_id = -1");
            await Assert.ThrowsAsync<PostgresException>(() => invalidProvider.ExecuteNonQueryAsync());
        }
        finally
        {
            await using var drop = admin.CreateCommand($"DROP SCHEMA {schema} CASCADE");
            await drop.ExecuteNonQueryAsync();
        }
    }

    [PostgresFact]
    public async Task FreshSchemaMigratesAndFailedPageDoesNotLeaveRunOrCandles()
    {
        var schema = "test_" + Guid.NewGuid().ToString("N");
        var connectionString = Environment.GetEnvironmentVariable("CANDLE_FORGE_TEST_DATABASE")!;
        await using var admin = NpgsqlDataSource.Create(connectionString);
        try
        {
            await MigrateAsync(schema);
            var settings = new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = schema };
            await using var dataSource = NpgsqlDataSource.Create(settings.ConnectionString);
            // An invalid audit value fails after the provider, run and candle were inserted.
            await using (var constraint = dataSource.CreateCommand("ALTER TABLE import_pages ADD CHECK (candle_count < 0)"))
                await constraint.ExecuteNonQueryAsync();
            var start = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
            var request = new ImportRequest("BTC-EUR", 3600, start, start.AddHours(1));
            var store = new PostgresCandleStore(dataSource);
            await Assert.ThrowsAsync<PostgresException>(() => store.SavePageAsync(request, Guid.NewGuid(), start,
                request.End, [new(start, 1, 2, 1, 2, 0)], 0, default));
            await using var count = dataSource.CreateCommand("SELECT (SELECT count(*) FROM providers) + (SELECT count(*) FROM import_runs) + (SELECT count(*) FROM candles) + (SELECT count(*) FROM import_pages)");
            Assert.Equal(0L, await count.ExecuteScalarAsync());
        }
        finally
        {
            await using var drop = admin.CreateCommand($"DROP SCHEMA IF EXISTS {schema} CASCADE");
            await drop.ExecuteNonQueryAsync();
        }
    }

    [PostgresFact]
    public async Task SimulationRetainsSnapshotAndAtomicallyPersistsReproducibleResults()
    {
        var schema = "test_" + Guid.NewGuid().ToString("N");
        var connectionString = Environment.GetEnvironmentVariable("CANDLE_FORGE_TEST_DATABASE")!;
        await using var admin = NpgsqlDataSource.Create(connectionString);
        try
        {
            await MigrateAsync(schema);
            var settings = new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = schema };
            await using var dataSource = NpgsqlDataSource.Create(settings.ConnectionString);
            var start = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
            var market = new ImportRequest("BTC-EUR", 3600, start, start.AddHours(4));
            Candle[] candles = [new(start, 10, 11, 10, 11, 1), new(start.AddHours(1), 12, 13, 12, 13, 1),
                new(start.AddHours(2), 20, 21, 20, 21, 1), new(start.AddHours(3), 22, 23, 22, 23, 1)];
            await new PostgresCandleStore(dataSource).SavePageAsync(market, Guid.NewGuid(), start, market.End, candles, 0, default);
            var store = new PostgresSimulationStore(dataSource);
            var request = new SimulationRequest(market, 1000, new BreakoutParameters(1, 1, 50), 0, 0);
            var snapshot = await store.StartAsync(request, start.AddYears(1), default);
            await using (var mutate = dataSource.CreateCommand("UPDATE candles SET volume = 999"))
                await mutate.ExecuteNonQueryAsync();
            await using (var retained = dataSource.CreateCommand("SELECT min(volume) FROM simulation_candles"))
                Assert.Equal(1m, await retained.ExecuteScalarAsync());
            var result = new SimulationEngine().Run(snapshot.Candles, 3600, 1000, 0, 0, request.CreateStrategy(), default);
            await using (var constraint = dataSource.CreateCommand("ALTER TABLE simulation_results ADD CONSTRAINT reject_results CHECK (fill_count < 0)"))
                await constraint.ExecuteNonQueryAsync();
            await Assert.ThrowsAsync<PostgresException>(() => store.CompleteAsync(snapshot.RunId, result, start.AddYears(1), default));
            await using (var partial = dataSource.CreateCommand("SELECT count(*) FROM simulation_decisions"))
                Assert.Equal(0L, await partial.ExecuteScalarAsync());
            await using (var constraint = dataSource.CreateCommand("ALTER TABLE simulation_results DROP CONSTRAINT reject_results"))
                await constraint.ExecuteNonQueryAsync();
            await store.CompleteAsync(snapshot.RunId, result, start.AddYears(1), default);
            var tradeReport = await new BuildTradeReport(new PostgresTradeReportReader(dataSource)).ExecuteAsync(snapshot.RunId, default);
            Assert.Equal(50m, Assert.Single(tradeReport.Trades.ClosedTrades).NetProfit);
            Assert.Equal(1150m, tradeReport.BuyAndHoldEquity);
            Assert.Equal(start.AddHours(2), tradeReport.Run.BenchmarkEntryTime);
            Assert.Equal("CloseAbovePreviousHigh", tradeReport.Trades.ClosedTrades[0].EntryReason);
            Assert.Equal(50m, tradeReport.Trades.ClosedTrades[0].Excursion!.FavorableAmount);
            Assert.Equal(0m, tradeReport.Trades.ClosedTrades[0].Excursion!.AdverseAmount);
            await Assert.ThrowsAsync<InvalidOperationException>(() => new PostgresTradeReportReader(dataSource).ReadAsync(Guid.NewGuid(), default));
            await using (var completed = dataSource.CreateCommand("SELECT count(*) FROM simulation_runs r JOIN simulation_results s ON s.run_id = r.id WHERE r.status = 'Completed' AND s.final_equity = 1050 AND s.fill_count = 2"))
                Assert.Equal(1L, await completed.ExecuteScalarAsync());
            await using (var decisions = dataSource.CreateCommand("SELECT count(*) FROM simulation_decisions"))
                Assert.Equal(4L, await decisions.ExecuteScalarAsync());
            await using (var fills = dataSource.CreateCommand("SELECT count(*) FROM simulation_fills"))
                Assert.Equal(2L, await fills.ExecuteScalarAsync());
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.CompleteAsync(snapshot.RunId, result, start.AddYears(1), default));
            var second = await store.StartAsync(request, start.AddYears(1), default);
            await Assert.ThrowsAsync<InvalidOperationException>(() => new PostgresTradeReportReader(dataSource).ReadAsync(second.RunId, default));
            await using (var configurations = dataSource.CreateCommand("SELECT count(*) FROM strategy_configurations"))
                Assert.Equal(1L, await configurations.ExecuteScalarAsync());
            await store.FailAsync(second.RunId, "Cancelled", "OperationCanceledException", start.AddYears(1), default);
            await using var cancelled = dataSource.CreateCommand("SELECT count(*) FROM simulation_runs WHERE status = 'Cancelled' AND finished_at IS NOT NULL");
            Assert.Equal(1L, await cancelled.ExecuteScalarAsync());
            var targetRequest = request with { Parameters = new BreakoutParameters(1, 24, 50, 2, 2) };
            var targetSnapshot = await store.StartAsync(targetRequest, start.AddYears(1), default);
            var targetResult = new SimulationEngine().Run(targetSnapshot.Candles, 3600, 1000, 0, 0,
                targetRequest.CreateStrategy(), default);
            await store.CompleteAsync(targetSnapshot.RunId, targetResult, start.AddYears(1), default);
            var targetReport = await new BuildTradeReport(new PostgresTradeReportReader(dataSource)).ExecuteAsync(targetSnapshot.RunId, default);
            Assert.Equal("2", targetReport.Run.StrategyVersion);
            Assert.Equal("TakeProfitReached", Assert.Single(targetReport.Trades.ClosedTrades).ExitReason);
            await using var targets = dataSource.CreateCommand("SELECT count(*) FROM strategy_configurations c JOIN strategy_versions v ON v.id = c.strategy_version_id WHERE v.version = '2' AND c.parameters->>'take_profit_percent' = '2'");
            Assert.Equal(1L, await targets.ExecuteScalarAsync());
            var scaleMarket = new ImportRequest("BTC-EUR", 3600, start, start.AddHours(6));
            Candle[] scaleCandles = [new(start, 90, 90, 90, 90, 1), new(start.AddHours(1), 100, 100, 100, 100, 1),
                new(start.AddHours(2), 100, 100, 94, 94, 1), new(start.AddHours(3), 90, 90, 90, 90, 1),
                new(start.AddHours(4), 90, 90, 90, 90, 1), new(start.AddHours(5), 90, 90, 90, 90, 1)];
            await new PostgresCandleStore(dataSource).SavePageAsync(scaleMarket, Guid.NewGuid(), start, scaleMarket.End, scaleCandles, 0, default);
            var scaleRequest = new SimulationRequest(scaleMarket, 1000, new BreakoutParameters(1, 3, 20, 2, 20, 5, 20), 0, 0);
            var scaleSnapshot = await store.StartAsync(scaleRequest, start.AddYears(1), default);
            var scaleResult = new SimulationEngine().Run(scaleSnapshot.Candles, 3600, 1000, 0, 0,
                scaleRequest.CreateStrategy(), default);
            await store.CompleteAsync(scaleSnapshot.RunId, scaleResult, start.AddYears(1), default);
            var scaleReport = await new BuildTradeReport(new PostgresTradeReportReader(dataSource)).ExecuteAsync(scaleSnapshot.RunId, default);
            Assert.Equal("3", scaleReport.Run.StrategyVersion);
            var phase = Assert.Single(scaleReport.Trades.Phases);
            Assert.Equal(2, phase.Entries.Count);
            Assert.Equal("ScaleInLossReached", phase.Entries[1].DecisionReason);
            Assert.Equal(start.AddHours(5), phase.ExitTime);
            Assert.Equal(2, scaleReport.Trades.ClosedTrades.Count);
            Assert.InRange(scaleReport.Trades.RealizedProfit, -20.00000001m, -19.99999999m);
            var meanRequest = new SimulationRequest(scaleMarket, 1000, new MeanReversionParameters(1, 5, 2, 20, 2, 4), 0, 0);
            var meanSnapshot = await store.StartAsync(meanRequest, start.AddYears(1), default);
            var meanResult = new SimulationEngine().Run(meanSnapshot.Candles, 3600, 1000, 0, 0, meanRequest.CreateStrategy(), default);
            await store.CompleteAsync(meanSnapshot.RunId, meanResult, start.AddYears(1), default);
            var meanReport = await new BuildTradeReport(new PostgresTradeReportReader(dataSource)).ExecuteAsync(meanSnapshot.RunId, default);
            Assert.Equal("mean-reversion", meanReport.Run.Strategy);
            Assert.Equal("1", meanReport.Run.StrategyVersion);
            var meanTrade = Assert.Single(meanReport.Trades.ClosedTrades);
            Assert.Equal("CloseBelowLookbackDrop", meanTrade.EntryReason);
            Assert.Equal("MaximumHoldingPeriodReached", meanTrade.ExitReason);
            Assert.Equal(start.AddHours(3), meanTrade.EntryTime);
            Assert.Equal(start.AddHours(5), meanTrade.ExitTime);
            await using var meanParameters = dataSource.CreateCommand("SELECT count(*) FROM strategy_configurations c JOIN strategy_versions v ON v.id=c.strategy_version_id WHERE v.code='mean-reversion' AND c.parameters->>'drop_percent'='5'");
            Assert.Equal(1L, await meanParameters.ExecuteScalarAsync());
        }
        finally
        {
            await using var drop = admin.CreateCommand($"DROP SCHEMA IF EXISTS {schema} CASCADE");
            await drop.ExecuteNonQueryAsync();
        }
    }

    private static async Task MigrateAsync(string schema, string? target = null)
    {
        // Exercise the deployment CLI instead of maintaining another migration runner.
        var settings = new ProcessStartInfo
        {
            FileName = OperatingSystem.IsWindows() ? "cmd.exe" : "flyway",
            WorkingDirectory = AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        if (OperatingSystem.IsWindows())
        {
            settings.ArgumentList.Add("/d");
            settings.ArgumentList.Add("/c");
            settings.ArgumentList.Add("flyway");
        }
        settings.ArgumentList.Add("migrate");
        settings.Environment["FLYWAY_SCHEMAS"] = schema;
        settings.Environment["FLYWAY_DEFAULT_SCHEMA"] = schema;
        settings.Environment["FLYWAY_LOCATIONS"] = "filesystem:database/migrations";
        settings.Environment["FLYWAY_BASELINE_ON_MIGRATE"] = "false";
        settings.Environment["FLYWAY_CLEAN_DISABLED"] = "true";
        if (target is null)
            settings.Environment.Remove("FLYWAY_TARGET");
        else
            settings.Environment["FLYWAY_TARGET"] = target;
        using var process = Process.Start(settings) ?? throw new InvalidOperationException("Could not start Flyway.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
        await Task.WhenAll(output, error);
        // JDBC diagnostics can contain credentials, so do not include process output.
        Assert.True(process.ExitCode == 0, $"Flyway failed with exit code {process.ExitCode}. Check the test database configuration.");
    }

    private sealed class PostgresFactAttribute : FactAttribute
    {
        public PostgresFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CANDLE_FORGE_TEST_DATABASE")) ||
                string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FLYWAY_URL")))
                Skip = "Set CANDLE_FORGE_TEST_DATABASE and FLYWAY_URL for the same test database; install Flyway on PATH.";
        }
    }
}
