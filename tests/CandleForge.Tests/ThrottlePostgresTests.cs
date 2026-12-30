using CandleForge.Application.Configuration;
using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;
using CandleForge.Infrastructure.Adapters.PostgreSql;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Xunit;

namespace CandleForge.Tests;

public sealed partial class PostgresTests
{
    [PostgresFact]
    public async Task SharedThrottleConcurrencyIsScopeWideCancellableAndSeparateFromWriterAndArchiveScopes()
    {
        await WithBulkDatabase(async source =>
        {
            var options = new ThrottleOptions();
            var throttle = Throttle(source, TimeProvider.System, options);
            await using var rest = await throttle.AcquireAsync("BinanceRest", 2, default);
            await using var archive = await throttle.AcquireAsync("BinanceArchives", 1, default);
            await using var coinbase = await throttle.AcquireAsync("Coinbase", 1, default);
            await using var writer = await WriterLock(source).AcquireAsync(RestSyncTests.Market(0, 1), default);
            using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
            var pending = Throttle(source, TimeProvider.System, options).AcquireAsync("BinanceRest", 2, cancel.Token).AsTask();
            Assert.Equal(0L, await Scalar(source, """
                SELECT count(*) FROM pg_stat_activity WHERE application_name=current_setting('application_name')
                    AND pid<>pg_backend_pid() AND state='idle in transaction'
                """));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
            Assert.Equal(3L, await Scalar(source, "SELECT count(*) FROM throttle_scopes"));
        });
    }

    [PostgresFact]
    public async Task SharedThrottleMinimumIntervalUsesControlledTimeAcrossIndependentInstances()
    {
        await WithBulkDatabase(async source =>
        {
            var clock = new ThrottleClock();
            var options = TestThrottleOptions();
            options.Policies["BinanceRest"].MinimumInterval = TimeSpan.FromSeconds(5);
            var first = Throttle(source, clock, options);
            await using (await first.AcquireAsync("BinanceRest", 2, default)) { }
            var pending = Throttle(source, clock, options).AcquireAsync("BinanceRest", 2, default).AsTask();
            await clock.WaitForDelayAsync();
            clock.Advance(TimeSpan.FromSeconds(4));
            Assert.False(pending.IsCompleted);
            clock.Advance(TimeSpan.FromSeconds(1));
            await using var second = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        });
    }

    [PostgresFact]
    public async Task SharedThrottleWeightedWindowAndProviderUsageAreNeverResetByMissingFeedback()
    {
        await WithBulkDatabase(async source =>
        {
            var clock = new ThrottleClock();
            var options = TestThrottleOptions();
            options.Policies["BinanceRest"].Windows[0].Capacity = 6;
            var first = Throttle(source, clock, options);
            await using (var permit = await first.AcquireAsync("BinanceRest", 2, default))
            {
                await permit.ReportAsync(new(null, new Dictionary<int, long> { [60] = 6 }), default);
                await permit.ReportAsync(new(null, new Dictionary<int, long>()), default);
            }
            var pending = Throttle(source, clock, options).AcquireAsync("BinanceRest", 2, default).AsTask();
            await clock.WaitForDelayAsync();
            clock.Advance(TimeSpan.FromSeconds(59));
            Assert.False(pending.IsCompleted);
            clock.Advance(TimeSpan.FromSeconds(1));
            await using var resumed = await pending.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(2L, await Scalar(source, "SELECT used FROM throttle_windows"));
        });
    }

    [PostgresFact]
    public async Task SharedThrottleReservesEveryRequestCostBeforeDispatchAndHonorsAllWindows()
    {
        await WithBulkDatabase(async source =>
        {
            var clock = new ThrottleClock();
            var options = TestThrottleOptions();
            options.Policies["BinanceRest"].Windows = new() { [0] = new() { Seconds = 60, Capacity = 4 }, [1] = new() { Seconds = 3600, Capacity = 6 } };
            var throttle = Throttle(source, clock, options);
            await using (await throttle.AcquireAsync("BinanceRest", 2, default)) { }
            await using (await throttle.AcquireAsync("BinanceRest", 2, default)) { }
            var third = throttle.AcquireAsync("BinanceRest", 2, default).AsTask();
            await clock.WaitForDelayAsync();
            clock.Advance(TimeSpan.FromMinutes(1));
            await using (await third.WaitAsync(TimeSpan.FromSeconds(5))) { }
            await Assert.ThrowsAsync<TimeoutException>(() => throttle.AcquireAsync("BinanceRest", 2, default).AsTask());
            Assert.Equal(6L, await Scalar(source, "SELECT used FROM throttle_windows WHERE seconds=3600"));
        });
    }

    [PostgresFact]
    public async Task SharedThrottleCooldownIsSharedAndLongProviderDelaysFailWithoutShortening()
    {
        await WithBulkDatabase(async source =>
        {
            var clock = new ThrottleClock();
            var options = TestThrottleOptions();
            await using (var permit = await Throttle(source, clock, options).AcquireAsync("BinanceRest", 2, default))
                await permit.ReportAsync(new(TimeSpan.FromMinutes(5), new Dictionary<int, long>()), default);
            await Assert.ThrowsAsync<TimeoutException>(() => Throttle(source, clock, options).AcquireAsync("BinanceRest", 2, default).AsTask());
            Assert.Equal(RestSyncTests.Start.AddMinutes(5).UtcDateTime, await Scalar(source, "SELECT cooldown_until FROM throttle_scopes"));
            await using var unrelated = await Throttle(source, clock, options).AcquireAsync("BinanceArchives", 1, default);
            clock.Advance(TimeSpan.FromMinutes(5));
            await using var resumed = await Throttle(source, clock, options).AcquireAsync("BinanceRest", 2, default);
        });
    }

    [PostgresFact]
    public async Task SharedThrottleRejectsDifferentWorkerPoliciesForTheSameScope()
    {
        await WithBulkDatabase(async source =>
        {
            var clock = new ThrottleClock();
            var options = TestThrottleOptions();
            await using (await Throttle(source, clock, options).AcquireAsync("BinanceRest", 2, default)) { }
            var different = TestThrottleOptions();
            different.Policies["BinanceRest"].MaxConcurrency = 2;
            await Assert.ThrowsAsync<InvalidOperationException>(() => Throttle(source, clock, different).AcquireAsync("BinanceRest", 2, default).AsTask());
            await using (var unchanged = await Throttle(source, clock, options).AcquireAsync("BinanceRest", 2, default))
                await unchanged.ReportAsync(new(TimeSpan.FromMinutes(5), new Dictionary<int, long>()), default);
            await using (var reset = source.CreateCommand("UPDATE throttle_scopes SET policy_sha256=''"))
                await reset.ExecuteNonQueryAsync();
            await Assert.ThrowsAsync<TimeoutException>(() => Throttle(source, clock, different).AcquireAsync("BinanceRest", 2, default).AsTask());
            Assert.Equal(4L, await Scalar(source, "SELECT used FROM throttle_windows"));
            Assert.Equal(RestSyncTests.Start.AddMinutes(5).UtcDateTime, await Scalar(source, "SELECT cooldown_until FROM throttle_scopes"));
            Assert.NotEqual("", await Scalar(source, "SELECT policy_sha256 FROM throttle_scopes"));
        });
    }

    [PostgresFact]
    public async Task SharedThrottleCoordinatesConcurrencyAndCooldownWithSeparateProcessAndSurvivesItsExit()
    {
        await WithBulkDatabase(async source =>
        {
            var throttle = Throttle(source, TimeProvider.System, new ThrottleOptions());
            using (var worker = await StartLockWorker(source, "hold-throttle"))
            {
                try
                {
                    using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => throttle.AcquireAsync("BinanceRest", 2, cancel.Token).AsTask());
                    await worker.StandardInput.WriteLineAsync("release");
                    await worker.StandardInput.FlushAsync();
                    await worker.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                    Assert.Equal(0, worker.ExitCode);
                    await using var released = await throttle.AcquireAsync("BinanceRest", 2, default);
                }
                finally { if (!worker.HasExited) { worker.Kill(entireProcessTree: true); await worker.WaitForExitAsync(); } }
            }
            using var banned = await StartLockWorker(source, "hold-throttle");
            try
            {
                await banned.StandardInput.WriteLineAsync("cooldown");
                await banned.StandardInput.FlushAsync();
                Assert.Equal("COOLDOWN", await banned.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)));
                banned.Kill(entireProcessTree: true);
                await banned.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                await Assert.ThrowsAsync<TimeoutException>(() => throttle.AcquireAsync("BinanceRest", 2, default).AsTask());
                await using var archive = await throttle.AcquireAsync("BinanceArchives", 1, default);
            }
            finally { if (!banned.HasExited) { banned.Kill(entireProcessTree: true); await banned.WaitForExitAsync(); } }
        });
    }

    private static IRequestThrottle Throttle(NpgsqlDataSource source, TimeProvider time, ThrottleOptions options) =>
        new PostgresRequestThrottle(source, time, Options.Create(options), NullLogger<PostgresRequestThrottle>.Instance);
    private static ThrottleOptions TestThrottleOptions()
    {
        var options = new ThrottleOptions();
        foreach (var policy in options.Policies.Values)
        { policy.MinimumInterval = TimeSpan.Zero; policy.MaxWait = TimeSpan.FromMinutes(2); }
        return options;
    }

    private sealed class ThrottleClock : TimeProvider
    {
        private readonly object gate = new();
        private DateTimeOffset now = RestSyncTests.Start;
        private readonly List<ClockTimer> timers = [];
        private readonly SemaphoreSlim delays = new(0);
        public override DateTimeOffset GetUtcNow() { lock (gate) return now; }
        public override long GetTimestamp() => GetUtcNow().Ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            lock (gate)
            {
                var timer = new ClockTimer(callback, state, now + dueTime);
                timers.Add(timer);
                if (dueTime > TimeSpan.Zero && dueTime < TimeSpan.FromMinutes(2)) delays.Release();
                return timer;
            }
        }
        public Task WaitForDelayAsync() => delays.WaitAsync(TimeSpan.FromSeconds(5)).ContinueWith(task => Assert.True(task.Result), TaskScheduler.Default);
        public void Advance(TimeSpan duration)
        {
            ClockTimer[] ready;
            lock (gate) { now += duration; ready = timers.Where(t => t.Due <= now).ToArray(); }
            foreach (var timer in ready) timer.Fire();
        }
        private sealed class ClockTimer(TimerCallback callback, object? state, DateTimeOffset due) : ITimer
        {
            private int disposed;
            public DateTimeOffset Due => due;
            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
            public void Dispose() => Interlocked.Exchange(ref disposed, 1);
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
            public void Fire() { if (Interlocked.Exchange(ref disposed, 1) == 0) callback(state); }
        }
    }
}
