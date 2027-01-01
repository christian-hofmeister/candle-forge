using CandleForge;
using CandleForge.Application.Configuration;
using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;
using CandleForge.Infrastructure.Adapters.PostgreSql;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;

try
{
    if (args.Length != 1 || args[0] is not ("hold-writer-lock" or "hold-throttle" or "hold-maintenance-lock")) return 2;
    var configuration = Environment.GetEnvironmentVariable("CANDLE_FORGE_TEST_DATABASE");
    if (string.IsNullOrWhiteSpace(configuration)) return 2;
    await using var source = NpgsqlDataSource.Create(configuration);
    if (args[0] == "hold-maintenance-lock")
    {
        var operationLock = new PostgresMarketMaintenanceLock(source, TimeProvider.System,
            Options.Create(new MarketMaintenanceOptions()), NullLogger<PostgresMarketMaintenanceLock>.Instance);
        await using var maintenanceLease = await operationLock.TryAcquireAsync(MaintenanceOperation.Sync, default);
        if (maintenanceLease is null) return 2;
        var claim = await maintenanceLease.Store.TryClaimAsync(new("BTCUSDT"), Guid.NewGuid(), DateTimeOffset.UtcNow, default);
        if (claim is null) return 2;
        Console.WriteLine("READY");
        await Console.In.ReadLineAsync().WaitAsync(TimeSpan.FromMinutes(2));
        return 0;
    }
    if (args[0] == "hold-throttle")
    {
        IRequestThrottle throttle = new PostgresRequestThrottle(source, TimeProvider.System,
            Options.Create(new ThrottleOptions()), NullLogger<PostgresRequestThrottle>.Instance);
        await using var permit = await throttle.AcquireAsync("BinanceRest", 2, default);
        Console.WriteLine("READY");
        var line = await Console.In.ReadLineAsync().WaitAsync(TimeSpan.FromMinutes(2));
        if (line == "cooldown")
        {
            await permit.ReportAsync(new(TimeSpan.FromMinutes(5), new Dictionary<int, long>()), default);
            Console.WriteLine("COOLDOWN");
            await Console.In.ReadLineAsync().WaitAsync(TimeSpan.FromMinutes(2));
        }
        return 0;
    }
    var writerLock = new PostgresMarketWriterLock(
        source, TimeProvider.System,
        Options.Create(
            new MarketWriterLockOptions { 
                    AcquireTimeout = TimeSpan.FromSeconds(5), 
                    PollInterval = TimeSpan.FromMilliseconds(20) 
                }),
        Options.Create(
            new ArchivePersistenceOptions()), 
        NullLogger<PostgresMarketWriterLock>.Instance
    );

    var start = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
    await using var lease = await writerLock.AcquireAsync(new("BTCUSDT", 60, start, start.AddMinutes(1), MarketProviders.BinanceSpot), default);
    Console.WriteLine("READY");
    await Console.In.ReadLineAsync().WaitAsync(TimeSpan.FromMinutes(2));
    return 0;
}
catch (Exception exception)
{
    Console.Error.WriteLine(FailureDiagnostics.Describe(exception));
    return 1;
}
