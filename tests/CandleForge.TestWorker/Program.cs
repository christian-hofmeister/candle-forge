using CandleForge;
using CandleForge.Application.Configuration;
using CandleForge.Application.Contracts;
using CandleForge.Infrastructure.Adapters.PostgreSql;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;

try
{
    if (args.Length != 1 || args[0] != "hold-writer-lock") return 2;
    var configuration = Environment.GetEnvironmentVariable("CANDLE_FORGE_TEST_DATABASE");
    if (string.IsNullOrWhiteSpace(configuration)) return 2;
    await using var source = NpgsqlDataSource.Create(configuration);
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
