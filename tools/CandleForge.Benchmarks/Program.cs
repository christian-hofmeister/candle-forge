using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using CandleForge.Application.Configuration;
using CandleForge.Application.Contracts;
using CandleForge.Application.UseCases;
using CandleForge.Domain;
using CandleForge.Infrastructure.Adapters.PostgreSql;
using Microsoft.Extensions.Options;
using Npgsql;

if (args.Length != 3 || args[0] is not ("legacy" or "bulk" or "verification") ||
    !int.TryParse(args[1], out var count) || count < 1 ||
    !int.TryParse(args[2], out var size) || size is < 1 or > 100_000)
{
    Console.Error.WriteLine("Usage: legacy|bulk <candle-count> <batch-size> or verification <candle-count> <legacy-page-samples>. Set CANDLE_FORGE_BENCHMARK_DATABASE to a disposable database ending in _benchmark.");
    return 2;
}
var connectionString = Environment.GetEnvironmentVariable("CANDLE_FORGE_BENCHMARK_DATABASE");
if (string.IsNullOrWhiteSpace(connectionString)) throw new InvalidOperationException("Set CANDLE_FORGE_BENCHMARK_DATABASE.");
var settings = new NpgsqlConnectionStringBuilder(connectionString);
if (settings.Database is null || !settings.Database.EndsWith("_benchmark", StringComparison.Ordinal))
    throw new InvalidOperationException("Use a disposable benchmark database ending in _benchmark.");
var schema = "benchmark_" + Guid.NewGuid().ToString("N");
await using var admin = NpgsqlDataSource.Create(connectionString);
try
{
    await MigrateAsync(settings, schema);
    settings.SearchPath = schema;
    await using var dataSource = NpgsqlDataSource.Create(settings.ConnectionString);
    await using var versionCommand = dataSource.CreateCommand("SHOW server_version");
    var postgresVersion = await versionCommand.ExecuteScalarAsync();
    var start = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
    var market = new ImportRequest("BTCUSDT", 60, start, start.AddMinutes(count), MarketProviders.BinanceSpot);
    if (args[0] == "verification")
    {
        await VerificationBenchmark.RunAsync(dataSource, market, count, size, postgresVersion);
        return 0;
    }
    var store = new PostgresImportRecoveryStore(dataSource, TimeProvider.System,
        Options.Create(new ArchivePersistenceOptions { MaxCandlesPerPage = size, MaxSourceBatchRecords = size }));
    ImportWork? work = null;
    if (args[0] == "bulk")
    {
        var pending = await store.GetOrCreateAsync(market, new("https://example.test/benchmark.zip", new string('a', 64)), default);
        work = await store.TransitionAsync(pending.RunId, pending.Revision, ImportWorkState.Running, null, default);
    }
    var stopwatch = Stopwatch.StartNew();
    if (work is not null)
    {
        var assembler = new SourcePageAssembler(Options.Create(new ArchivePersistenceOptions { MaxCandlesPerPage = size, MaxSourceBatchRecords = size }));
        await new PersistArchivePages(store, assembler).ExecuteAsync(work, work.Source, Generate(start, count, size), default);
    }
    else
    {
        var legacy = new PostgresCandleStore(dataSource);
        var runId = Guid.NewGuid();
        await foreach (var batch in Generate(start, count, size))
            await legacy.SavePageAsync(market, runId, start.AddMinutes(batch.SourceRowStart), start.AddMinutes(batch.SourceRowEnd), batch.Candles, 0, default);
    }
    stopwatch.Stop();
    await using var verify = dataSource.CreateCommand("SELECT count(*) FROM candles");
    if ((long)(await verify.ExecuteScalarAsync())! != count) throw new InvalidOperationException("Benchmark candle count mismatch.");
    using var process = Process.GetCurrentProcess();
    process.Refresh();
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        Mode = args[0], Candles = count, BatchSize = size, ElapsedSeconds = stopwatch.Elapsed.TotalSeconds,
        CandlesPerSecond = count / stopwatch.Elapsed.TotalSeconds,
        PeakWorkingSetMiB = process.PeakWorkingSet64 / (1024d * 1024),
        Runtime = RuntimeInformation.FrameworkDescription, Postgres = postgresVersion,
        OS = RuntimeInformation.OSDescription, LogicalProcessors = Environment.ProcessorCount
    }));
}
finally
{
    await using var drop = admin.CreateCommand($"DROP SCHEMA IF EXISTS {schema} CASCADE");
    await drop.ExecuteNonQueryAsync();
}
return 0;

static async IAsyncEnumerable<ArchiveCandleBatch> Generate(DateTimeOffset start, int count, int size)
{
    for (var row = 0; row < count; row += size)
    {
        var end = Math.Min(row + size, count);
        var candles = new Candle[end - row];
        for (var index = row; index < end; index++) candles[index - row] = new(start.AddMinutes(index), 100.123456789012345678m, 102, 99, 101, 0);
        yield return new(row, end, candles, end == count);
    }
    await Task.CompletedTask;
}

static async Task MigrateAsync(NpgsqlConnectionStringBuilder settings, string schema)
{
    var info = new ProcessStartInfo
    {
        FileName = OperatingSystem.IsWindows() ? "cmd.exe" : "flyway",
        WorkingDirectory = AppContext.BaseDirectory, UseShellExecute = false, CreateNoWindow = true,
        RedirectStandardOutput = true, RedirectStandardError = true
    };
    if (OperatingSystem.IsWindows())
    {
        info.ArgumentList.Add("/d"); info.ArgumentList.Add("/c"); info.ArgumentList.Add("flyway");
    }
    info.ArgumentList.Add("migrate");
    info.Environment["FLYWAY_URL"] = FormattableString.Invariant($"jdbc:postgresql://{settings.Host}:{settings.Port}/{settings.Database}");
    info.Environment["FLYWAY_USER"] = settings.Username;
    info.Environment["FLYWAY_PASSWORD"] = settings.Password;
    info.Environment["FLYWAY_SCHEMAS"] = schema;
    info.Environment["FLYWAY_DEFAULT_SCHEMA"] = schema;
    info.Environment["FLYWAY_LOCATIONS"] = "filesystem:database/migrations";
    info.Environment["FLYWAY_BASELINE_ON_MIGRATE"] = "false";
    info.Environment["FLYWAY_CLEAN_DISABLED"] = "true";
    info.Environment.Remove("FLYWAY_TARGET");
    using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start Flyway.");
    var output = process.StandardOutput.ReadToEndAsync();
    var error = process.StandardError.ReadToEndAsync();
    using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
    try { await process.WaitForExitAsync(timeout.Token); }
    catch (OperationCanceledException) { process.Kill(entireProcessTree: true); throw; }
    await Task.WhenAll(output, error);
    if (process.ExitCode != 0) throw new InvalidOperationException($"Flyway failed with exit code {process.ExitCode}.");
}
