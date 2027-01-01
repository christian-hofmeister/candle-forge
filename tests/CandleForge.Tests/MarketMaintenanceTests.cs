using CandleForge.Application.Configuration;
using CandleForge.Application.Contracts;
using CandleForge.Application.Exceptions;
using CandleForge.Application.Ports;
using CandleForge.Application.UseCases;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace CandleForge.Tests;

public sealed class MarketMaintenanceTests
{
    private static readonly DateTimeOffset Baseline = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void MaintenanceOptionsAndCommonWindowAreBoundedAndUtcAligned()
    {
        var defaults = new MarketMaintenanceOptions();
        Assert.True(defaults.IsValid());
        Assert.Equal(TimeSpan.FromMinutes(4), defaults.Sync.Job);
        Assert.Equal(TimeSpan.FromMinutes(1), defaults.Sync.PerSeries);
        defaults.Sync.PerSeries = TimeSpan.FromMinutes(5);
        Assert.False(defaults.IsValid());
        defaults.Sync.PerSeries = TimeSpan.FromMinutes(1);
        defaults.Verify.Job = TimeSpan.FromMinutes(15);
        Assert.False(defaults.IsValid());
        defaults.Verify.Job = TimeSpan.FromMinutes(12);
        defaults.VerifyMinutes = 10081;
        Assert.False(defaults.IsValid());
        var window = MaintenanceRunWindow.Capture(new DateTimeOffset(2027, 1, 1, 0, 3, 42, TimeSpan.Zero), 1440);
        Assert.Equal(new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero), window.DailyStart);
        Assert.Equal(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero), window.DailyEnd);
        Assert.Equal(window.DailyEnd.AddMinutes(3), window.CompletedCutoff);
        var laterStart = window.DailyStart.AddHours(12);
        Assert.Equal(new MaintenanceScope(laterStart, window.DailyEnd), window.ScopeFor(MaintenanceOperation.Verify, laterStart));
        Assert.Equal(new MaintenanceScope(laterStart, window.CompletedCutoff), window.ScopeFor(MaintenanceOperation.Status, laterStart));
        Assert.Null(window.ScopeFor(MaintenanceOperation.Repair, window.DailyEnd));
        Assert.Null(window.ScopeFor(MaintenanceOperation.Sync, Baseline));
    }

    [Fact]
    public async Task SchedulerIsolatesFailuresAndPreservesDifferentChildExitMeanings()
    {
        var store = new MemoryStore("AAAUSDT", "BBBUSDT", "CCCUSDT", "DDDUSDT", "EEEUSDT", "FFFUSDT", "GGGUSDT");
        store.Uninitialized.Add("FFFUSDT");
        store.DisabledAtClaim.Add("GGGUSDT");
        var visited = new List<string>();
        var executor = new DelegateMaintenanceExecutor((work, _) =>
        {
            var symbol = work.Claim.Series.Identity.Instrument;
            visited.Add(symbol);
            return symbol switch
            {
                "AAAUSDT" => throw new IOException("Do not log this provider diagnostic"),
                "BBBUSDT" => throw new WriterLockTimeoutException("Busy"),
                "CCCUSDT" => Task.FromResult(new MaintenanceExecutionResult(MaintenanceOutcome.Unresolved, 3,
                    Summary: new() { Missing = 1 })),
                "DDDUSDT" => Task.FromResult(new MaintenanceExecutionResult(MaintenanceOutcome.NoWork, 2)),
                _ => Task.FromResult(new MaintenanceExecutionResult(MaintenanceOutcome.Succeeded, 0))
            };
        });
        var result = await Runner(new MemoryLock(store)).ExecuteAsync(MaintenanceOperation.Sync, executor, default);
        Assert.Equal(1, result.ExitCode);
        Assert.Equal(7, result.Selected);
        Assert.Equal(6, result.Attempted);
        Assert.Equal(1, result.Skipped);
        Assert.Equal(2, result.Failed);
        Assert.Equal(1, result.Busy);
        Assert.Equal(1, result.Unresolved);
        Assert.Equal(1, result.NoWork);
        Assert.Equal(1, result.Succeeded);
        Assert.Equal(0, result.IncompleteAttempts);
        Assert.Equal(new[] { "AAAUSDT", "BBBUSDT", "CCCUSDT", "DDDUSDT", "EEEUSDT" }, visited);
        Assert.Equal("IOException", result.Attempts[0].Execution.ErrorCode);
        Assert.Equal(4, result.Attempts[1].Execution.ChildExitCode);
        Assert.Equal("MissingSyncProgress", result.Attempts[^1].Execution.ErrorCode);
        Assert.Equal(6, store.Completed.Count);
    }

    [Fact]
    public async Task SchedulerTreatsNoWorkAsSuccessAndBusyOperationAsDistinctResult()
    {
        var store = new MemoryStore("BTCUSDT");
        var executor = new DelegateMaintenanceExecutor((_, _) => Task.FromResult(new MaintenanceExecutionResult(MaintenanceOutcome.NoWork, 2)));
        var result = await Runner(new MemoryLock(store)).ExecuteAsync(MaintenanceOperation.Sync, executor, default);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(1, result.NoWork);
        var busy = await Runner(new MemoryLock(store) { Busy = true }).ExecuteAsync(MaintenanceOperation.Sync, executor, default);
        Assert.Equal(4, busy.ExitCode);
        Assert.True(busy.OperationBusy);
        Assert.Equal(0, busy.Attempted);
        var empty = await Runner(new MemoryLock(new MemoryStore())).ExecuteAsync(MaintenanceOperation.Verify, executor, default);
        Assert.Equal(0, empty.ExitCode);
        Assert.Equal(0, empty.Selected);
    }

    [Fact]
    public async Task PerSeriesDeadlineDefersSlowSeriesAndContinuesNext()
    {
        var store = new MemoryStore("AAAUSDT", "BBBUSDT");
        var settings = new MarketMaintenanceOptions { Sync = new() { Job = TimeSpan.FromSeconds(5), PerSeries = TimeSpan.FromMilliseconds(150) } };
        var executor = new DelegateMaintenanceExecutor(async (work, token) =>
        {
            if (work.Claim.Series.Identity.Instrument == "AAAUSDT") await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return new(MaintenanceOutcome.Succeeded, 0);
        });
        var result = await Runner(new MemoryLock(store), settings).ExecuteAsync(MaintenanceOperation.Sync, executor, default);
        Assert.Equal(2, result.ExitCode);
        Assert.Equal(2, result.Attempted);
        Assert.Equal(1, result.Deferred);
        Assert.Equal(1, result.Succeeded);
        Assert.False(result.BudgetExpired);
        Assert.Equal("SeriesBudgetExpired", store.Completed[0].Execution.ErrorCode);
    }

    [Fact]
    public async Task GlobalDeadlineLeavesUnstartedSeriesUntouchedForNextFairInvocation()
    {
        var store = new MemoryStore("AAAUSDT", "BBBUSDT", "CCCUSDT");
        var settings = new MarketMaintenanceOptions { Sync = new() { Job = TimeSpan.FromSeconds(1), PerSeries = TimeSpan.FromSeconds(1) } };
        var blocked = new DelegateMaintenanceExecutor(async (_, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return new(MaintenanceOutcome.Succeeded);
        });
        var first = await Runner(new MemoryLock(store), settings).ExecuteAsync(MaintenanceOperation.Sync, blocked, default);
        Assert.Equal(2, first.ExitCode);
        Assert.True(first.BudgetExpired);
        Assert.Equal(1, first.Attempted);
        Assert.Equal(2, first.DeferredBeforeDispatch);
        Assert.Single(store.Claims);
        var order = new List<string>();
        var clean = new DelegateMaintenanceExecutor((work, _) =>
        {
            order.Add(work.Claim.Series.Identity.Instrument);
            return Task.FromResult(new MaintenanceExecutionResult(MaintenanceOutcome.Succeeded));
        });
        var next = await Runner(new MemoryLock(store)).ExecuteAsync(MaintenanceOperation.Sync, clean, default);
        Assert.Equal(0, next.ExitCode);
        Assert.Equal(new[] { "BBBUSDT", "CCCUSDT", "AAAUSDT" }, order);
        Assert.Equal(3, next.Attempted);
    }

    [Fact]
    public async Task CallerCancellationFinalizesActiveClaimWithoutDispatchingAnother()
    {
        var store = new MemoryStore("AAAUSDT", "BBBUSDT");
        using var caller = new CancellationTokenSource();
        var executor = new DelegateMaintenanceExecutor((_, token) =>
        {
            caller.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.FromResult(new MaintenanceExecutionResult(MaintenanceOutcome.Succeeded));
        });
        var result = await Runner(new MemoryLock(store)).ExecuteAsync(MaintenanceOperation.Sync, executor, caller.Token);
        Assert.Equal(130, result.ExitCode);
        Assert.True(result.Cancelled);
        Assert.Equal(1, result.Attempted);
        Assert.Equal(1, result.DeferredBeforeDispatch);
        Assert.Equal(MaintenanceOutcome.Cancelled, Assert.Single(store.Completed).Execution.Outcome);
    }

    [Fact]
    public async Task LostLeaseOrMetadataFailureStopsDispatchAndDoesNotInventCompletion()
    {
        var store = new MemoryStore("AAAUSDT", "BBBUSDT");
        var operationLock = new MemoryLock(store);
        var lost = new DelegateMaintenanceExecutor((_, token) =>
        {
            operationLock.LastLease!.Lose();
            token.ThrowIfCancellationRequested();
            return Task.FromResult(new MaintenanceExecutionResult(MaintenanceOutcome.Succeeded));
        });
        var result = await Runner(operationLock).ExecuteAsync(MaintenanceOperation.Sync, lost, default);
        Assert.Equal(1, result.ExitCode);
        Assert.Equal("MaintenanceLeaseLost", result.GlobalErrorCode);
        Assert.Equal(1, result.Attempted);
        Assert.Equal(1, result.IncompleteAttempts);
        Assert.Empty(store.Completed);
        Assert.Single(store.Claims);
        var failing = new MemoryStore("AAAUSDT", "BBBUSDT") { FailCompletion = true };
        var clean = new DelegateMaintenanceExecutor((_, _) => Task.FromResult(new MaintenanceExecutionResult(MaintenanceOutcome.Succeeded)));
        var failure = await Runner(new MemoryLock(failing)).ExecuteAsync(MaintenanceOperation.Sync, clean, default);
        Assert.Equal(1, failure.ExitCode);
        Assert.Equal("IOException", failure.GlobalErrorCode);
        Assert.Equal(1, failure.Attempted);
        Assert.Equal(1, failure.IncompleteAttempts);
        Assert.Single(failing.Claims);
        Assert.Empty(failing.Completed);
    }

    private static RunMarketMaintenance Runner(MemoryLock operationLock, MarketMaintenanceOptions? settings = null) =>
        new(operationLock, Options.Create(settings ?? new()), TimeProvider.System, NullLogger<RunMarketMaintenance>.Instance);

    private sealed class MemoryLock(MemoryStore store) : IMarketMaintenanceOperationLock
    {
        public bool Busy { get; init; }
        public MemoryLease? LastLease { get; private set; }
        public Task<IMarketMaintenanceLease?> TryAcquireAsync(MaintenanceOperation operation, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastLease = Busy ? null : new(store);
            return Task.FromResult<IMarketMaintenanceLease?>(LastLease);
        }
    }

    private sealed class MemoryLease(MemoryStore store) : IMarketMaintenanceLease
    {
        private readonly CancellationTokenSource lost = new();
        public IMarketMaintenanceStore Store => store;
        public CancellationToken OwnershipLost => lost.Token;
        public void Lose() => lost.Cancel();
        public ValueTask DisposeAsync() { lost.Dispose(); return ValueTask.CompletedTask; }
    }

    private sealed class MemoryStore(params string[] symbols) : IMarketMaintenanceStore
    {
        public List<MaintenanceClaim> Claims { get; } = [];
        public List<MaintenanceAttemptResult> Completed { get; } = [];
        public HashSet<string> Uninitialized { get; } = [];
        public HashSet<string> DisabledAtClaim { get; } = [];
        public bool FailCompletion { get; init; }
        private readonly Dictionary<string, DateTimeOffset> lastAttempt = [];

        public Task<int> RecoverInterruptedAsync(DateTimeOffset now, CancellationToken cancellationToken) => Task.FromResult(0);
        public Task<IReadOnlyList<MarketSeriesIdentity>> SelectEligibleAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<MarketSeriesIdentity>>(symbols.OrderBy(symbol => lastAttempt.ContainsKey(symbol))
                .ThenBy(symbol => lastAttempt.GetValueOrDefault(symbol)).ThenBy(symbol => symbol)
                .Select(symbol => new MarketSeriesIdentity(symbol)).ToArray());
        public Task<MaintenanceClaim?> TryClaimAsync(MarketSeriesIdentity identity, Guid attemptId, DateTimeOffset startedAt, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (DisabledAtClaim.Contains(identity.Instrument)) return Task.FromResult<MaintenanceClaim?>(null);
            var series = new MarketDataSeries(identity, Baseline, true, new(), new(Baseline.AddDays(1), Baseline.AddMinutes(1), 0, 0, null), 1, Baseline, Baseline);
            SyncProgress? sync = Uninitialized.Contains(identity.Instrument) ? null : new(Baseline, Baseline.AddMinutes(1), 1);
            var claim = new MaintenanceClaim(series, sync, attemptId, startedAt);
            lastAttempt[identity.Instrument] = startedAt;
            Claims.Add(claim);
            return Task.FromResult<MaintenanceClaim?>(claim);
        }
        public Task CompleteAsync(MaintenanceClaim claim, MaintenanceExecutionResult result, DateTimeOffset finishedAt, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (FailCompletion) throw new IOException("Persistence unavailable");
            Completed.Add(new(claim.Series.Identity, claim.AttemptId, claim.StartedAt, finishedAt, result));
            return Task.CompletedTask;
        }
    }
}

internal sealed class DelegateMaintenanceExecutor(Func<MaintenanceWork, CancellationToken, Task<MaintenanceExecutionResult>> execute) : IMarketMaintenanceExecutor
{
    public Task<MaintenanceExecutionResult> ExecuteAsync(MaintenanceWork work, CancellationToken cancellationToken) => execute(work, cancellationToken);
}
