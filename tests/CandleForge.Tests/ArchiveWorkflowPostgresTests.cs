using System.Diagnostics;
using System.Net;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using CandleForge.Application.Configuration;
using CandleForge.Application.Contracts;
using CandleForge.Application.Exceptions;
using CandleForge.Application.Ports;
using CandleForge.Application.UseCases;
using CandleForge.Infrastructure.Adapters.Binance;
using CandleForge.Infrastructure.Adapters.PostgreSql;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Xunit;

namespace CandleForge.Tests;

public sealed partial class PostgresTests
{
    [PostgresFact]
    public async Task CompletedArchiveRetriesAnomalyRepairWithoutReimportingOrDuplicatingAudit()
    {
        await WithBulkDatabase(async data =>
        {
            using var fixture = new ArchiveWorkflowFixture(data);
            var start = DateTimeOffset.FromUnixTimeMilliseconds(1512367200000);
            var market = new ImportRequest("BTCUSDT", 60, start, start.AddMinutes(3), MarketProviders.BinanceSpot);
            using (var bytes = new MemoryStream())
            {
                using (var zip = new System.IO.Compression.ZipArchive(bytes, System.IO.Compression.ZipArchiveMode.Create, true))
                using (var writer = new StreamWriter(zip.CreateEntry("fixture.csv").Open()))
                {
                    writer.WriteLine("1512367200000,11476.87000000,11478.00000000,11476.87000000,11478.00000000,0.28948500,1512367220798,3322.46567959,4,0.28948500,3322.46567959,37184.18214844");
                    writer.WriteLine("1512367220799,11478.00000000,11478.00000000,11478.00000000,11478.00000000,0.00000000,1512367280798,0.00000000,0,0.00000000,0.00000000,37184.17978073");
                    writer.WriteLine("1512367320000,10,11,9,10,0,1512367379999,0,0,0,0,0");
                }
                fixture.Bytes = bytes.ToArray();
            }
            RepairArchiveAnomalies Automatic(IRestCandleSource rest) => new(
                new(WriterLock(data), rest, new(new PostgresVerificationReader(data), fixture.Clock),
                    fixture.Clock, NullLogger<RepairHistoricalData>.Instance), NullLogger<RepairArchiveAnomalies>.Instance);
            var failed = new SyncSource { Before = _ => Task.FromException(new HttpRequestException("fixture failure")) };
            var first = await fixture.Importer(1, anomalyRepair: Automatic(failed))
                .ExecuteAsync(market.Instrument, market.Start, market.End, default);
            Assert.Equal(1, first.ProcessedArchives);
            Assert.Equal(2, first.ArchiveAnomalies.RejectedRecords);
            Assert.Equal(2, first.ArchiveAnomalies.UnresolvedIntervals);
            Assert.Equal(1L, await Scalar(data, "SELECT count(*) FROM archive_anomaly_attempts WHERE outcome='Failed'"));
            Assert.Equal(1L, await Scalar(data, "SELECT count(*) FROM import_work WHERE state='Completed' AND next_source_row=3"));
            var rest = new SyncSource { Select = request => Enumerable.Range(0, (int)(request.End-request.Start).TotalMinutes)
                .Select(i => new Domain.Candle(request.Start.AddMinutes(i), 10, 11, 9, 10, 0)).ToArray() };
            var second = await fixture.Importer(1, anomalyRepair: Automatic(rest))
                .ExecuteAsync(market.Instrument, market.Start, market.End, default);
            Assert.Equal(1, second.SkippedArchives);
            Assert.Equal(2, second.RepairCandlesInserted);
            Assert.False(second.NoNewData);
            Assert.Equal(2, second.ArchiveAnomalies.RepairedIntervals);
            Assert.Equal(0, second.ArchiveAnomalies.UnresolvedIntervals);
            Assert.Single(rest.Requests);
            Assert.Equal(3L, await Scalar(data, "SELECT count(*) FROM candles"));
            Assert.Equal(2L, await Scalar(data, "SELECT count(*) FROM archive_rejections"));
            Assert.Equal(1L, await Scalar(data, "SELECT count(*) FROM archive_anomaly_attempts WHERE outcome='Succeeded'"));
            var third = await fixture.Importer(1, anomalyRepair: Automatic(rest))
                .ExecuteAsync(market.Instrument, market.Start, market.End, default);
            Assert.Equal(2, third.ArchiveAnomalies.RepairedIntervals);
            Assert.True(third.NoNewData);
            Assert.Single(rest.Requests);
        });
    }
    [PostgresFact]
    public async Task MonthlyArchiveCancelsAndResumesWithNewBatchSizeThenSkipsCompletedWork()
    {
        await WithBulkDatabase(async source =>
        {
            using var fixture = new ArchiveWorkflowFixture(source);
            using var cancellation = new CancellationTokenSource();
            var importer = fixture.Importer(2, new CancelAfterBatchParser(cancellation));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => importer.ExecuteAsync("BTCUSDT", RecoveryStart,
                RecoveryStart.AddMinutes(4), cancellation.Token));
            var id = (Guid)(await Scalar(source, "SELECT run_id FROM import_work"))!;
            var store = new PostgresImportRecoveryStore(source, TimeProvider.System);
            var interrupted = (await store.GetAsync(id, default))!;
            Assert.Equal(ImportWorkState.Cancelled, interrupted.State);
            Assert.Equal(2, interrupted.NextSourceRow);
            Assert.Equal(RecoveryStart.AddMinutes(2), interrupted.NextPageStart);
            Assert.Equal(2, interrupted.CandleCount);
            var result = await fixture.Importer(3).ExecuteAsync("BTCUSDT", RecoveryStart, RecoveryStart.AddMinutes(4), default);
            Assert.Equal(0, result.ExitCode);
            Assert.Equal(2, result.CandlesCommitted);
            var completed = (await store.GetAsync(id, default))!;
            Assert.Equal(ImportWorkState.Completed, completed.State);
            Assert.Equal(5, completed.NextSourceRow);
            Assert.Equal(4, completed.CandleCount);
            Assert.Equal(2, completed.PageCount);
            var again = await fixture.Importer(1).ExecuteAsync("BTCUSDT", RecoveryStart, RecoveryStart.AddMinutes(4), default);
            Assert.True(again.NoNewData);
            Assert.Equal(1, again.SkippedArchives);
            Assert.Equal(0, again.CandlesCommitted);
            Assert.Equal(2L, await Scalar(source, "SELECT count(*) FROM import_pages"));
            Assert.All(fixture.Requests, uri => Assert.Contains("/monthly/", uri.AbsoluteUri));
        });
    }

    [PostgresFact]
    public async Task DailyMonthlyOverlapAndChangedArchiveIdentityDoNotDuplicateOrOverwriteCandles()
    {
        await WithBulkDatabase(async source =>
        {
            using var fixture = new ArchiveWorkflowFixture(source);
            fixture.Clock.Now = RecoveryStart.AddDays(3);
            await fixture.Importer().ExecuteAsync("BTCUSDT", RecoveryStart, RecoveryStart.AddMinutes(4), default);
            fixture.Clock.Now = RecoveryStart.AddMonths(2).AddDays(14);
            await fixture.Importer().ExecuteAsync("BTCUSDT", RecoveryStart, RecoveryStart.AddMinutes(4), default);
            Assert.Equal(4L, await Scalar(source, "SELECT count(*) FROM candles"));
            Assert.Equal(2L, await Scalar(source, "SELECT count(*) FROM import_work WHERE state='Completed'"));
            using (var zip = ArchiveImportTests.ResumeZip(differentMetadata: true)) fixture.Bytes = zip.ToArray();
            await fixture.Importer().ExecuteAsync("BTCUSDT", RecoveryStart, RecoveryStart.AddMinutes(4), default);
            Assert.Equal(4L, await Scalar(source, "SELECT count(*) FROM candles"));
            Assert.Equal(3L, await Scalar(source, "SELECT count(*) FROM import_sources"));
            using (var zip = ArchiveImportTests.ResumeZip(changedValues: true)) fixture.Bytes = zip.ToArray();
            await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Importer().ExecuteAsync("BTCUSDT", RecoveryStart, RecoveryStart.AddMinutes(4), default));
            Assert.Equal(4L, await Scalar(source, "SELECT count(*) FROM candles"));
            Assert.Equal(1L, await Scalar(source, "SELECT count(*) FROM import_work WHERE state='Failed' AND next_source_row=0"));
            Assert.Equal(1m, await Scalar(source, "SELECT min(open) FROM candles"));
        });
    }

    [PostgresFact]
    public async Task CompletedSourcesRetainGapsAndMissingArchivesNeverAcknowledgeProgress()
    {
        await WithBulkDatabase(async source =>
        {
            using var fixture = new ArchiveWorkflowFixture(source);
            var result = await fixture.Importer().ExecuteAsync("BTCUSDT", RecoveryStart, RecoveryStart.AddMinutes(5), default);
            Assert.Equal(1, result.MissingIntervals);
            Assert.Equal(3, result.ExitCode);
            var again = await fixture.Importer().ExecuteAsync("BTCUSDT", RecoveryStart, RecoveryStart.AddMinutes(5), default);
            Assert.Equal(1, again.MissingIntervals);
            Assert.Equal(3, again.ExitCode);
            fixture.ArchiveStatus = HttpStatusCode.NotFound;
            var missing = await fixture.Importer().ExecuteAsync("ETHUSDT", RecoveryStart, RecoveryStart.AddMinutes(4), default);
            Assert.Equal(1, missing.MissingArchives);
            Assert.Equal(3, missing.ExitCode);
            Assert.Equal(1L, await Scalar(source, "SELECT count(*) FROM import_work"));
        });
    }

    [PostgresFact]
    public async Task ArchiveFailureAfterCommittedWorkPreservesEarlierArchivesOnRestart()
    {
        await WithBulkDatabase(async source =>
        {
            using var fixture = new ArchiveWorkflowFixture(source);
            fixture.Clock.Now = RecoveryStart.AddDays(3);
            using var second = ArchiveImportTests.ResumeZip(epoch: RecoveryStart.AddDays(1));
            fixture.SecondDayBytes = second.ToArray();
            fixture.FailSecondChecksum = true;
            await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Importer().ExecuteAsync("BTCUSDT", RecoveryStart, RecoveryStart.AddDays(1).AddMinutes(4), default));
            Assert.Equal(1L, await Scalar(source, "SELECT count(*) FROM import_work WHERE state='Completed'"));
            fixture.FailSecondChecksum = false;
            var result = await fixture.Importer().ExecuteAsync("BTCUSDT", RecoveryStart, RecoveryStart.AddDays(1).AddMinutes(4), default);
            Assert.Equal(1, result.SkippedArchives);
            Assert.Equal(1, result.ProcessedArchives);
            Assert.Equal(8L, await Scalar(source, "SELECT count(*) FROM candles"));
        });
    }

    [PostgresFact]
    public async Task LostFinalAcknowledgementIsReloadedWithoutDowngradingCompletedWork()
    {
        await WithBulkDatabase(async source =>
        {
            using var fixture = new ArchiveWorkflowFixture(source);
            var wrappedLock = new LostAckWriterLock(WriterLock(source));
            await Assert.ThrowsAsync<IOException>(() => fixture.Importer(5, writerLock: wrappedLock)
                .ExecuteAsync("BTCUSDT", RecoveryStart, RecoveryStart.AddMinutes(4), default));
            Assert.Equal(1L, await Scalar(source, "SELECT count(*) FROM import_work WHERE state='Completed'"));
            var result = await fixture.Importer().ExecuteAsync("BTCUSDT", RecoveryStart, RecoveryStart.AddMinutes(4), default);
            Assert.True(result.NoNewData);
            Assert.Equal(1L, await Scalar(source, "SELECT count(*) FROM import_pages"));
        });
    }

    [PostgresFact]
    public async Task WriterLockIsSharedAcrossProcessesAndReleasedOnExitOrTermination()
    {
        await WithBulkDatabase(async source =>
        {
            var market = BulkMarket(1);
            using var worker = await StartLockWorker(source);
            try
            {
                await Assert.ThrowsAsync<WriterLockTimeoutException>(() => WriterLock(source, TimeSpan.FromMilliseconds(200)).AcquireAsync(market, default));
                using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WriterLock(source).AcquireAsync(market, cancellation.Token));
                await using (var independent = await WriterLock(source).AcquireAsync(new("ETHUSDT", 60, RecoveryStart, RecoveryStart.AddMinutes(1), MarketProviders.BinanceSpot), default)) { }
                await worker.StandardInput.WriteLineAsync("release");
                await worker.StandardInput.FlushAsync();
                await worker.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Equal(0, worker.ExitCode);
                await using (var afterExit = await WriterLock(source).AcquireAsync(market, default)) { }
            }
            finally { if (!worker.HasExited) { worker.Kill(entireProcessTree: true); await worker.WaitForExitAsync(); } }
            using var killed = await StartLockWorker(source);
            try
            {
                killed.Kill(entireProcessTree: true);
                await killed.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                await using var afterKill = await WriterLock(source).AcquireAsync(market, default);
            }
            finally { if (!killed.HasExited) { killed.Kill(entireProcessTree: true); await killed.WaitForExitAsync(); } }
        });
    }

    [PostgresFact]
    public async Task LostWriterConnectionCannotReopenAndWriteAfterAnotherOwnerAcquires()
    {
        await WithBulkDatabase(async source =>
        {
            var market = BulkMarket(1);
            await using var owner = await WriterLock(source).AcquireAsync(market, default);
            var pending = await owner.Recovery.GetOrCreateAsync(market, RecoverySource, default);
            var work = await owner.Recovery.TransitionAsync(pending.RunId, pending.Revision, ImportWorkState.Running, null, default);
            Assert.Equal(0L, await Scalar(source, """
                SELECT count(*) FROM pg_stat_activity WHERE application_name = current_setting('application_name')
                    AND pid <> pg_backend_pid() AND xact_start IS NOT NULL
                """));
            Assert.True((bool)(await Scalar(source, """
                SELECT pg_terminate_backend(pid) FROM pg_locks WHERE locktype='advisory' AND granted
                    AND database=(SELECT oid FROM pg_database WHERE datname=current_database()) LIMIT 1
                """))!);
            await Assert.ThrowsAnyAsync<Exception>(() => owner.Recovery.GetAsync(work.RunId, default));
            await using var replacement = await WriterLock(source).AcquireAsync(market, default);
            var reclaimed = await replacement.Recovery.TransitionAsync(work.RunId, work.Revision, ImportWorkState.Running, null, default);
            await Assert.ThrowsAsync<WriterLockLostException>(() => owner.Recovery.CommitPageAsync(work.RunId, work.Revision,
                new(0, 1, RecoveryStart, market.End, [BulkCandle(0)], 0, true), default));
            await replacement.Recovery.CommitPageAsync(work.RunId, reclaimed.Revision,
                new(0, 1, RecoveryStart, market.End, [BulkCandle(0)], 0, true), default);
            await Assert.ThrowsAsync<InvalidOperationException>(() => replacement.Candles.SavePageAsync(
                new("ETHUSDT", 60, RecoveryStart, market.End, MarketProviders.BinanceSpot), Guid.NewGuid(), RecoveryStart, market.End, [], 1, default));
            Assert.Equal(1L, await Scalar(source, "SELECT count(*) FROM candles"));
        });
    }

    private static PostgresMarketWriterLock WriterLock(NpgsqlDataSource source, TimeSpan? wait = null) =>
        new(source, TimeProvider.System, Options.Create(new MarketWriterLockOptions { AcquireTimeout = wait ?? TimeSpan.FromSeconds(5), PollInterval = TimeSpan.FromMilliseconds(20) }),
            Options.Create(new ArchivePersistenceOptions()), NullLogger<PostgresMarketWriterLock>.Instance);

    private static async Task<Process> StartLockWorker(NpgsqlDataSource source, string operation = "hold-writer-lock")
    {
        var settings = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("CANDLE_FORGE_TEST_DATABASE")!)
        { SearchPath = new NpgsqlConnectionStringBuilder(source.ConnectionString).SearchPath };
        var info = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        info.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "TestWorker", "CandleForge.TestWorker.dll"));
        info.ArgumentList.Add(operation);
        info.Environment["CANDLE_FORGE_TEST_DATABASE"] = settings.ConnectionString;
        var worker = Process.Start(info) ?? throw new InvalidOperationException("Could not start writer test process.");
        try
        {
            Assert.Equal("READY", await worker.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15)));
            return worker;
        }
        catch
        {
            if (!worker.HasExited) { worker.Kill(entireProcessTree: true); await worker.WaitForExitAsync(); }
            worker.Dispose();
            throw;
        }
    }

    private sealed class WorkflowClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = RecoveryStart.AddMonths(2).AddDays(14);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class ArchiveWorkflowFixture : IDisposable
    {
        private readonly NpgsqlDataSource source;
        private readonly HttpClient client;
        private readonly string directory = Path.Combine(AppContext.BaseDirectory, "workflow-fixtures", Guid.NewGuid().ToString("N"));
        public WorkflowClock Clock { get; } = new();
        public byte[] Bytes { get; set; }
        public byte[]? SecondDayBytes { get; set; }
        public bool FailSecondChecksum { get; set; }
        public HttpStatusCode ArchiveStatus { get; set; } = HttpStatusCode.OK;
        public List<Uri> Requests { get; } = [];
        private readonly ArchiveTemporaryStorage storage;
        private readonly IOptions<BinanceArchiveDownloadOptions> downloads;

        public ArchiveWorkflowFixture(NpgsqlDataSource source)
        {
            this.source = source;
            using var zip = ArchiveImportTests.ResumeZip();
            Bytes = zip.ToArray();
            Directory.CreateDirectory(directory);
            downloads = Options.Create(new BinanceArchiveDownloadOptions { TemporaryDirectory = directory, MaxArchiveBytes = 1_000_000, MaxStorageBytes = 1_000_000 });
            storage = new(downloads);
            client = new(new WorkflowHandler(async (request, token) =>
            {
                await using (var check = source.CreateCommand("""
                    SELECT count(*) FROM pg_stat_activity WHERE application_name = current_setting('application_name')
                        AND pid <> pg_backend_pid() AND xact_start IS NOT NULL
                    """)) Assert.Equal(0L, await check.ExecuteScalarAsync(token));
                var uri = request.RequestUri!;
                Requests.Add(uri);
                var secondDay = uri.AbsolutePath.Contains("2025-01-02", StringComparison.Ordinal);
                var bytes = secondDay && SecondDayBytes is not null ? SecondDayBytes : Bytes;
                if (!uri.AbsolutePath.EndsWith(".CHECKSUM", StringComparison.Ordinal))
                    return new HttpResponseMessage(ArchiveStatus) { Content = new ByteArrayContent(bytes) };
                var hash = secondDay && FailSecondChecksum ? new string('0', 64) : Convert.ToHexStringLower(SHA256.HashData(bytes));
                return new(HttpStatusCode.OK) { Content = new StringContent(hash + "  " + Path.GetFileName(uri.AbsolutePath)[..^9] + "\n") };
            }));
        }

        public ImportBinanceArchives Importer(int size = 3, IArchiveCandleParser? parser = null, IMarketWriterLock? writerLock = null,
            RepairArchiveAnomalies? anomalyRepair = null)
        {
            var limits = Options.Create(new ArchivePersistenceOptions { MaxCandlesPerPage = size, MaxSourceBatchRecords = 5 });
            return new(new BinanceArchivePlanner(Clock), new BinanceArchiveDownloader(client, Clock, storage, downloads, NullLogger<BinanceArchiveDownloader>.Instance),
                parser ?? new BinanceArchiveParser(), writerLock ?? WriterLock(source), new(limits), Clock,
                Options.Create(new ArchiveImportOptions { ParserBatchSize = size }), limits, NullLogger<ImportBinanceArchives>.Instance, anomalyRepair);
        }
        public void Dispose() { client.Dispose(); Assert.Empty(Directory.GetFiles(directory)); Directory.Delete(directory); }
    }

    private sealed class WorkflowHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request, token);
    }

    private sealed class CancelAfterBatchParser(CancellationTokenSource cancellation) : IArchiveCandleParser
    {
        public async IAsyncEnumerable<ArchiveCandleBatch> ParseAsync(Stream stream, string source, ImportRequest market,
            DateTimeOffset sourceStart, DateTimeOffset cutoff, int size, long resume, [EnumeratorCancellation] CancellationToken token)
        {
            await foreach (var batch in ((IArchiveCandleParser)new BinanceArchiveParser()).ParseAsync(stream, source, market, sourceStart, cutoff, size, resume, token))
            {
                yield return batch;
                if (batch.SourceRowStart == 2) { cancellation.Cancel(); token.ThrowIfCancellationRequested(); }
            }
        }
    }

    private sealed class LostAckWriterLock(IMarketWriterLock inner) : IMarketWriterLock
    {
        public async Task<IMarketWriterLease> AcquireAsync(ImportRequest market, CancellationToken token) => new Lease(await inner.AcquireAsync(market, token));
        private sealed class Lease(IMarketWriterLease inner) : IMarketWriterLease
        {
            public ICandleStore Candles => inner.Candles;
            public IImportRecoveryStore Recovery { get; } = new LostAcknowledgementStore(inner.Recovery);
            public ISyncProgressStore Sync => inner.Sync;
            public IRepairStore Repair => inner.Repair;
            public CancellationToken OwnershipLost => inner.OwnershipLost;
            public ValueTask DisposeAsync() => inner.DisposeAsync();
        }
    }
}
