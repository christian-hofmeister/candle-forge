using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using CandleForge.Application.Configuration;
using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;
using CandleForge.Application.UseCases;
using CandleForge.Infrastructure.Adapters.Binance;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Xunit;

namespace CandleForge.Tests;

public sealed class ArchiveImportTests
{
    private static readonly DateTimeOffset Start = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private sealed class Clock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }
    private sealed class MissingDownloader(ArchiveAvailability outcome) : IArchiveDownloader
    {
        public List<ArchiveDownloadRequest> Requests { get; } = [];
        public Task<ArchiveDownloadResult> DownloadAsync(ArchiveDownloadRequest request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Requests.Add(request);
            return Task.FromResult(new ArchiveDownloadResult(outcome, null));
        }
    }

    [Fact]
    public async Task DefaultRangeIsThePreviousFullUtcMonthAndMissingIsUnresolved()
    {
        var clock = new Clock(Start.AddMonths(2).AddDays(14));
        var downloader = new MissingDownloader(ArchiveAvailability.Missing);
        var writerLock = new TestWriterLock();
        var result = await Importer(clock, downloader, writerLock).ExecuteAsync("ETHUSDT", null, null, default);
        var request = Assert.Single(downloader.Requests);
        Assert.Equal(Start.AddMonths(1), request.Market.Start);
        Assert.Equal(Start.AddMonths(2), request.Market.End);
        Assert.Contains("/monthly/", request.Origin.AbsoluteUri);
        Assert.Equal(3, result.ExitCode);
        Assert.False(result.NoNewData);
        Assert.Equal(1, writerLock.Acquisitions);
        Assert.Equal(1, writerLock.Releases);
    }

    [Theory]
    [InlineData("future")]
    [InlineData("unaligned")]
    [InlineData("range")]
    [InlineData("symbol")]
    [InlineData("batch")]
    [InlineData("archive-limit")]
    public async Task RejectsInvalidRequestsBeforeLockingOrDownloading(string kind)
    {
        var clock = new Clock(Start.AddDays(3));
        var downloader = new MissingDownloader(ArchiveAvailability.Missing);
        var writerLock = new TestWriterLock();
        var options = new ArchiveImportOptions();
        if (kind == "batch") options.ParserBatchSize = 1001;
        if (kind == "archive-limit") options.MaxArchives = 1;
        var start = kind == "unaligned" ? Start.AddSeconds(1) : Start;
        var end = kind switch { "future" => Start.AddDays(4), "range" => Start, "archive-limit" => Start.AddDays(2), _ => Start.AddMinutes(2) };
        await Assert.ThrowsAsync<ArgumentException>(() => Importer(clock, downloader, writerLock, options)
            .ExecuteAsync(kind == "symbol" ? "BTC-EUR" : "BTCUSDT", start, end, default));
        Assert.Equal(0, writerLock.Acquisitions);
        Assert.Empty(downloader.Requests);
    }

    [Fact]
    public async Task DailyUnpublishedOutcomesRemainDistinctAndReleaseTheLease()
    {
        var clock = new Clock(Start.AddDays(2));
        var downloader = new MissingDownloader(ArchiveAvailability.NotYetPublished);
        var writerLock = new TestWriterLock();
        var result = await Importer(clock, downloader, writerLock).ExecuteAsync("BTCUSDT", Start, Start.AddDays(2), default);
        Assert.Equal(2, result.UnpublishedArchives);
        Assert.Equal(0, result.MissingArchives);
        Assert.Equal(3, result.ExitCode);
        Assert.Equal(1, writerLock.Releases);
    }

    [Fact]
    public async Task DefaultBatchSizeAdaptsToSmallerPersistenceLimits()
    {
        var clock = new Clock(Start.AddMonths(2));
        var downloader = new MissingDownloader(ArchiveAvailability.Missing);
        var limits = Options.Create(new ArchivePersistenceOptions { MaxCandlesPerPage = 1, MaxSourceBatchRecords = 1 });
        var importer = new ImportBinanceArchives(new BinanceArchivePlanner(clock), downloader, new BinanceArchiveParser(),
            new TestWriterLock(), new(limits), clock, Options.Create(new ArchiveImportOptions()), limits, NullLogger<ImportBinanceArchives>.Instance);
        Assert.Equal(3, (await importer.ExecuteAsync("BTCUSDT", Start, Start.AddMinutes(1), default)).ExitCode);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    public async Task ParserResumesAtAnyRecordOffsetWithDuplicateContext(int resume)
    {
        using var stream = ResumeZip();
        var market = new ImportRequest("BTCUSDT", 60, Start, Start.AddMinutes(4), MarketProviders.BinanceSpot);
        var batches = new List<ArchiveCandleBatch>();
        await foreach (var batch in new BinanceArchiveParser().ParseAsync(stream, "fixture.zip", market,
            BinanceArchiveTimestampUnit.Microseconds, Start.AddDays(1), 3, resumeSourceRow: resume)) batches.Add(batch);
        Assert.Equal(resume, batches[0].SourceRowStart);
        Assert.Equal(5, batches[^1].SourceRowEnd);
        Assert.True(batches[^1].IsFinal);
        var expected = new[] { (0, 0), (1, 1), (3, 2), (4, 3) }.Where(value => value.Item1 >= resume).Select(value => Start.AddMinutes(value.Item2));
        Assert.Equal(expected, batches.SelectMany(batch => batch.Candles).Select(candle => candle.OpenTime));
    }

    [Fact]
    public async Task ParserRejectsCheckpointPastEofAndStillValidatesSkippedPrefix()
    {
        using var stream = ResumeZip();
        var request = new ImportRequest("BTCUSDT", 60, Start, Start.AddMinutes(4), MarketProviders.BinanceSpot);
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await foreach (var _ in new BinanceArchiveParser().ParseAsync(stream, "fixture.zip", request,
                BinanceArchiveTimestampUnit.Microseconds, Start.AddDays(1), resumeSourceRow: 6)) { }
        });
        using var invalid = ResumeZip(invalidPrefix: true);
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await foreach (var _ in new BinanceArchiveParser().ParseAsync(invalid, "fixture.zip", request,
                BinanceArchiveTimestampUnit.Microseconds, Start.AddDays(1), resumeSourceRow: 2)) { }
        });
    }

    [Fact]
    public void ExitCodesAndOptionsDoNotClaimVerifiedCoverage()
    {
        Assert.Equal(0, new ArchiveImportResult(0, 1, 0, 0, 0, 0).ExitCode);
        Assert.True(new ArchiveImportResult(0, 1, 0, 0, 0, 0).NoNewData);
        Assert.Equal(3, new ArchiveImportResult(1, 0, 0, 0, 2, 1).ExitCode);
        Assert.False(new ArchiveImportOptions { ParserBatchSize = 0 }.IsValid());
        Assert.False(new ArchiveImportOptions { StartUtc = Start.AddSeconds(1) }.IsValid());
        Assert.False(new MarketWriterLockOptions { AcquireTimeout = TimeSpan.Zero }.IsValid());
    }

    [Fact]
    public async Task CliHelpAndInvalidBinanceArgumentsDoNotRequireDatabaseAccess()
    {
        var help = await RunCli("--help");
        Assert.Equal(0, help.Exit);
        Assert.Contains("import-archive SYMBOL", help.Output);
        var invalid = await RunCli("import", "BTCUSDT", "300", "2025-01-01T00:00:00Z", "2025-01-02T00:00:00Z", "--provider", "binance-spot");
        Assert.Equal(1, invalid.Exit);
        Assert.Contains("ArgumentException", invalid.Error);
        var syntax = await RunCli("import-archive", "BTCUSDT", "extra");
        Assert.Equal(1, syntax.Exit);
        Assert.Contains("ArgumentException", syntax.Error);
    }

    [Fact]
    public async Task SeriesHelpAndInvalidArgumentsDoNotRequireDatabaseAccess()
    {
        var help = await RunCli("series", "--help");
        Assert.Equal(0, help.Exit);
        Assert.Contains("series onboard SYMBOL", help.Output);
        var missingEvidence = await RunCli("series", "add", "BTCUSDT", "--start", "2025-01-01T00:00:00Z");
        Assert.Equal(1, missingEvidence.Exit);
        Assert.Contains("--listed-at", missingEvidence.Error);
        var invalidProvider = await RunCli("series", "show", "BTCUSDT", "--provider", "coinbase-advanced");
        Assert.Equal(1, invalidProvider.Exit);
        Assert.Contains("Binance Spot one-minute", invalidProvider.Error);
        var invalidOption = await RunCli("series", "list", "--enable");
        Assert.Equal(1, invalidOption.Exit);
        Assert.Contains("series --help", invalidOption.Error);
        var duplicate = await RunCli("series", "configure", "BTCUSDT", "--sync", "true", "--sync", "false");
        Assert.Equal(1, duplicate.Exit);
        Assert.Contains("unique named option", duplicate.Error);
    }

    [Theory]
    [InlineData("Multiplexing=true")]
    [InlineData("Multiplexing=false")]
    [InlineData("Write Coalescing Buffer Threshold Bytes=8192")]
    public void DataSourceRejectsRemovedMultiplexingSettingsBeforeOpeningAConnection(string setting)
    {
        // Npgsql 11 rejects the removed options while constructing the data source.
        Assert.Throws<ArgumentException>(() =>
        {
            using var source = NpgsqlDataSource.Create($"Host=127.0.0.1;Port=1;Username=test;Password=test;{setting}");
        });
    }

    private static async Task<(int Exit, string Output, string Error)> RunCli(params string[] arguments)
    {
        var info = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        info.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "TestWorker", "CandleForge.dll"));
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        info.Environment["Database__ConnectionString"] = "intentionally-invalid";
        info.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        info.Environment["DOTNET_NOLOGO"] = "1";
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start CLI fixture.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15)); }
        catch { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); throw; }
        return (process.ExitCode, await output, await error);
    }

    internal static MemoryStream ResumeZip(bool invalidPrefix = false, bool changedValues = false,
        bool differentMetadata = false, DateTimeOffset? epoch = null)
    {
        var basis = epoch ?? Start;
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            var entry = zip.CreateEntry("fixture.csv");
            entry.LastWriteTime = basis.AddDays(differentMetadata ? 1 : 0);
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            foreach (var minute in new[] { 0, 1, 1, 2, 3 })
            {
                var open = basis.AddMinutes(minute).ToUnixTimeMilliseconds() * 1000;
                var price = invalidPrefix && minute == 0 ? "0" : changedValues ? "1.1" : "1";
                writer.Write(FormattableString.Invariant($"{open},{price},2,1,1.5,0,{open + 60_000_000 - 1},0,0,0,0,0\n"));
            }
        }
        stream.Position = 0;
        return stream;
    }

    private static ImportBinanceArchives Importer(TimeProvider clock, IArchiveDownloader downloader, IMarketWriterLock writerLock, ArchiveImportOptions? options = null)
    {
        var limits = Options.Create(new ArchivePersistenceOptions());
        return new(new BinanceArchivePlanner(clock), downloader, new BinanceArchiveParser(), writerLock, new(limits), clock,
            Options.Create(options ?? new()), limits, NullLogger<ImportBinanceArchives>.Instance);
    }
}
