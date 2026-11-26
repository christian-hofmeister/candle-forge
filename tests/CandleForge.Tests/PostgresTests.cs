using CandleForge.Application;
using CandleForge.Domain;
using CandleForge.Infrastructure;
using Npgsql;
using System.Diagnostics;
using Xunit;

namespace CandleForge.Tests;

public sealed class PostgresTests
{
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
