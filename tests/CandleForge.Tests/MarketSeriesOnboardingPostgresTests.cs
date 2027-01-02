using System.Diagnostics;
using System.Net;
using System.Text.Json;
using CandleForge.Application.Configuration;
using CandleForge.Application.Contracts;
using CandleForge.Application.Exceptions;
using CandleForge.Application.Ports;
using CandleForge.Application.UseCases;
using CandleForge.Infrastructure.Adapters.Binance;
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
    public async Task SeriesCliRegistrationConfigurationAndCoverageArePersistentAndIdempotent()
    {
        await WithBulkDatabase(async source =>
        {
            var missing = await RunSeriesCli(source, "add", "BTCUSDT", "--start", "2025-01-01T00:00:00Z", "--adopt-existing");
            Assert.Equal(1, missing.Exit);
            Assert.Contains("No documented coverage", missing.Error);
            Assert.Equal(0L, await Scalar(source, "SELECT count(*) FROM providers"));
            var args = new[] { "add", "BTCUSDT", "--start", "2025-01-01T00:00:00Z", "--listed-at", "2024-01-01T00:00:00Z",
                "--documented-until", "2025-01-02T00:00:00Z", "--evidence", "Fixture documented listing and coverage" };
            var registered = await RunSeriesCli(source, args);
            Assert.True(registered.Exit == 0, registered.Error);
            using (var json = JsonDocument.Parse(registered.Output))
            {
                Assert.False(json.RootElement.GetProperty("Enabled").GetBoolean());
                Assert.False(json.RootElement.GetProperty("IsReady").GetBoolean());
            }
            Assert.Equal(1L, await Scalar(source, "SELECT count(*) FROM market_coverage_changes WHERE change_kind='Manual'"));
            Assert.Equal(0L, await Scalar(source, "SELECT count(*) FROM sync_progress"));
            var again = await RunSeriesCli(source, args);
            Assert.True(again.Exit == 0, again.Error);
            Assert.Equal(registered.Output, again.Output);
            var configure = await RunSeriesCli(source, "configure", "BTCUSDT", "--repair", "false", "--status", "false");
            Assert.True(configure.Exit == 0, configure.Error);
            using (var json = JsonDocument.Parse(configure.Output))
            {
                var operations = json.RootElement.GetProperty("Operations");
                Assert.True(operations.GetProperty("Sync").GetBoolean());
                Assert.False(operations.GetProperty("Repair").GetBoolean());
                Assert.False(operations.GetProperty("Status").GetBoolean());
            }
            var list = await RunSeriesCli(source, "list", "--json");
            Assert.True(list.Exit == 0, list.Error);
            using (var json = JsonDocument.Parse(list.Output)) Assert.Equal(1, json.RootElement.GetArrayLength());
            var show = await RunSeriesCli(source, "show", "BTCUSDT");
            Assert.Equal(configure.Output, show.Output);
            Assert.Equal(0, (await RunSeriesCli(source, "disable", "BTCUSDT")).Exit);
            var enable = await RunSeriesCli(source, "enable", "BTCUSDT");
            Assert.Equal(2, enable.Exit);
            Assert.Contains("No committed REST", enable.Error);
            Assert.Equal(1L, await Scalar(source, "SELECT count(*) FROM market_data_series WHERE enabled=false AND onboarding_state='Pending'"));
            Assert.Equal(1L, await Scalar(source, "SELECT count(*) FROM market_coverage_changes"));
        });
    }

    [PostgresFact]
    public async Task NewSeriesOnboardingResumesArchiveCheckpointAndEnablesOnlyAfterVerification()
    {
        await WithBulkDatabase(async source =>
        {
            using var fixture = new ArchiveWorkflowFixture(source);
            fixture.Clock.Now = RecoveryStart.AddDays(2).AddSeconds(30);
            await using var services = RegistryServices(source);
            await using var scope = services.CreateAsyncScope();
            var registry = scope.ServiceProvider.GetRequiredService<IMarketSeriesRegistry>();
            var state = scope.ServiceProvider.GetRequiredService<IMarketSeriesOnboardingStore>();
            Assert.Same(registry, state);
            var management = new ManageMarketSeries(registry, state, fixture.Clock);
            var identity = new MarketSeriesIdentity("ETHUSDT");
            var handoff = RecoveryStart.AddMinutes(4);
            await management.RegisterAsync(identity, RecoveryStart, new(RecoveryStart, handoff, "Fixture coverage"), default);
            var rest = new OnboardingRestSource(fixture.Clock);
            using var cancellation = new CancellationTokenSource();
            var interrupted = Onboarding(source, registry, state, management, fixture, rest, fixture.Importer(2, new CancelAfterBatchParser(cancellation)));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => interrupted.ExecuteAsync(identity, handoff, handoff, cancellation.Token));
            Assert.Equal(2L, await Scalar(source, "SELECT next_source_row FROM import_work"));
            Assert.Empty(rest.Requests);
            Assert.False((await management.ShowAsync(identity, default)).IsReady);
            Assert.Equal(0L, await Scalar(source, "SELECT count(*) FROM sync_progress"));

            var workflow = Onboarding(source, registry, state, management, fixture, rest, fixture.Importer(3));
            var result = await workflow.ExecuteAsync(identity, handoff, handoff, default);
            Assert.Equal(0, result.ExitCode);
            Assert.True(result.Series.IsReady);
            Assert.False(result.Series.Enabled);
            Assert.Equal(2, result.Archives.CandlesCommitted);
            Assert.Equal(1, result.Archives.ProcessedArchives);
            Assert.Equal(2880, result.Assessment!.Report.Verification.Actual);
            Assert.Equal(0, result.Assessment.Report.Verification.Missing);
            Assert.True(await state.HasCompletedArchivesAsync(identity, RecoveryStart, handoff, default));
            var progress = (await state.ReadStateAsync(identity, default)).Sync!;
            Assert.Equal(handoff, progress.Start);
            Assert.Equal(RecoveryStart.AddDays(2), progress.Cursor);
            Assert.Equal(progress.Cursor, (await state.ReadStateAsync(identity, default)).Coverage!.DocumentedUntil);
            Assert.Equal(2880L, await Scalar(source, "SELECT count(*) FROM candles"));
            Assert.Equal(1L, await Scalar(source, "SELECT count(*) FROM import_work WHERE state='Completed'"));
            // The archive is already complete and the stored REST baseline wins over a different retry argument.
            var repeated = await workflow.ExecuteAsync(identity, handoff, RecoveryStart, default);
            Assert.Equal(0, repeated.ExitCode);
            Assert.Equal(1, repeated.Archives.SkippedArchives);
            Assert.Equal(0, repeated.Sync!.Pages);
            Assert.Equal(progress, (await state.ReadStateAsync(identity, default)).Sync);
            Assert.Equal(2880L, await Scalar(source, "SELECT count(*) FROM candles"));
            var requests = rest.Requests.Count;
            var archiveRequests = fixture.Requests.Count;
            var enabled = await workflow.EnableAsync(identity, false, null, default);
            Assert.Equal(0, enabled.ExitCode);
            Assert.True(enabled.Series.Enabled);
            Assert.Equal(progress, (await state.ReadStateAsync(identity, default)).Sync);
            Assert.Equal(requests, rest.Requests.Count);
            Assert.Equal(archiveRequests, fixture.Requests.Count);
            Assert.False((await management.DisableAsync(identity, default)).Enabled);
            Assert.True((await management.ShowAsync(identity, default)).IsReady);
            Assert.Equal(2880L, await Scalar(source, "SELECT count(*) FROM candles"));
        });
    }

    [PostgresFact]
    public async Task ExistingBtcAdoptionPreservesCheckpointsAndRequiresAcceptanceOfKnownGaps()
    {
        await WithBulkDatabase(async source =>
        {
            using var fixture = new ArchiveWorkflowFixture(source);
            fixture.Clock.Now = RecoveryStart.AddDays(2).AddSeconds(30);
            var handoff = RecoveryStart.AddMinutes(4);
            await fixture.Importer().ExecuteAsync("BTCUSDT", RecoveryStart, handoff, default);
            await using (var command = source.CreateCommand("""
                INSERT INTO market_coverage(provider_id,instrument,interval_seconds,listed_at,documented_until,evidence)
                SELECT id,'BTCUSDT',60,'2025-01-01Z','2025-01-01 00:04Z','Existing evidence' FROM providers WHERE code='binance-spot'
                """)) await command.ExecuteNonQueryAsync();
            var rest = new OnboardingRestSource(fixture.Clock) { Missing = handoff.AddMinutes(1) };
            await TrackedSync(source, rest, fixture.Clock).ExecuteAsync("BTCUSDT", handoff, default);
            var existing = await Scalar(source, "SELECT revision FROM sync_progress");
            var candles = await Scalar(source, "SELECT count(*) FROM candles");
            var audit = await Scalar(source, "SELECT count(*) FROM market_coverage_changes");
            var historyRequests = fixture.Requests.Count;
            var restRequests = rest.Requests.Count;
            await using var services = RegistryServices(source);
            await using var scope = services.CreateAsyncScope();
            var registry = scope.ServiceProvider.GetRequiredService<IMarketSeriesRegistry>();
            var state = scope.ServiceProvider.GetRequiredService<IMarketSeriesOnboardingStore>();
            var management = new ManageMarketSeries(registry, state, fixture.Clock);
            var identity = new MarketSeriesIdentity("BTCUSDT");
            var pending = await management.RegisterAsync(identity, RecoveryStart, null, default);
            Assert.False(pending.IsReady);
            var workflow = Onboarding(source, registry, state, management, fixture, rest, fixture.Importer());
            var rejected = await workflow.EnableAsync(identity, false, null, default);
            Assert.Equal(2, rejected.ExitCode);
            Assert.Equal(1, rejected.Report.Verification.Missing);
            Assert.False(rejected.Series.Enabled);
            await Assert.ThrowsAsync<MarketSeriesOperationException>(() => workflow.EnableAsync(identity, true, null, default));
            var accepted = await workflow.EnableAsync(identity, true, "Provider did not return this minute", default);
            Assert.True(accepted.Accepted);
            Assert.True(accepted.Series.Enabled);
            Assert.Equal(1, accepted.Series.Readiness!.MissingIntervals);
            Assert.Equal("Provider did not return this minute", accepted.Series.Readiness.Note);
            Assert.Equal(existing, await Scalar(source, "SELECT revision FROM sync_progress"));
            Assert.Equal(candles, await Scalar(source, "SELECT count(*) FROM candles"));
            Assert.Equal(audit, await Scalar(source, "SELECT count(*) FROM market_coverage_changes"));
            Assert.Equal(historyRequests, fixture.Requests.Count);
            Assert.Equal(restRequests, rest.Requests.Count);
            await management.DisableAsync(identity, default);
            await using (var change = source.CreateCommand("UPDATE market_coverage SET documented_until=documented_until - interval '1 minute'"))
                await change.ExecuteNonQueryAsync();
            var unknown = await workflow.EnableAsync(identity, true, "Cannot waive unknown coverage", default);
            Assert.False(unknown.Accepted);
            Assert.False(unknown.Series.Enabled);
            Assert.Equal(1, unknown.Report.Verification.UnknownIntervals);
        });
    }

    [PostgresFact]
    public async Task MissingArchivesPreventRestBootstrapAndUnprocessedHistoryCannotBeAcknowledgedAway()
    {
        await WithBulkDatabase(async source =>
        {
            using var fixture = new ArchiveWorkflowFixture(source);
            fixture.Clock.Now = RecoveryStart.AddMinutes(8).AddSeconds(30);
            fixture.ArchiveStatus = HttpStatusCode.NotFound;
            var handoff = RecoveryStart.AddMinutes(4);
            await using var services = RegistryServices(source);
            await using var scope = services.CreateAsyncScope();
            var registry = scope.ServiceProvider.GetRequiredService<IMarketSeriesRegistry>();
            var state = scope.ServiceProvider.GetRequiredService<IMarketSeriesOnboardingStore>();
            var management = new ManageMarketSeries(registry, state, fixture.Clock);
            var identity = new MarketSeriesIdentity("ETHUSDT");
            await management.RegisterAsync(identity, RecoveryStart, new(RecoveryStart, handoff, "Fixture evidence"), default);
            var rest = new OnboardingRestSource(fixture.Clock);
            var workflow = Onboarding(source, registry, state, management, fixture, rest, fixture.Importer());
            await Assert.ThrowsAsync<MarketSeriesOperationException>(() => workflow.ExecuteAsync(identity, handoff, handoff.AddMinutes(1), default));
            Assert.Empty(fixture.Requests);
            var incomplete = await workflow.ExecuteAsync(identity, handoff, handoff, default);
            Assert.Equal(2, incomplete.ExitCode);
            Assert.True(incomplete.Archives.MissingArchives + incomplete.Archives.UnpublishedArchives > 0);
            Assert.Empty(rest.Requests);
            Assert.False(incomplete.Series.Enabled);
            Assert.Null((await state.ReadStateAsync(identity, default)).Sync);

            // A manual REST command can initialize a tail, but that does not prove history was processed.
            await TrackedSync(source, rest, fixture.Clock).ExecuteAsync(identity.Instrument, handoff, default);
            var attempted = await workflow.EnableAsync(identity, true, "Do not hide a skipped historical range", default);
            Assert.False(attempted.Accepted);
            Assert.Contains("Pre-REST history", attempted.Reason);
            Assert.False((await management.ShowAsync(identity, default)).IsReady);
        });
    }

    [PostgresFact]
    public async Task OnboardingSplitsArchiveRangesAtConfiguredLimitAndRetainsHistoricalFindings()
    {
        await WithBulkDatabase(async source =>
        {
            using var fixture = new ArchiveWorkflowFixture(source);
            fixture.Clock.Now = RecoveryStart.AddDays(3).AddSeconds(30);
            using (var second = ArchiveImportTests.ResumeZip(epoch: RecoveryStart.AddDays(1)))
                fixture.SecondDayBytes = second.ToArray();
            var handoff = RecoveryStart.AddDays(1).AddMinutes(4);
            await using var services = RegistryServices(source);
            await using var scope = services.CreateAsyncScope();
            var registry = scope.ServiceProvider.GetRequiredService<IMarketSeriesRegistry>();
            var state = scope.ServiceProvider.GetRequiredService<IMarketSeriesOnboardingStore>();
            var management = new ManageMarketSeries(registry, state, fixture.Clock);
            var identity = new MarketSeriesIdentity("ETHUSDT");
            await management.RegisterAsync(identity, RecoveryStart, new(RecoveryStart, handoff, "Fixture evidence"), default);
            var rest = new OnboardingRestSource(fixture.Clock);
            var workflow = Onboarding(source, registry, state, management, fixture, rest, fixture.Importer());
            var onboarded = await workflow.ExecuteAsync(identity, handoff, handoff, default);
            Assert.Equal(2, onboarded.ExitCode);
            Assert.Equal(2, onboarded.Archives.ProcessedArchives);
            Assert.Equal(1436, onboarded.Assessment!.Report.Verification.Missing);
            Assert.True(await state.HasCompletedArchivesAsync(identity, RecoveryStart, handoff, default));
            Assert.False(onboarded.Series.IsReady);
            var accepted = await workflow.EnableAsync(identity, true, "Unavailable archived minutes remain unresolved", default);
            Assert.True(accepted.Accepted);
            Assert.Equal(1436, accepted.Series.Readiness!.MissingIntervals);
            Assert.Equal(2L, await Scalar(source, "SELECT count(*) FROM import_work WHERE state='Completed'"));
        });
    }

    private static OnboardMarketSeries Onboarding(NpgsqlDataSource source, IMarketSeriesRegistry registry,
        IMarketSeriesOnboardingStore state, ManageMarketSeries management, ArchiveWorkflowFixture fixture,
        IRestCandleSource rest, ImportBinanceArchives importer) => new(management, registry, state,
        new BinanceArchivePlanner(fixture.Clock), importer, TrackedSync(source, rest, fixture.Clock),
        new(new PostgresVerificationReader(source), fixture.Clock), fixture.Clock,
        Options.Create(new ArchiveImportOptions { MaxArchives = 1 }));

    private static TrackRestSynchronization TrackedSync(NpgsqlDataSource source, IRestCandleSource rest, TimeProvider clock) =>
        new(new(WriterLock(source), rest, clock, Options.Create(new RestSyncOptions { PageMinutes = 1000, OverlapMinutes = 1 }),
            NullLogger<SynchronizeRestTail>.Instance), new PostgresSyncAttemptStore(source), clock, NullLogger<TrackRestSynchronization>.Instance);

    private sealed class OnboardingRestSource(TimeProvider clock) : IRestCandleSource
    {
        public List<ImportRequest> Requests { get; } = [];
        public DateTimeOffset? Missing { get; init; }
        public Task<RestCandlePage> FetchAsync(ImportRequest page, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(page);
            var candles = Enumerable.Range(0, (int)(page.End - page.Start).TotalMinutes)
                .Select(index => page.Start.AddMinutes(index)).Where(time => time != Missing)
                .Select(time => new Domain.Candle(time, 1, 2, 1, 1.5m, 0)).ToArray();
            return Task.FromResult(new RestCandlePage(new("https://api.binance.com/api/v3/klines"), clock.GetUtcNow(), new string('a', 64), candles));
        }
    }

    private static Task<(int Exit, string Output, string Error)> RunSeriesCli(NpgsqlDataSource source, params string[] args) =>
        RunMarketCli(source, ["series", .. args]);

    private static Task<(int Exit, string Output, string Error)> RunMarketCli(NpgsqlDataSource source, params string[] args) =>
        RunMarketCli(source, args, null);

    private static async Task<(int Exit, string Output, string Error)> RunMarketCli(NpgsqlDataSource source, string[] args,
        IReadOnlyDictionary<string, string?>? environment)
    {
        var info = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        info.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "TestWorker", "CandleForge.dll"));
        foreach (var argument in args) info.ArgumentList.Add(argument);
        // A data source may redact the password from its public connection string after opening.
        var settings = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("CANDLE_FORGE_TEST_DATABASE")!)
        {
            SearchPath = new NpgsqlConnectionStringBuilder(source.ConnectionString).SearchPath
        };
        info.Environment["Database__ConnectionString"] = settings.ConnectionString;
        info.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        info.Environment["DOTNET_NOLOGO"] = "1";
        if (environment is not null)
        {
            foreach (var (name, value) in environment)
            {
                if (value is null) info.Environment.Remove(name);
                else info.Environment[name] = value;
            }
        }
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start market CLI fixture.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30)); }
        catch { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); throw; }
        return (process.ExitCode, await output, await error);
    }
}
