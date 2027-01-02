using System.Globalization;
using CandleForge;
using CandleForge.Application.Configuration;
using CandleForge.Application.Contracts;
using CandleForge.Application.Exceptions;
using CandleForge.Application.Ports;
using CandleForge.Application.UseCases;
using CandleForge.Infrastructure.Adapters.Binance;
using CandleForge.Infrastructure.Adapters;
using CandleForge.Infrastructure.Adapters.Coinbase;
using CandleForge.Infrastructure.Adapters.PostgreSql;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using static CandleForge.CliTimestamp;

if (args.Length == 0 || args[0] is "--help" or "-h")
{
    Console.WriteLine("Usage: CandleForge import PRODUCT INTERVAL_SECONDS START_UTC END_UTC [--provider PROVIDER]");
    Console.WriteLine("       CandleForge import-archive SYMBOL [START_UTC END_UTC] (Binance Spot, one minute)");
    Console.WriteLine("       CandleForge sync SYMBOL [BOOTSTRAP_START_UTC] (Binance Spot, completed one-minute tail)");
    Console.WriteLine("       CandleForge verify PROVIDER INSTRUMENT INTERVAL_SECONDS START_UTC END_UTC");
    Console.WriteLine("       CandleForge status PROVIDER INSTRUMENT INTERVAL_SECONDS [START_UTC END_UTC]");
    Console.WriteLine("       CandleForge repair SYMBOL START_UTC END_UTC [--replace-invalid] (Binance Spot, max 1000 minutes)");
    Console.WriteLine("       CandleForge sync-all | verify-all | repair-all | status-all");
    Console.WriteLine("       CandleForge check-db");
    Console.WriteLine("       CandleForge series --help");
    Console.WriteLine("       CandleForge simulate CONFIGURATION_JSON (see simulation.example.json)");
    Console.WriteLine("       CandleForge report RUN_ID");
    Console.WriteLine("Apply database migrations with Flyway before importing (see README).");
    Console.WriteLine("Example: CandleForge import BTC-EUR 3600 2025-01-01T00:00:00Z 2025-02-01T00:00:00Z");
    Console.WriteLine("Set Database__ConnectionString in the environment. The import uses [start, end).");
    return 0;
}

if (args is ["series", "--help" or "-h"])
{
    Console.WriteLine(SeriesCommand.Help);
    return 0;
}

try
{
    var seriesCommand = args[0] == "series" ? SeriesCommand.Parse(args) : null;
    MaintenanceOperation? maintenance = args.Length == 1 ? args[0] switch
    {
        "sync-all" => MaintenanceOperation.Sync,
        "verify-all" => MaintenanceOperation.Verify,
        "repair-all" => MaintenanceOperation.Repair,
        "status-all" => MaintenanceOperation.Status,
        _ => null
    } : null;
    var repair = args[0] == "repair" && (args.Length == 4 || args.Length == 5 && args[4] == "--replace-invalid");
    var verify = args[0] == "verify" && args.Length == 6;
    var status = args[0] == "status" && args.Length is 4 or 6;
    var checkDatabase = args[0] == "check-db" && args.Length == 1;
    var simulate = args[0] == "simulate" && args.Length == 2;
    var report = args[0] == "report" && args.Length == 2;
    var archiveImport = args[0] == "import-archive" && args.Length is 2 or 4;
    var sync = args[0] == "sync" && args.Length is 2 or 3;
    if (seriesCommand is null && maintenance is null && !checkDatabase && !simulate && !report && !archiveImport && !sync && !verify && !repair && !status && (args[0] != "import" || (args.Length != 5 && (args.Length != 7 || args[5] != "--provider"))))
        throw new ArgumentException("Invalid arguments. Use --help for usage.");

    var reportRunId = report ? Guid.Parse(args[1]) : Guid.Empty;
    var repairRequest = repair ? new ImportRequest(args[1], 60, ParseUtc(args[2]), ParseUtc(args[3]), MarketProviders.BinanceSpot) : null;
    var verificationRequest = verify ? new ImportRequest(args[2], int.Parse(args[3], CultureInfo.InvariantCulture), ParseUtc(args[4]), ParseUtc(args[5]), args[1]) : null;
    var request = seriesCommand is not null || maintenance is not null || checkDatabase || simulate || report || archiveImport || sync || verify || repair || status ? null : new ImportRequest(args[1], int.Parse(args[2], CultureInfo.InvariantCulture), ParseUtc(args[3]), ParseUtc(args[4]), args.Length == 7 ? args[6] : MarketProviders.Coinbase);
    var syncStart = sync && args.Length == 3 ? ParseUtc(args[2]) : (DateTimeOffset?)null;
    var archiveStart = archiveImport && args.Length == 4 ? ParseUtc(args[2]) : (DateTimeOffset?)null;
    var archiveEnd = archiveImport && args.Length == 4 ? ParseUtc(args[3]) : (DateTimeOffset?)null;
    var simulationRequest = simulate ? await SimulationConfiguration.LoadAsync(args[1]) : null;
    if (request?.Provider == MarketProviders.BinanceSpot && request.IntervalSeconds != 60)
        throw new ArgumentException("Binance archive imports support one-minute candles only.");
    var builder = Host.CreateApplicationBuilder();
    if (verify || repair || status || seriesCommand is not null || maintenance is not null) builder.Logging.ClearProviders();
    if (repair || seriesCommand is not null || maintenance is not null) builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
    builder.Services.AddOptions<DatabaseOptions>().Bind(builder.Configuration.GetSection("Database"))
        .Validate(options => !string.IsNullOrWhiteSpace(options.ConnectionString), "Set Database__ConnectionString.")
        .ValidateOnStart();
    builder.Services.AddSingleton(serviceProvider =>
        NpgsqlDataSource.Create(serviceProvider.GetRequiredService<IOptions<DatabaseOptions>>().Value.ConnectionString));
    builder.Services.AddMarketSeriesPersistence();
    builder.Services.AddScoped<ManageMarketSeries>();
    builder.Services.AddScoped<OnboardMarketSeries>();
    builder.Services.AddScoped<SeriesCli>();
    builder.Services.AddSingleton(TimeProvider.System);
    builder.Services.AddOptions<MarketMaintenanceOptions>().Bind(builder.Configuration.GetSection("Maintenance"))
        .Validate(options => options.IsValid(), "Invalid market maintenance budgets or operation lease settings.");
    builder.Services.AddSingleton<IMarketMaintenanceOperationLock, PostgresMarketMaintenanceLock>();
    builder.Services.AddTransient<RunMarketMaintenance>();
    builder.Services.AddTransient<IMarketMaintenanceExecutor, ExecuteMarketMaintenance>();
    if (maintenance is not null && builder.Configuration["Maintenance:VerifyMinutes"] is null &&
        builder.Configuration["VERIFY_MINUTES"] is { Length: > 0 } verifyMinutes)
        builder.Services.PostConfigure<MarketMaintenanceOptions>(options =>
            options.VerifyMinutes = int.Parse(verifyMinutes, CultureInfo.InvariantCulture));
    builder.Services.AddOptions<RestSyncOptions>().Bind(builder.Configuration.GetSection("RestSync"))
        .Validate(options => options.IsValid(), "Invalid RestSync settings.").ValidateOnStart();
    builder.Services.AddOptions<ThrottleOptions>().Bind(builder.Configuration.GetSection("Throttle"))
        .Validate(options => options.IsValid(), "Invalid Throttle policies.").ValidateOnStart();
    builder.Services.AddSingleton<IRequestThrottle, PostgresRequestThrottle>();
    builder.Services.AddTransient<SynchronizeRestTail>();
    builder.Services.AddSingleton<ISyncAttemptStore, PostgresSyncAttemptStore>();
    builder.Services.AddTransient<TrackRestSynchronization>();
    builder.Services.AddSingleton<IVerificationReader, PostgresVerificationReader>();
    builder.Services.AddSingleton<IMarketStatusReader, PostgresVerificationReader>();
    builder.Services.AddTransient<BuildMarketStatus>();
    builder.Services.AddTransient<VerifyHistoricalData>();
    builder.Services.AddTransient<RepairHistoricalData>();
    builder.Services.AddTransient<RepairArchiveAnomalies>();
    builder.Services.AddHttpClient<IRestCandleSource, BinanceRestCandleSource>(client => client.Timeout = Timeout.InfiniteTimeSpan)
        .AddHttpMessageHandler(services => new ProviderThrottleHandler("BinanceRest", services.GetRequiredService<IRequestThrottle>(),
            services.GetRequiredService<IOptions<ThrottleOptions>>(), services.GetRequiredService<TimeProvider>()))
        .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
    builder.Services.AddOptions<MarketWriterLockOptions>().Bind(builder.Configuration.GetSection("MarketWriterLock"))
        .Validate(options => options.IsValid(), "Invalid MarketWriterLock timeout or poll interval.").ValidateOnStart();
    builder.Services.AddSingleton<IMarketWriterLock, PostgresMarketWriterLock>();
    builder.Services.AddOptions<ArchiveImportOptions>().Bind(builder.Configuration.GetSection("ArchiveImport"))
        .Validate(options => options.IsValid(), "Invalid ArchiveImport range or resource limits.")
        .Validate<IOptions<ArchivePersistenceOptions>>((options, limits) => options.ParserBatchSize is null ||
            options.ParserBatchSize <= limits.Value.MaxCandlesPerPage && options.ParserBatchSize <= limits.Value.MaxSourceBatchRecords,
            "ArchiveImport parser batch exceeds ArchivePersistence limits.").ValidateOnStart();
    builder.Services.AddSingleton<IArchiveCandleParser, BinanceArchiveParser>();
    builder.Services.AddTransient<ImportBinanceArchives>();
    builder.Services.AddOptions<BinanceArchiveDownloadOptions>().Bind(builder.Configuration.GetSection("BinanceArchives"))
        .Validate(options => options.IsValid(), "Invalid BinanceArchives download limits, directory or retry settings.")
        .ValidateOnStart();
    builder.Services.AddSingleton<ArchiveTemporaryStorage>();
    builder.Services.AddSingleton<BinanceArchivePlanner>();
    builder.Services.AddSingleton<IArchivePlanner>(services => services.GetRequiredService<BinanceArchivePlanner>());
    builder.Services.AddHttpClient<IArchiveDownloader, BinanceArchiveDownloader>(client =>
    {
        client.Timeout = Timeout.InfiniteTimeSpan;
        client.DefaultRequestHeaders.UserAgent.ParseAdd("CandleForge/1.0");
    }).AddHttpMessageHandler(services => new ProviderThrottleHandler("BinanceArchives", services.GetRequiredService<IRequestThrottle>(),
        services.GetRequiredService<IOptions<ThrottleOptions>>(), services.GetRequiredService<TimeProvider>()))
        .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
    builder.Services.AddHttpClient<ICandleSource, CoinbaseCandleSource>(client =>
    {
        client.BaseAddress = new Uri("https://api.coinbase.com/");
        client.Timeout = TimeSpan.FromSeconds(30);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("CandleForge/1.0");
    }).AddHttpMessageHandler(services => new ProviderThrottleHandler("Coinbase", services.GetRequiredService<IRequestThrottle>(),
        services.GetRequiredService<IOptions<ThrottleOptions>>(), services.GetRequiredService<TimeProvider>()))
        .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
    builder.Services.AddSingleton<PostgresCandleStore>();
    builder.Services.AddSingleton<ICandleStore>(serviceProvider => serviceProvider.GetRequiredService<PostgresCandleStore>());
    builder.Services.AddSingleton<IImportRecoveryStore, PostgresImportRecoveryStore>();
    builder.Services.AddOptions<ArchivePersistenceOptions>().Bind(builder.Configuration.GetSection("ArchivePersistence"))
        .Validate(options => options.IsValid(), "ArchivePersistence limits must be between 1 and 100000.")
        .ValidateOnStart();
    builder.Services.AddSingleton<SourcePageAssembler>();
    builder.Services.AddTransient<PersistArchivePages>();
    builder.Services.AddTransient<ImportCandles>();
    builder.Services.AddSingleton<ISimulationStore, PostgresSimulationStore>();
    builder.Services.AddTransient<SimulateStrategy>();
    builder.Services.AddSingleton<ITradeReportReader, PostgresTradeReportReader>();
    builder.Services.AddTransient<BuildTradeReport>();
    using var host = builder.Build();
    await host.StartAsync();
    var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
    var exitCode = 0;
    try
    {
        if (seriesCommand is not null)
        {
            await using var scope = host.Services.CreateAsyncScope();
            exitCode = await scope.ServiceProvider.GetRequiredService<SeriesCli>().ExecuteAsync(seriesCommand, lifetime.ApplicationStopping);
        }
        else if (maintenance is { } operation)
        {
            await using var scope = host.Services.CreateAsyncScope();
            var result = await scope.ServiceProvider.GetRequiredService<RunMarketMaintenance>().ExecuteAsync(operation,
                scope.ServiceProvider.GetRequiredService<IMarketMaintenanceExecutor>(), lifetime.ApplicationStopping);
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(result));
            exitCode = result.ExitCode;
        }
        else if (checkDatabase)
        {
            await using var connection = await host.Services.GetRequiredService<NpgsqlDataSource>()
                .OpenConnectionAsync(lifetime.ApplicationStopping);
            await using var command = new NpgsqlCommand("SELECT 1", connection);
            await command.ExecuteScalarAsync(lifetime.ApplicationStopping);
            Console.WriteLine("Database connection succeeded.");
        }
        else if (report)
        {
            var tradeReport = await host.Services.GetRequiredService<BuildTradeReport>().ExecuteAsync(reportRunId, lifetime.ApplicationStopping);
            Console.WriteLine(TradeReportFormatter.Format(tradeReport));
        }
        else if (simulate)
        {
            await host.Services.GetRequiredService<SimulateStrategy>().ExecuteAsync(simulationRequest!, lifetime.ApplicationStopping);
        }
        else if (repair)
        {
            var result = await host.Services.GetRequiredService<RepairHistoricalData>().ExecuteAsync(repairRequest!, args.Length == 5, lifetime.ApplicationStopping);
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(result, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            exitCode = result.ExitCode;
        }
        else if (verify)
        {
            var result = await host.Services.GetRequiredService<VerifyHistoricalData>().ExecuteAsync(verificationRequest!, lifetime.ApplicationStopping);
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(result, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            exitCode = result.ExitCode;
        }
        else if (status)
        {
            var result = await host.Services.GetRequiredService<BuildMarketStatus>().ExecuteAsync(
                args[1], args[2], int.Parse(args[3], CultureInfo.InvariantCulture),
                args.Length == 6 ? ParseUtc(args[4]) : null,
                args.Length == 6 ? ParseUtc(args[5]) : null, lifetime.ApplicationStopping);
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(result, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            exitCode = result.ExitCode;
        }
        else if (sync)
        {
            var result = await host.Services.GetRequiredService<TrackRestSynchronization>().ExecuteAsync(args[1], syncStart, lifetime.ApplicationStopping);
            Console.WriteLine($"REST sync {result.RunId}: {result.Pages} pages, {result.Candles} observed candles, {result.MissingIntervals} unresolved intervals; completed cutoff {result.Cutoff:O}. Historical coverage is not verified.");
            exitCode = result.ExitCode;
        }
        else if (archiveImport || request?.Provider == MarketProviders.BinanceSpot)
        {
            var result = await host.Services.GetRequiredService<ImportBinanceArchives>().ExecuteAsync(
                archiveImport ? args[1] : request!.Instrument, archiveImport ? archiveStart : request!.Start,
                archiveImport ? archiveEnd : request!.End, lifetime.ApplicationStopping);
            Console.WriteLine($"Archive import: {result.ProcessedArchives} processed, {result.SkippedArchives} unchanged, {result.MissingArchives} missing archives, {result.UnpublishedArchives} unpublished, {result.CandlesCommitted} newly committed candles, {result.MissingIntervals} audited missing intervals. No new data: {result.NoNewData}. Historical coverage is not verified.");
            Console.WriteLine($"Archive anomalies: {result.ArchiveAnomalies.RejectedRecords} rejected records, {result.ArchiveAnomalies.AffectedIntervals} affected intervals, {result.ArchiveAnomalies.RepairedIntervals} repaired, {result.ArchiveAnomalies.CoveredIntervals} covered, {result.ArchiveAnomalies.ExcludedIntervals} excluded, {result.ArchiveAnomalies.UnresolvedIntervals} unresolved; {result.RepairCandlesInserted} candles inserted by REST repair in this invocation.");
            exitCode = result.ExitCode;
        }
        else
        {
            await host.Services.GetRequiredService<ImportCandles>().ExecuteAsync(request!, lifetime.ApplicationStopping);
        }
    }
    finally
    {
        await host.StopAsync(CancellationToken.None);
    }
    return exitCode;
}
catch (MarketSeriesOperationException exception)
{
    Console.Error.WriteLine(exception.Message);
    return exception.ExitCode;
}
catch (MarketSeriesConcurrencyException exception)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}
catch (SyncBootstrapRequiredException exception)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}
catch (WriterLockTimeoutException)
{
    Console.Error.WriteLine("Market series is busy; bounded writer-lock acquisition timed out. Retry later.");
    return 4;
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Operation cancelled. Committed imports and simulation snapshots are retained.");
    return 130;
}
catch (Exception exception)
{
    // Connection errors may contain deployment details. Never print connection strings or full exceptions here.
    Console.Error.WriteLine($"Operation failed ({exception.GetType().Name}). Check arguments, configuration, database availability and provider connectivity. Use --help for usage.");
    Console.Error.WriteLine(FailureDiagnostics.Describe(exception));
    return 1;
}
