using System.Globalization;
using CandleForge.Application;
using CandleForge.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

if (args.Length == 0 || args[0] is "--help" or "-h")
{
    Console.WriteLine("Usage: CandleForge import PRODUCT INTERVAL_SECONDS START_UTC END_UTC");
    Console.WriteLine("Apply database migrations with Flyway before importing (see README).");
    Console.WriteLine("Example: CandleForge import BTC-EUR 3600 2025-01-01T00:00:00Z 2025-02-01T00:00:00Z");
    Console.WriteLine("Set Database__ConnectionString in the environment. The import uses [start, end).");
    return 0;
}

try
{
    if (args[0] != "import" || args.Length != 5)
        throw new ArgumentException("Invalid arguments. Use --help for usage.");

    var request = new ImportRequest(args[1], int.Parse(args[2], CultureInfo.InvariantCulture), ParseUtc(args[3]), ParseUtc(args[4]));
    var builder = Host.CreateApplicationBuilder();
    builder.Services.AddOptions<DatabaseOptions>().Bind(builder.Configuration.GetSection("Database"))
        .Validate(options => !string.IsNullOrWhiteSpace(options.ConnectionString), "Set Database__ConnectionString.")
        .ValidateOnStart();
    builder.Services.AddSingleton(serviceProvider =>
        NpgsqlDataSource.Create(serviceProvider.GetRequiredService<IOptions<DatabaseOptions>>().Value.ConnectionString));
    builder.Services.AddSingleton(TimeProvider.System);
    builder.Services.AddHttpClient<ICandleSource, CoinbaseCandleSource>(client =>
    {
        client.BaseAddress = new Uri("https://api.coinbase.com/");
        client.Timeout = TimeSpan.FromSeconds(30);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("CandleForge/1.0");
    });
    builder.Services.AddSingleton<PostgresCandleStore>();
    builder.Services.AddSingleton<ICandleStore>(serviceProvider => serviceProvider.GetRequiredService<PostgresCandleStore>());
    builder.Services.AddTransient<ImportCandles>();
    using var host = builder.Build();
    await host.StartAsync();
    var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
    try
    {
        await host.Services.GetRequiredService<ImportCandles>().ExecuteAsync(request, lifetime.ApplicationStopping);
    }
    finally
    {
        await host.StopAsync(CancellationToken.None);
    }
    return 0;
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Import cancelled. Committed pages are retained; rerun the same range to recover.");
    return 130;
}
catch (Exception exception)
{
    // Connection errors may contain deployment details. Never print connection strings or full exceptions here.
    Console.Error.WriteLine($"Operation failed ({exception.GetType().Name}). Check arguments, configuration, database availability and Coinbase connectivity. Use --help for usage.");
    return 1;
}

static DateTimeOffset ParseUtc(string value)
{
    if (!value.EndsWith('Z') || !DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var timestamp))
        throw new ArgumentException("Timestamps must use ISO 8601 UTC with a trailing Z.");
    return timestamp;
}

public sealed class DatabaseOptions
{
    public string ConnectionString { get; set; } = "";
}
