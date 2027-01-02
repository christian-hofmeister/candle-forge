using CandleForge.Application.Configuration;
using CandleForge.Application.Contracts;
using CandleForge.Application.Exceptions;
using CandleForge.Application.Ports;
using CandleForge.Application.UseCases;
using CandleForge.Infrastructure.Adapters.PostgreSql;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace CandleForge.Tests;

public sealed partial class PostgresTests
{
    [PostgresFact]
    public async Task MaintenanceBatchCliCommandsAcceptEmptyRegistryAndRejectExtraArguments()
    {
        await WithBulkDatabase(async source =>
        {
            var commands = new[] { "sync-all", "verify-all", "repair-all", "status-all" };
            foreach (var command in commands)
            {
                var result = await RunMarketCli(source, command);
                Assert.True(result.Exit == 0, result.Error);
                using var json = System.Text.Json.JsonDocument.Parse(result.Output);
                Assert.Equal(0, json.RootElement.GetProperty("Selected").GetInt32());
                Assert.Equal(0, json.RootElement.GetProperty("ExitCode").GetInt32());
                Assert.Equal(1, (await RunMarketCli(source, command, "BTCUSDT")).Exit);
            }
            var environment = new Dictionary<string, string?> { ["VERIFY_MINUTES"] = "1", ["Maintenance__VerifyMinutes"] = null };
            var configured = await RunMarketCli(source, ["verify-all"], environment);
            Assert.True(configured.Exit == 0, configured.Error);
            using var configuredJson = System.Text.Json.JsonDocument.Parse(configured.Output);
            var window = configuredJson.RootElement.GetProperty("Window");
            Assert.Equal(TimeSpan.FromMinutes(1), window.GetProperty("DailyEnd").GetDateTimeOffset() - window.GetProperty("DailyStart").GetDateTimeOffset());
            environment["VERIFY_MINUTES"] = "10081";
            Assert.Equal(1, (await RunMarketCli(source, ["verify-all"], environment)).Exit);
            environment["Maintenance__VerifyMinutes"] = "3";
            var preferred = await RunMarketCli(source, ["verify-all"], environment);
            Assert.True(preferred.Exit == 0, preferred.Error);
            using var preferredJson = System.Text.Json.JsonDocument.Parse(preferred.Output);
            var preferredWindow = preferredJson.RootElement.GetProperty("Window");
            Assert.Equal(TimeSpan.FromMinutes(3), preferredWindow.GetProperty("DailyEnd").GetDateTimeOffset() - preferredWindow.GetProperty("DailyStart").GetDateTimeOffset());
        });
    }

    [PostgresFact]
    public async Task MaintenanceOperationsRunForTwoSeriesAndRepairResidualMissingCandles()
    {
        await WithBulkDatabase(async source =>
        {
            await SeedMaintenanceSeriesAsync(source, "BTCUSDT");
            await SeedMaintenanceSeriesAsync(source, "ETHUSDT");
            await SeedMaintenanceSeriesAsync(source, "SOLUSDT", enabled: false);
            await using (var coverage = source.CreateCommand("""
                INSERT INTO market_coverage(provider_id,instrument,interval_seconds,listed_at,documented_until,evidence)
                SELECT provider_id,instrument,60,'2024-01-01Z','2025-01-01 00:01Z','Fixture' FROM market_data_series
                """)) await coverage.ExecuteNonQueryAsync();
            var clock = new WorkflowClock { Now = RegistryStart.AddDays(1).AddMinutes(3).AddSeconds(30) };
            var missing = RegistryStart.AddMinutes(5);
            var syncSource = new OnboardingRestSource(clock) { Missing = missing };
            var repairSource = new OnboardingRestSource(clock);
            var verify = new VerifyHistoricalData(new PostgresVerificationReader(source), clock);
            var status = new BuildMarketStatus(new PostgresVerificationReader(source), clock);
            var syncOptions = Options.Create(new RestSyncOptions { OverlapMinutes = 1, BootstrapStart = RegistryStart.AddDays(-1) });
            var sync = new TrackRestSynchronization(new(WriterLock(source), syncSource, clock, syncOptions,
                NullLogger<SynchronizeRestTail>.Instance), new PostgresSyncAttemptStore(source), clock, NullLogger<TrackRestSynchronization>.Instance);
            var executor = new ExecuteMarketMaintenance(sync, verify,
                new(WriterLock(source), repairSource, verify, clock, NullLogger<RepairHistoricalData>.Instance),
                status, NullLogger<ExecuteMarketMaintenance>.Instance);
            var runner = new RunMarketMaintenance(MaintenanceLock(source, clock), Options.Create(new MarketMaintenanceOptions()),
                clock, NullLogger<RunMarketMaintenance>.Instance);

            var synced = await runner.ExecuteAsync(MaintenanceOperation.Sync, executor, default);
            Assert.Equal(2, synced.ExitCode);
            Assert.Equal(2, synced.Unresolved);
            Assert.All(synced.Attempts, item =>
            {
                Assert.Equal(3, item.Execution.ChildExitCode);
                Assert.Equal(new MaintenanceScope(RegistryStart, synced.Window.CompletedCutoff), item.Execution.Scope);
                Assert.Equal(1, item.Execution.Summary!.Missing);
            });
            Assert.DoesNotContain(syncSource.Requests, request => request.Instrument == "SOLUSDT");
            clock.Now = clock.Now.AddSeconds(1);
            var repeated = await runner.ExecuteAsync(MaintenanceOperation.Sync, executor, default);
            Assert.Equal(0, repeated.ExitCode);
            Assert.Equal(2, repeated.NoWork);
            Assert.All(repeated.Attempts, item => Assert.Equal(2, item.Execution.ChildExitCode));

            var verified = await runner.ExecuteAsync(MaintenanceOperation.Verify, executor, default);
            Assert.Equal(2, verified.ExitCode);
            Assert.All(verified.Attempts, item =>
            {
                Assert.Equal(1, item.Execution.Summary!.Missing);
                Assert.Equal(new MaintenanceScope(RegistryStart, RegistryStart.AddDays(1)), item.Execution.Scope);
            });
            var repaired = await runner.ExecuteAsync(MaintenanceOperation.Repair, executor, default);
            Assert.Equal(0, repaired.ExitCode);
            Assert.Equal(2, repaired.Succeeded);
            Assert.All(repaired.Attempts, item =>
            {
                Assert.Equal(1, item.Execution.Summary!.Inserted);
                Assert.Equal(0, item.Execution.Summary.Missing);
                Assert.Equal(0, item.Execution.Summary.Replaced);
            });
            Assert.Equal(2, repairSource.Requests.Count);
            Assert.All(repairSource.Requests, request =>
            {
                Assert.Equal(missing, request.Start);
                Assert.Equal(missing.AddMinutes(1), request.End);
            });

            var reported = await runner.ExecuteAsync(MaintenanceOperation.Status, executor, default);
            // Verification covers the registered baseline instead of the earlier listing date.
            Assert.Equal(0, reported.ExitCode);
            Assert.All(reported.Attempts, item =>
            {
                Assert.Equal(1443, item.Execution.Summary!.Actual);
                Assert.Equal(0, item.Execution.Summary.Missing);
                Assert.Equal(new MaintenanceScope(RegistryStart, reported.Window.CompletedCutoff), item.Execution.Scope);
            });
            var cached = await runner.ExecuteAsync(MaintenanceOperation.Status, executor, default);
            Assert.All(cached.Attempts, item => Assert.True(item.Execution.Summary!.ReusedMonths > 0));
            Assert.Equal(8L, await Scalar(source, "SELECT count(*) FROM market_series_maintenance"));
        });
    }

    [PostgresFact]
    public async Task MaintenanceRepairSplitsLongGapsAndReportsUnavailableIntervals()
    {
        await WithBulkDatabase(async source =>
        {
            await SeedMaintenanceSeriesAsync(source, "BTCUSDT");
            await using (var coverage = source.CreateCommand("""
                INSERT INTO market_coverage(provider_id,instrument,interval_seconds,listed_at,documented_until,evidence)
                SELECT provider_id,instrument,60,'2025-01-01Z','2025-01-02Z','Fixture' FROM market_data_series
                """)) await coverage.ExecuteNonQueryAsync();
            var clock = new WorkflowClock { Now = RegistryStart.AddDays(1) };
            var rest = new OnboardingRestSource(clock) { Missing = RegistryStart.AddMinutes(1200) };
            var verify = new VerifyHistoricalData(new PostgresVerificationReader(source), clock);
            var executor = new ExecuteMarketMaintenance(TrackedSync(source, rest, clock), verify,
                new(WriterLock(source), rest, verify, clock, NullLogger<RepairHistoricalData>.Instance),
                new(new PostgresVerificationReader(source), clock), NullLogger<ExecuteMarketMaintenance>.Instance);
            var runner = new RunMarketMaintenance(MaintenanceLock(source, clock), Options.Create(new MarketMaintenanceOptions()),
                clock, NullLogger<RunMarketMaintenance>.Instance);
            var result = await runner.ExecuteAsync(MaintenanceOperation.Repair, executor, default);
            Assert.Equal(2, result.ExitCode);
            Assert.Equal(new[] { 1000d, 440d }, rest.Requests.Select(request => (request.End - request.Start).TotalMinutes));
            var summary = Assert.Single(result.Attempts).Execution.Summary!;
            Assert.Equal(1439, summary.Inserted);
            Assert.Equal(1, summary.Unavailable);
            Assert.Equal(1, summary.Missing);
        });
    }

    [PostgresFact]
    public async Task MaintenanceRepairSkipsTruncatedFindingsAndUnknownCoverage()
    {
        await WithBulkDatabase(async source =>
        {
            await SeedMaintenanceSeriesAsync(source, "BTCUSDT");
            await SeedMaintenanceSeriesAsync(source, "ETHUSDT");
            await using (var coverage = source.CreateCommand("""
                INSERT INTO market_coverage(provider_id,instrument,interval_seconds,listed_at,documented_until,evidence)
                SELECT provider_id,instrument,60,'2025-01-01Z','2025-01-03Z','Fixture' FROM market_data_series WHERE instrument='BTCUSDT'
                """)) await coverage.ExecuteNonQueryAsync();
            var market = new ImportRequest("BTCUSDT", 60, RegistryStart, RegistryStart.AddDays(2), MarketProviders.BinanceSpot);
            var store = new PostgresCandleStore(source);
            var candles = Enumerable.Range(0, 1440).Select(index => new Domain.Candle(RegistryStart.AddMinutes(2 * index), 1, 2, 1, 1.5m, 0)).ToArray();
            await store.SavePageAsync(market, Guid.NewGuid(), market.Start, market.End, candles, 1440, default);
            var clock = new WorkflowClock { Now = RegistryStart.AddDays(2) };
            var rest = new OnboardingRestSource(clock);
            var verify = new VerifyHistoricalData(new PostgresVerificationReader(source), clock);
            var executor = new ExecuteMarketMaintenance(TrackedSync(source, rest, clock), verify,
                new(WriterLock(source), rest, verify, clock, NullLogger<RepairHistoricalData>.Instance),
                new(new PostgresVerificationReader(source), clock), NullLogger<ExecuteMarketMaintenance>.Instance);
            var runner = new RunMarketMaintenance(MaintenanceLock(source, clock), Options.Create(new MarketMaintenanceOptions { VerifyMinutes = 2880 }),
                clock, NullLogger<RunMarketMaintenance>.Instance);
            var result = await runner.ExecuteAsync(MaintenanceOperation.Repair, executor, default);
            Assert.Equal(2, result.ExitCode);
            Assert.Equal(2, result.Unresolved);
            Assert.Empty(rest.Requests);
            Assert.Equal(1440, result.Attempts.Single(item => item.Identity.Instrument == "BTCUSDT").Execution.Summary!.Missing);
            Assert.Equal(2880, result.Attempts.Single(item => item.Identity.Instrument == "ETHUSDT").Execution.Summary!.UnknownIntervals);
        });
    }

    [PostgresFact]
    public async Task MaintenanceSyncKeepsCapturedCutoffAndCannotBootstrapAfterProgressDisappears()
    {
        await WithBulkDatabase(async source =>
        {
            await SeedMaintenanceSeriesAsync(source, "BTCUSDT");
            await SeedMaintenanceSeriesAsync(source, "ETHUSDT");
            var clock = new WorkflowClock { Now = RegistryStart.AddMinutes(4) };
            var rest = new AdvancingMaintenanceRestSource(clock);
            var verify = new VerifyHistoricalData(new PostgresVerificationReader(source), clock);
            var sync = new TrackRestSynchronization(new(WriterLock(source), rest, clock,
                Options.Create(new RestSyncOptions { BootstrapStart = RegistryStart.AddDays(-1), OverlapMinutes = 0 }),
                NullLogger<SynchronizeRestTail>.Instance), new PostgresSyncAttemptStore(source), clock, NullLogger<TrackRestSynchronization>.Instance);
            var executor = new ExecuteMarketMaintenance(sync, verify,
                new(WriterLock(source), rest, verify, clock, NullLogger<RepairHistoricalData>.Instance),
                new(new PostgresVerificationReader(source), clock), NullLogger<ExecuteMarketMaintenance>.Instance);
            var operationLock = MaintenanceLock(source, clock);
            var runner = new RunMarketMaintenance(operationLock, Options.Create(new MarketMaintenanceOptions()), clock,
                NullLogger<RunMarketMaintenance>.Instance);
            var result = await runner.ExecuteAsync(MaintenanceOperation.Sync, executor, default);
            Assert.Equal(0, result.ExitCode);
            Assert.Equal(2, rest.Requests.Count);
            Assert.All(rest.Requests, request => Assert.Equal(RegistryStart.AddMinutes(4), request.End));
            Assert.True(clock.Now > result.Window.CompletedCutoff);

            await using var lease = Assert.IsAssignableFrom<IMarketMaintenanceLease>(
                await operationLock.TryAcquireAsync(MaintenanceOperation.Sync, default));
            var claim = Assert.IsType<MaintenanceClaim>(await lease.Store.TryClaimAsync(new("BTCUSDT"), Guid.NewGuid(), clock.Now, default));
            await using (var delete = source.CreateCommand("DELETE FROM sync_progress WHERE instrument='BTCUSDT'"))
                await delete.ExecuteNonQueryAsync();
            await Assert.ThrowsAsync<SyncBootstrapRequiredException>(() => executor.ExecuteAsync(
                new(Guid.NewGuid(), MaintenanceOperation.Sync, claim, MaintenanceRunWindow.Capture(clock.Now, 1440), null), default));
            Assert.Equal(2, rest.Requests.Count);
            Assert.Equal(0L, await Scalar(source, "SELECT count(*) FROM sync_progress WHERE instrument='BTCUSDT'"));
        });
    }

    private sealed class AdvancingMaintenanceRestSource(WorkflowClock clock) : IRestCandleSource
    {
        private readonly OnboardingRestSource inner = new(clock);
        public IReadOnlyList<ImportRequest> Requests => inner.Requests;

        public async Task<RestCandlePage> FetchAsync(ImportRequest page, CancellationToken cancellationToken)
        {
            var response = await inner.FetchAsync(page, cancellationToken);
            clock.Now = clock.Now.AddMinutes(2);
            return response;
        }
    }
}
