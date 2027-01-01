using CandleForge.Application.Configuration;
using CandleForge.Application.Contracts;
using CandleForge.Application.Exceptions;
using CandleForge.Application.Ports;
using CandleForge.Application.UseCases;
using CandleForge.Infrastructure.Adapters.PostgreSql;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Xunit;

namespace CandleForge.Tests;

public sealed partial class PostgresTests
{
    [PostgresFact]
    public async Task MaintenanceStoreSelectsFairlyRechecksFlagsAndRejectsStaleCompletion()
    {
        await WithBulkDatabase(async source =>
        {
            await SeedMaintenanceSeriesAsync(source, "BTCUSDT");
            await SeedMaintenanceSeriesAsync(source, "ETHUSDT");
            await SeedMaintenanceSeriesAsync(source, "SOLUSDT", new(Sync: false));
            await SeedMaintenanceSeriesAsync(source, "LTCUSDT", enabled: false);
            var clock = new WorkflowClock { Now = RegistryStart.AddDays(1) };
            var operationLock = MaintenanceLock(source, clock);
            var btc = new MarketSeriesIdentity("BTCUSDT");
            var eth = new MarketSeriesIdentity("ETHUSDT");
            var firstTime = clock.Now;
            MaintenanceClaim first;
            await using (var lease = Assert.IsAssignableFrom<IMarketMaintenanceLease>(await operationLock.TryAcquireAsync(MaintenanceOperation.Sync, default)))
            {
                Assert.Equal(new[] { btc, eth }, await lease.Store.SelectEligibleAsync(default));
                first = Assert.IsType<MaintenanceClaim>(await lease.Store.TryClaimAsync(btc, Guid.NewGuid(), clock.Now, default));
                Assert.NotNull(first.SyncProgress);
                var scope = new MaintenanceScope(RegistryStart, RegistryStart.AddMinutes(1));
                var result = new MaintenanceExecutionResult(MaintenanceOutcome.Succeeded, 0, scope, new() { Actual = 7 });
                await lease.Store.CompleteAsync(first, result, clock.Now, default);
                await Assert.ThrowsAsync<MaintenanceAttemptConcurrencyException>(() => lease.Store.CompleteAsync(first, result, clock.Now, default));
                Assert.Equal(new[] { eth, btc }, await lease.Store.SelectEligibleAsync(default));
                // The scoped EF context may be disposed repeatedly but the owning operation session remains locked.
                Assert.Null(await operationLock.TryAcquireAsync(MaintenanceOperation.Sync, default));
                await using var verifyLease = Assert.IsAssignableFrom<IMarketMaintenanceLease>(await operationLock.TryAcquireAsync(MaintenanceOperation.Verify, default));
                Assert.Equal(new[] { btc, eth, new MarketSeriesIdentity("SOLUSDT") }, await verifyLease.Store.SelectEligibleAsync(default));
            }
            clock.Now = clock.Now.AddMinutes(1);
            MaintenanceClaim abandoned;
            await using (var lease = Assert.IsAssignableFrom<IMarketMaintenanceLease>(await operationLock.TryAcquireAsync(MaintenanceOperation.Sync, default)))
            {
                abandoned = Assert.IsType<MaintenanceClaim>(await lease.Store.TryClaimAsync(btc, Guid.NewGuid(), clock.Now, default));
                Assert.Equal("Running", await Scalar(source, "SELECT outcome FROM market_series_maintenance WHERE instrument='BTCUSDT'"));
            }
            clock.Now = clock.Now.AddMinutes(1);
            await using (var recovered = Assert.IsAssignableFrom<IMarketMaintenanceLease>(await operationLock.TryAcquireAsync(MaintenanceOperation.Sync, default)))
            {
                Assert.Equal(1, await recovered.Store.RecoverInterruptedAsync(clock.Now, default));
                Assert.Equal(0, await recovered.Store.RecoverInterruptedAsync(clock.Now, default));
                Assert.Equal("Interrupted", await Scalar(source, "SELECT outcome FROM market_series_maintenance WHERE instrument='BTCUSDT'"));
                Assert.Equal(firstTime.UtcDateTime, await Scalar(source, "SELECT last_successful_at FROM market_series_maintenance WHERE instrument='BTCUSDT'"));
                Assert.Equal(new[] { eth, btc }, await recovered.Store.SelectEligibleAsync(default));
                // Disable after selection to exercise the transactional recheck before claim.
                await using (var services = RegistryServices(source))
                await using (var scope = services.CreateAsyncScope())
                {
                    var registry = scope.ServiceProvider.GetRequiredService<IMarketSeriesRegistry>();
                    var series = Assert.IsType<MarketDataSeries>(await registry.FindAsync(eth, default));
                    await registry.UpdateAsync(series with { Enabled = false }, default);
                }
                Assert.Null(await recovered.Store.TryClaimAsync(eth, Guid.NewGuid(), clock.Now, default));
                var current = Assert.IsType<MaintenanceClaim>(await recovered.Store.TryClaimAsync(btc, Guid.NewGuid(), clock.Now, default));
                await Assert.ThrowsAsync<MaintenanceAttemptConcurrencyException>(() => recovered.Store.CompleteAsync(abandoned,
                    new(MaintenanceOutcome.Succeeded, 0), clock.Now, default));
                await recovered.Store.CompleteAsync(current, new(MaintenanceOutcome.Unresolved, 3, Summary: new() { Missing = 2 }), clock.Now, default);
                Assert.Equal("Unresolved", await Scalar(source, "SELECT outcome FROM market_series_maintenance WHERE instrument='BTCUSDT'"));
                Assert.Equal("2", await Scalar(source, "SELECT result_summary->>'Missing' FROM market_series_maintenance WHERE instrument='BTCUSDT'"));
                Assert.Equal(firstTime.UtcDateTime, await Scalar(source, "SELECT last_successful_at FROM market_series_maintenance WHERE instrument='BTCUSDT'"));
                Assert.Equal(1L, await Scalar(source, "SELECT count(*) FROM market_series_maintenance"));
            }
        });
    }

    [PostgresFact]
    public async Task MaintenanceSchedulerPersistsFailureAndProgressWithNoMetadataTransactionDuringChildWork()
    {
        await WithBulkDatabase(async source =>
        {
            await SeedMaintenanceSeriesAsync(source, "BTCUSDT");
            await SeedMaintenanceSeriesAsync(source, "ETHUSDT");
            await SeedMaintenanceSeriesAsync(source, "SOLUSDT", initialize: false);
            var clock = new WorkflowClock { Now = RegistryStart.AddDays(1) };
            var visited = new List<string>();
            var executor = new DelegateMaintenanceExecutor(async (work, token) =>
            {
                var identity = work.Claim.Series.Identity;
                visited.Add(identity.Instrument);
                Assert.Equal(0L, await Scalar(source, """
                    SELECT count(*) FROM pg_stat_activity WHERE application_name=current_setting('application_name')
                        AND pid<>pg_backend_pid() AND xact_start IS NOT NULL
                    """));
                Assert.Equal(1L, await Scalar(source, "SELECT count(*) FROM market_series_maintenance WHERE outcome='Running'"));
                // Existing series writer domains remain independent of the operation lease.
                var market = new ImportRequest(identity.Instrument, identity.IntervalSeconds, RegistryStart, RegistryStart.AddMinutes(1), identity.Provider);
                await using var writer = await WriterLock(source).AcquireAsync(market, token);
                if (identity.Instrument == "BTCUSDT") throw new IOException("Simulated provider failure");
                return new(MaintenanceOutcome.Succeeded, 0, new(RegistryStart, RegistryStart.AddMinutes(1)), new() { Actual = 1 });
            });
            var runner = new RunMarketMaintenance(MaintenanceLock(source, clock), Options.Create(new MarketMaintenanceOptions()), clock,
                NullLogger<RunMarketMaintenance>.Instance);
            var result = await runner.ExecuteAsync(MaintenanceOperation.Sync, executor, default);
            Assert.Equal(1, result.ExitCode);
            Assert.Equal(3, result.Attempted);
            Assert.Equal(2, result.Failed);
            Assert.Equal(1, result.Succeeded);
            Assert.Equal(new[] { "BTCUSDT", "ETHUSDT" }, visited);
            Assert.Equal("IOException", await Scalar(source, "SELECT error_code FROM market_series_maintenance WHERE instrument='BTCUSDT'"));
            Assert.Equal("MissingSyncProgress", await Scalar(source, "SELECT error_code FROM market_series_maintenance WHERE instrument='SOLUSDT'"));
            Assert.Equal("1", await Scalar(source, "SELECT result_summary->>'Actual' FROM market_series_maintenance WHERE instrument='ETHUSDT'"));
            Assert.Equal(clock.Now.UtcDateTime, await Scalar(source, "SELECT last_successful_at FROM market_series_maintenance WHERE instrument='ETHUSDT'"));
            Assert.Equal(0L, await Scalar(source, "SELECT count(*) FROM market_series_maintenance WHERE outcome='Running'"));
        });
    }

    [PostgresFact]
    public async Task MaintenanceDifferentOperationsCanExecuteConcurrentlyWithIndependentMetadataSessions()
    {
        await WithBulkDatabase(async source =>
        {
            await SeedMaintenanceSeriesAsync(source, "BTCUSDT");
            var clock = new WorkflowClock { Now = RegistryStart.AddDays(1) };
            var runner = new RunMarketMaintenance(MaintenanceLock(source, clock), Options.Create(new MarketMaintenanceOptions()), clock,
                NullLogger<RunMarketMaintenance>.Instance);
            var syncStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var verifyStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var executor = new DelegateMaintenanceExecutor(async (work, token) =>
            {
                (work.Operation == MaintenanceOperation.Sync ? syncStarted : verifyStarted).TrySetResult();
                await release.Task.WaitAsync(token);
                return new(MaintenanceOutcome.Succeeded, 0);
            });
            var sync = runner.ExecuteAsync(MaintenanceOperation.Sync, executor, default);
            var verify = runner.ExecuteAsync(MaintenanceOperation.Verify, executor, default);
            try
            {
                await Task.WhenAll(syncStarted.Task, verifyStarted.Task).WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Equal(2L, await Scalar(source, "SELECT count(*) FROM market_series_maintenance WHERE outcome='Running'"));
                Assert.Equal(0L, await Scalar(source, """
                    SELECT count(*) FROM pg_stat_activity WHERE application_name=current_setting('application_name')
                        AND pid<>pg_backend_pid() AND xact_start IS NOT NULL
                    """));
            }
            finally { release.TrySetResult(); }
            var results = await Task.WhenAll(sync, verify);
            Assert.All(results, result => Assert.Equal(0, result.ExitCode));
            Assert.Equal(2L, await Scalar(source, "SELECT count(*) FROM market_series_maintenance WHERE outcome='Succeeded'"));
        });
    }

    [PostgresFact]
    public async Task MaintenanceOperationLeaseIsExclusiveAcrossProcessesAndRecoversKilledWorker()
    {
        await WithBulkDatabase(async source =>
        {
            await SeedMaintenanceSeriesAsync(source, "BTCUSDT");
            var operationLock = MaintenanceLock(source, TimeProvider.System);
            using var worker = await StartLockWorker(source, "hold-maintenance-lock");
            try
            {
                Assert.Equal("Running", await Scalar(source, "SELECT outcome FROM market_series_maintenance"));
                Assert.Null(await operationLock.TryAcquireAsync(MaintenanceOperation.Sync, default));
                await using (var other = Assert.IsAssignableFrom<IMarketMaintenanceLease>(await operationLock.TryAcquireAsync(MaintenanceOperation.Verify, default)))
                    Assert.Equal(0, await other.Store.RecoverInterruptedAsync(DateTimeOffset.UtcNow, default));
                Assert.Equal("Running", await Scalar(source, "SELECT outcome FROM market_series_maintenance"));
            }
            finally
            {
                if (!worker.HasExited) { worker.Kill(entireProcessTree: true); await worker.WaitForExitAsync(); }
            }
            await using var replacement = Assert.IsAssignableFrom<IMarketMaintenanceLease>(await operationLock.TryAcquireAsync(MaintenanceOperation.Sync, default));
            Assert.Equal(1, await replacement.Store.RecoverInterruptedAsync(DateTimeOffset.UtcNow, default));
            Assert.Equal("Interrupted", await Scalar(source, "SELECT outcome FROM market_series_maintenance"));
            Assert.Equal("Interrupted", await Scalar(source, "SELECT error_code FROM market_series_maintenance"));
        });
    }

    [PostgresFact]
    public async Task MaintenanceHeartbeatDetectsTerminatedSessionAndCannotWriteAfterOwnershipLoss()
    {
        await WithBulkDatabase(async source =>
        {
            await SeedMaintenanceSeriesAsync(source, "BTCUSDT");
            var operationLock = MaintenanceLock(source, TimeProvider.System);
            await using var old = Assert.IsAssignableFrom<IMarketMaintenanceLease>(await operationLock.TryAcquireAsync(MaintenanceOperation.Sync, default));
            var claim = Assert.IsType<MaintenanceClaim>(await old.Store.TryClaimAsync(new("BTCUSDT"), Guid.NewGuid(), DateTimeOffset.UtcNow, default));
            Assert.True((bool)(await Scalar(source, """
                SELECT pg_terminate_backend(pid) FROM pg_stat_activity
                WHERE application_name=current_setting('application_name') AND pid<>pg_backend_pid()
                    AND pid IN (SELECT pid FROM pg_locks WHERE locktype='advisory' AND granted) LIMIT 1
                """))!);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.Delay(Timeout.InfiniteTimeSpan, old.OwnershipLost).WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.True(old.OwnershipLost.IsCancellationRequested);
            await using var replacement = Assert.IsAssignableFrom<IMarketMaintenanceLease>(await operationLock.TryAcquireAsync(MaintenanceOperation.Sync, default));
            Assert.Equal(1, await replacement.Store.RecoverInterruptedAsync(DateTimeOffset.UtcNow, default));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => old.Store.CompleteAsync(claim, new(MaintenanceOutcome.Succeeded, 0), DateTimeOffset.UtcNow, default));
            Assert.Equal("Interrupted", await Scalar(source, "SELECT outcome FROM market_series_maintenance"));
        });
    }

    private static PostgresMarketMaintenanceLock MaintenanceLock(NpgsqlDataSource source, TimeProvider clock) =>
        new(source, clock, Options.Create(new MarketMaintenanceOptions
        {
            OperationLockTimeout = TimeSpan.FromMilliseconds(500),
            OperationLockPollInterval = TimeSpan.FromMilliseconds(20),
            HeartbeatInterval = TimeSpan.FromMilliseconds(100),
            CleanupTimeout = TimeSpan.FromSeconds(2)
        }), NullLogger<PostgresMarketMaintenanceLock>.Instance);

    private static async Task SeedMaintenanceSeriesAsync(NpgsqlDataSource source, string instrument,
        MarketSeriesOperations? operations = null, bool enabled = true, bool initialize = true)
    {
        await using var services = RegistryServices(source);
        await using var scope = services.CreateAsyncScope();
        var registry = scope.ServiceProvider.GetRequiredService<IMarketSeriesRegistry>();
        var series = await registry.RegisterAsync(new(instrument), RegistryStart, default);
        await registry.UpdateAsync(series with
        {
            Enabled = enabled,
            Readiness = new(RegistryStart.AddMinutes(2), RegistryStart.AddMinutes(1), 0, 0, null),
            Operations = operations ?? new()
        }, default);
        if (!initialize) return;
        await using var command = source.CreateCommand("""
            INSERT INTO sync_progress(provider_id,instrument,interval_seconds,start_time,cursor_time,revision,updated_at)
            SELECT id,$1,60,$2,$3,1,clock_timestamp() FROM providers WHERE code='binance-spot'
            """);
        command.Parameters.AddWithValue(instrument);
        command.Parameters.AddWithValue(RegistryStart);
        command.Parameters.AddWithValue(RegistryStart.AddMinutes(1));
        await command.ExecuteNonQueryAsync();
    }
}
