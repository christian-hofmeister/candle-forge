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
            await MigrateAsync(schema);
            await MigrateAsync(schema);
            await using (var history = dataSource.CreateCommand("SELECT count(*) FROM flyway_schema_history WHERE version = '1' AND success"))
                Assert.Equal(1L, await history.ExecuteScalarAsync());
            var start = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
            var request = new ImportRequest("BTC-EUR", 3600, start, start.AddHours(1));
            var run = Guid.NewGuid();
            Candle[] candles = [new(start, 1, 2, 1, 2, 0)];
            await store.SavePageAsync(request, run, start, request.End, candles, 0, default);
            await store.SavePageAsync(request, Guid.NewGuid(), start, request.End, candles, 0, default);
            await using var count = dataSource.CreateCommand("SELECT count(*) FROM candles");
            Assert.Equal(1L, await count.ExecuteScalarAsync());
            // Duplicate audit identity forces rollback after the upsert has already executed.
            await Assert.ThrowsAsync<PostgresException>(() => store.SavePageAsync(request, run, start, request.End,
                [new(start, 2, 3, 1, 2, 0)], 0, default));
            await using var price = dataSource.CreateCommand("SELECT open FROM candles");
            Assert.Equal(1m, await price.ExecuteScalarAsync());
        }
        finally
        {
            await using var drop = admin.CreateCommand($"DROP SCHEMA {schema} CASCADE");
            await drop.ExecuteNonQueryAsync();
        }
    }

    private static async Task MigrateAsync(string schema)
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
