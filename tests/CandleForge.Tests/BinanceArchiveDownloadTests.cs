using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;
using CandleForge.Infrastructure.Adapters.Binance;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace CandleForge.Tests;

public sealed class BinanceArchiveDownloadTests
{
    private static readonly DateTimeOffset Start = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static ImportRequest Market(DateTimeOffset? start = null, DateTimeOffset? end = null, string instrument = "BTCUSDT") =>
        new(instrument, 60, start ?? Start, end ?? Start.AddMinutes(1), MarketProviders.BinanceSpot);

    [Fact]
    public void PlansMonthlyHistoryAndDailyTailWithoutOverlappingSelectedRanges()
    {
        var clock = new ManualTime(Start.AddMonths(1).AddDays(9));
        var start = Start.AddDays(14).AddHours(12);
        var end = Start.AddMonths(1).AddDays(2).AddHours(1);
        var plan = new BinanceArchivePlanner(clock).Plan(Market(start, end, "ETHUSDT")).ToArray();
        Assert.Equal(4, plan.Length);
        Assert.Equal("https://data.binance.vision/data/spot/monthly/klines/ETHUSDT/1m/ETHUSDT-1m-2025-01.zip", plan[0].Origin.AbsoluteUri);
        Assert.Equal(Start, plan[0].SourceStart);
        Assert.Equal(start, plan[0].Market.Start);
        Assert.Equal(Start.AddMonths(1), plan[0].Market.End);
        Assert.EndsWith("/daily/klines/ETHUSDT/1m/ETHUSDT-1m-2025-02-01.zip", plan[1].Origin.AbsoluteUri);
        for (var index = 1; index < plan.Length; index++) Assert.Equal(plan[index - 1].Market.End, plan[index].Market.Start);
        Assert.Equal(end, plan[^1].Market.End);
        Assert.Equal(Start.AddMonths(1).AddDays(3), plan[^1].SourceEnd);
    }

    [Fact]
    public void UsesDailyFilesDuringMonthlyPublicationWindowAndCapturesPlanningTimeOnce()
    {
        var clock = new ManualTime(new(2025, 2, 3, 12, 0, 0, TimeSpan.Zero));
        var planner = new BinanceArchivePlanner(clock);
        var plan = planner.Plan(Market(Start.AddDays(30), Start.AddMonths(1)));
        clock.Advance(TimeSpan.FromDays(1));
        Assert.Contains("/daily/", Assert.Single(plan).Origin.AbsoluteUri);
        Assert.Contains("/monthly/", Assert.Single(planner.Plan(Market(Start.AddDays(30), Start.AddMonths(1)))).Origin.AbsoluteUri);
    }

    [Fact]
    public void PlansLeapDayAndYearBoundaryWithExactUtcRanges()
    {
        var clock = new ManualTime(Start.AddYears(1));
        var planner = new BinanceArchivePlanner(clock);
        var february = new DateTimeOffset(2024, 2, 1, 0, 0, 0, TimeSpan.Zero);
        Assert.Equal(february.AddDays(29), Assert.Single(planner.Plan(Market(february, february.AddMonths(1)))).SourceEnd);
        var december = Start.AddDays(-1);
        var plan = planner.Plan(Market(december, Start.AddMinutes(1))).ToArray();
        Assert.Equal(2, plan.Length);
        Assert.Equal(Start, plan[0].SourceEnd);
        Assert.Equal(Start, plan[1].SourceStart);
    }

    [Fact]
    public void RejectsUnsupportedPlanningRequests()
    {
        var planner = new BinanceArchivePlanner(new ManualTime(Start));
        Assert.Throws<ArgumentException>(() => planner.Plan(new("BTC-EUR", 60, Start, Start.AddMinutes(1))));
        Assert.Throws<ArgumentException>(() => planner.Plan(new("BTCUSDT", 300, Start, Start.AddMinutes(5), MarketProviders.BinanceSpot)));
    }

    [Fact]
    public async Task DownloadsVerifiesAndHandsReadOnlySeekableFileToParser()
    {
        using var fixture = new Fixture();
        var result = await fixture.Downloader.DownloadAsync(fixture.Request, default);
        Assert.Equal(ArchiveAvailability.Available, result.Availability);
        await using var artifact = Assert.IsAssignableFrom<IArchiveArtifact>(result.Artifact);
        Assert.Equal(Hash(fixture.Bytes), artifact.Source.ContentSha256);
        Assert.Equal(artifact.Source.ContentSha256, artifact.Source.PublishedSha256);
        Assert.Equal("Published", artifact.Source.ChecksumStatus);
        Assert.Equal(fixture.Request.Origin.AbsoluteUri, artifact.Source.Origin);
        Assert.True(artifact.Content.CanSeek);
        Assert.True(artifact.Content.CanRead);
        Assert.False(artifact.Content.CanWrite);
        Assert.Equal(0, artifact.Content.Position);
        Assert.Throws<NotSupportedException>(() => artifact.Content.WriteByte(0));
        var batches = new List<ArchiveCandleBatch>();
        await foreach (var batch in new BinanceArchiveParser().ParseAsync(artifact.Content, artifact.Source.Origin,
            fixture.Request.Market, BinanceArchiveTimestampUnit.Microseconds, Start.AddDays(1))) batches.Add(batch);
        Assert.Equal(Start, Assert.Single(Assert.Single(batches).Candles).OpenTime);
        Assert.Equal(2, fixture.Handler.Requests.Count);
        Assert.Equal(fixture.Request.Origin + ".CHECKSUM", fixture.Handler.Requests[1].AbsoluteUri);
        Assert.All(fixture.Handler.CacheControls, cache => Assert.Equal("no-store, no-cache", cache));
        await artifact.DisposeAsync();
        Assert.Empty(Directory.GetFiles(fixture.DirectoryPath));
    }

    [Fact]
    public async Task AcceptsSha256sumBinaryMarkerUppercaseHashAndCrLf()
    {
        using var fixture = new Fixture();
        fixture.ChecksumText = Hash(fixture.Bytes).ToUpperInvariant() + " *" + fixture.Filename + "\r\n";
        var result = await fixture.Downloader.DownloadAsync(fixture.Request, default);
        await using var artifact = result.Artifact!;
        Assert.Equal(Hash(fixture.Bytes), artifact.Source.PublishedSha256);
    }

    [Theory]
    [InlineData("wrong-hash")]
    [InlineData("malformed")]
    [InlineData("wrong-filename")]
    [InlineData("multiple-lines")]
    [InlineData("oversized")]
    public async Task RejectsInvalidPublishedChecksumsAndCleansFiles(string kind)
    {
        using var fixture = new Fixture();
        fixture.ChecksumText = kind switch
        {
            "wrong-hash" => new string('0', 64) + "  " + fixture.Filename,
            "wrong-filename" => Hash(fixture.Bytes) + "  other.zip",
            "multiple-lines" => fixture.ValidChecksum + "\n" + fixture.ValidChecksum,
            "oversized" => new string('a', 4097),
            _ => "invalid"
        };
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Downloader.DownloadAsync(fixture.Request, default));
        Assert.Contains("binance-spot BTCUSDT 60s", error.Message);
        Assert.Contains(fixture.Request.Origin.AbsoluteUri, error.Message);
        Assert.Empty(Directory.GetFiles(fixture.DirectoryPath));
        Assert.Equal(2, fixture.Handler.Requests.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingChecksumRequiresExplicitOptInAndRetainsUnavailableMetadata(bool allow)
    {
        using var fixture = new Fixture(options => options.AllowUnavailableChecksum = allow);
        fixture.ChecksumStatus = HttpStatusCode.NotFound;
        if (!allow)
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Downloader.DownloadAsync(fixture.Request, default));
            Assert.Empty(Directory.GetFiles(fixture.DirectoryPath));
            return;
        }
        var result = await fixture.Downloader.DownloadAsync(fixture.Request, default);
        await using var artifact = result.Artifact!;
        Assert.Equal("Unavailable", artifact.Source.ChecksumStatus);
        Assert.Null(artifact.Source.PublishedSha256);
        Assert.Equal(Hash(fixture.Bytes), artifact.Source.ContentSha256);
    }

    [Theory]
    [InlineData(1, ArchiveAvailability.NotYetPublished)]
    [InlineData(2, ArchiveAvailability.Missing)]
    public async Task Archive404DistinguishesPublicationWindowWithoutClaimingNoTradingHistory(int days, ArchiveAvailability expected)
    {
        using var fixture = new Fixture(now: Start.AddDays(days).AddHours(1));
        fixture.ArchiveStatus = HttpStatusCode.NotFound;
        var result = await fixture.Downloader.DownloadAsync(fixture.Request, default);
        Assert.Equal(expected, result.Availability);
        Assert.NotEqual(ArchiveAvailability.ConfirmedNoTradingHistory, result.Availability);
        Assert.Null(result.Artifact);
        Assert.Single(fixture.Handler.Requests);
        Assert.Empty(Directory.GetFiles(fixture.DirectoryPath));
    }

    [Fact]
    public async Task UnfinishedSourceIsNotRequested()
    {
        using var fixture = new Fixture(now: Start.AddHours(12));
        var result = await fixture.Downloader.DownloadAsync(fixture.Request, default);
        Assert.Equal(ArchiveAvailability.NotYetPublished, result.Availability);
        Assert.Empty(fixture.Handler.Requests);
        Assert.Empty(Directory.GetFiles(fixture.DirectoryPath));
    }

    [Fact]
    public async Task ChangedContentAtSameUrlIsDownloadedAgainAndGetsNewIdentity()
    {
        using var fixture = new Fixture();
        var first = await fixture.Downloader.DownloadAsync(fixture.Request, default);
        var source = first.Artifact!.Source;
        await first.Artifact.DisposeAsync();
        fixture.Bytes = Zip("1.5");
        var second = await fixture.Downloader.DownloadAsync(fixture.Request, default);
        await using var artifact = second.Artifact!;
        Assert.Equal(source.Origin, artifact.Source.Origin);
        Assert.NotEqual(source.ContentSha256, artifact.Source.ContentSha256);
        Assert.Equal(4, fixture.Handler.Requests.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EnforcesArchiveSizeWithAndWithoutContentLength(bool declared)
    {
        using var fixture = new Fixture(options => options.MaxArchiveBytes = 10);
        if (!declared) fixture.Handler.Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StreamContent(new ChunkedStream(fixture.Bytes, 3)) });
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Downloader.DownloadAsync(fixture.Request, default));
        Assert.Single(fixture.Handler.Requests);
        Assert.Empty(Directory.GetFiles(fixture.DirectoryPath));
    }

    [Fact]
    public async Task StorageReservationIncludesOutstandingArtifactsAndIsReleasedOnDisposal()
    {
        using var fixture = new Fixture(options => options.MaxStorageBytes = options.MaxArchiveBytes);
        var first = await fixture.Downloader.DownloadAsync(fixture.Request, default);
        await Assert.ThrowsAsync<IOException>(() => fixture.Downloader.DownloadAsync(fixture.Request, default));
        Assert.Equal(2, fixture.Handler.Requests.Count);
        await first.Artifact!.DisposeAsync();
        await first.Artifact.DisposeAsync();
        var next = await fixture.Downloader.DownloadAsync(fixture.Request, default);
        await next.Artifact!.DisposeAsync();
        Assert.Empty(Directory.GetFiles(fixture.DirectoryPath));
    }

    [Fact]
    public async Task RetriesPartialBodiesFromZeroAndDoesNotReusePartialData()
    {
        using var fixture = new Fixture();
        var calls = 0;
        fixture.Handler.Respond = (request, _) => Task.FromResult(++calls == 1
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new ChunkedStream(fixture.Bytes, 7, failAfterFirst: true)) }
            : fixture.Response(request));
        var result = await fixture.Downloader.DownloadAsync(fixture.Request, default);
        await using var artifact = result.Artifact!;
        using var bytes = new MemoryStream();
        await artifact.Content.CopyToAsync(bytes);
        Assert.Equal(fixture.Bytes, bytes.ToArray());
        Assert.Equal(3, fixture.Handler.Requests.Count);
    }

    [Theory]
    [InlineData(429)]
    [InlineData(418)]
    [InlineData(503)]
    public async Task RetriesTransientResponsesAndBoundsAttempts(int status)
    {
        using var fixture = new Fixture();
        fixture.ArchiveStatus = (HttpStatusCode)status;
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => fixture.Downloader.DownloadAsync(fixture.Request, default));
        Assert.Contains("exhausted 3 attempts", error.Message);
        Assert.Equal(3, fixture.Handler.Requests.Count);
        Assert.Empty(Directory.GetFiles(fixture.DirectoryPath));
    }

    [Fact]
    public async Task RetriesNetworkFailures()
    {
        using var fixture = new Fixture();
        fixture.Handler.Respond = (_, _) => throw new HttpRequestException("connection interrupted");
        await Assert.ThrowsAsync<HttpRequestException>(() => fixture.Downloader.DownloadAsync(fixture.Request, default));
        Assert.Equal(3, fixture.Handler.Requests.Count);
        Assert.Empty(Directory.GetFiles(fixture.DirectoryPath));
    }

    [Theory]
    [InlineData(400)]
    [InlineData(403)]
    [InlineData(206)]
    [InlineData(302)]
    public async Task DoesNotRetryPermanentUnexpectedStatuses(int status)
    {
        using var fixture = new Fixture();
        fixture.ArchiveStatus = (HttpStatusCode)status;
        await Assert.ThrowsAsync<HttpRequestException>(() => fixture.Downloader.DownloadAsync(fixture.Request, default));
        Assert.Single(fixture.Handler.Requests);
        Assert.Empty(Directory.GetFiles(fixture.DirectoryPath));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HonorsRetryAfterDeltaAndDate(bool date)
    {
        using var fixture = new Fixture(options => options.MaxRetryDelay = TimeSpan.FromSeconds(30));
        var calls = 0;
        fixture.Handler.Respond = (request, _) =>
        {
            if (++calls != 1) return Task.FromResult(fixture.Response(request));
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = date ? new RetryConditionHeaderValue(fixture.Clock.GetUtcNow().AddSeconds(10))
                : new RetryConditionHeaderValue(TimeSpan.FromSeconds(10));
            return Task.FromResult(response);
        };
        var pending = fixture.Downloader.DownloadAsync(fixture.Request, default);
        Assert.False(pending.IsCompleted);
        fixture.Clock.Advance(TimeSpan.FromSeconds(9));
        Assert.Single(fixture.Handler.Requests);
        fixture.Clock.Advance(TimeSpan.FromSeconds(1));
        var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        await result.Artifact!.DisposeAsync();
        Assert.Equal(3, fixture.Handler.Requests.Count);
    }

    [Fact]
    public async Task LongRetryAfterFailsInsteadOfRetryingTooEarly()
    {
        using var fixture = new Fixture();
        fixture.Handler.Respond = (_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new(TimeSpan.FromHours(1));
            return Task.FromResult(response);
        };
        await Assert.ThrowsAsync<HttpRequestException>(() => fixture.Downloader.DownloadAsync(fixture.Request, default));
        Assert.Single(fixture.Handler.Requests);
    }

    [Fact]
    public async Task CancellationDuringRetryDelayCleansFiles()
    {
        using var fixture = new Fixture(options => { options.BaseRetryDelay = TimeSpan.FromSeconds(10); options.MaxRetryDelay = TimeSpan.FromSeconds(30); });
        fixture.ArchiveStatus = HttpStatusCode.ServiceUnavailable;
        using var cancellation = new CancellationTokenSource();
        var pending = fixture.Downloader.DownloadAsync(fixture.Request, cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Single(fixture.Handler.Requests);
        Assert.Empty(Directory.GetFiles(fixture.DirectoryPath));
    }

    [Fact]
    public async Task CancellationDuringBodyAndBeforeRequestCleansFiles()
    {
        using var fixture = new Fixture();
        using var cancellation = new CancellationTokenSource();
        fixture.Handler.Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StreamContent(new ChunkedStream(fixture.Bytes, 7, onFirstRead: cancellation.Cancel)) });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Downloader.DownloadAsync(fixture.Request, cancellation.Token));
        Assert.Empty(Directory.GetFiles(fixture.DirectoryPath));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Downloader.DownloadAsync(fixture.Request, cancellation.Token));
        Assert.Single(fixture.Handler.Requests);
    }

    [Fact]
    public async Task AttemptTimeoutRetriesWithFreshRequest()
    {
        using var fixture = new Fixture(options => options.AttemptTimeout = TimeSpan.FromSeconds(5));
        var calls = 0;
        fixture.Handler.Respond = async (request, token) =>
        {
            if (++calls == 1) await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return fixture.Response(request);
        };
        var pending = fixture.Downloader.DownloadAsync(fixture.Request, default);
        fixture.Clock.Advance(TimeSpan.FromSeconds(5));
        var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        await result.Artifact!.DisposeAsync();
        Assert.Equal(3, fixture.Handler.Requests.Count);
    }

    [Fact]
    public async Task RejectsNonCanonicalOriginBeforeHttpAccess()
    {
        using var fixture = new Fixture();
        var request = new ArchiveDownloadRequest(fixture.Request.Market, new Uri("https://example.test/archive.zip"),
            fixture.Request.SourceStart, fixture.Request.SourceEnd, fixture.Request.PublicationWindowEnd);
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Downloader.DownloadAsync(request, default));
        Assert.Empty(fixture.Handler.Requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TruncatedArchiveOrChecksumLengthIsRetriedButNeverReturned(bool checksum)
    {
        using var fixture = new Fixture();
        fixture.Handler.Respond = (request, _) =>
        {
            var response = fixture.Response(request);
            if (request.RequestUri!.AbsolutePath.EndsWith(".CHECKSUM", StringComparison.Ordinal) == checksum)
                response.Content.Headers.ContentLength = response.Content.Headers.ContentLength!.Value + 1;
            return Task.FromResult(response);
        };
        await Assert.ThrowsAsync<HttpRequestException>(() => fixture.Downloader.DownloadAsync(fixture.Request, default));
        Assert.Equal(checksum ? 6 : 3, fixture.Handler.Requests.Count);
        Assert.Empty(Directory.GetFiles(fixture.DirectoryPath));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InvalidZipIsRejectedEvenWhenHashMatchesOrChecksumIsExplicitlyUnavailable(bool published)
    {
        using var fixture = new Fixture(options => options.AllowUnavailableChecksum = !published);
        fixture.Bytes = Encoding.ASCII.GetBytes("not a ZIP archive");
        fixture.ChecksumStatus = published ? HttpStatusCode.OK : HttpStatusCode.NotFound;
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Downloader.DownloadAsync(fixture.Request, default));
        Assert.Empty(Directory.GetFiles(fixture.DirectoryPath));
    }

    [Fact]
    public async Task OversizedChecksumWithoutDeclaredLengthIsBounded()
    {
        using var fixture = new Fixture();
        fixture.Handler.Respond = (request, _) => Task.FromResult(request.RequestUri!.AbsolutePath.EndsWith(".CHECKSUM", StringComparison.Ordinal)
            ? new(HttpStatusCode.OK) { Content = new StreamContent(new ChunkedStream(new byte[5000], 31)) }
            : fixture.Response(request));
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Downloader.DownloadAsync(fixture.Request, default));
        Assert.Empty(Directory.GetFiles(fixture.DirectoryPath));
    }

    [Fact]
    public async Task ChecksumCancellationCleansArchiveAndDoesNotRetry()
    {
        using var fixture = new Fixture();
        using var cancellation = new CancellationTokenSource();
        fixture.Handler.Respond = (request, _) => Task.FromResult(request.RequestUri!.AbsolutePath.EndsWith(".CHECKSUM", StringComparison.Ordinal)
            ? new(HttpStatusCode.OK) { Content = new StreamContent(new ChunkedStream(Encoding.ASCII.GetBytes(fixture.ValidChecksum), 7, onFirstRead: cancellation.Cancel)) }
            : fixture.Response(request));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Downloader.DownloadAsync(fixture.Request, cancellation.Token));
        Assert.Equal(2, fixture.Handler.Requests.Count);
        Assert.Empty(Directory.GetFiles(fixture.DirectoryPath));
    }

    [Fact]
    public async Task ChecksumTransientFailureRetriesWholeArtifactWithinAttemptLimit()
    {
        using var fixture = new Fixture();
        var checksumCalls = 0;
        fixture.Handler.Respond = (request, _) => Task.FromResult(request.RequestUri!.AbsolutePath.EndsWith(".CHECKSUM", StringComparison.Ordinal) && ++checksumCalls == 1
            ? new(HttpStatusCode.ServiceUnavailable) : fixture.Response(request));
        var result = await fixture.Downloader.DownloadAsync(fixture.Request, default);
        await result.Artifact!.DisposeAsync();
        Assert.Equal(4, fixture.Handler.Requests.Count);
        Assert.Equal(4, fixture.Throttle.Costs.Count);
        Assert.All(fixture.Throttle.Costs, cost => Assert.Equal(("BinanceArchives", 1), cost));
        Assert.Equal(4, fixture.Throttle.Releases);
    }

    [Fact]
    public async Task FailedArtifactReleasesStorageReservationForNextAttempt()
    {
        using var fixture = new Fixture(options => options.MaxStorageBytes = options.MaxArchiveBytes);
        fixture.ChecksumText = "malformed";
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Downloader.DownloadAsync(fixture.Request, default));
        fixture.ChecksumText = null;
        var result = await fixture.Downloader.DownloadAsync(fixture.Request, default);
        await result.Artifact!.DisposeAsync();
    }

    [Fact]
    public async Task RejectsUnexpectedHttpContentEncoding()
    {
        using var fixture = new Fixture();
        fixture.Handler.Respond = (request, _) =>
        {
            var response = fixture.Response(request);
            response.Content.Headers.ContentEncoding.Add("gzip");
            return Task.FromResult(response);
        };
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Downloader.DownloadAsync(fixture.Request, default));
        Assert.Single(fixture.Handler.Requests);
    }

    [Fact]
    public void ConfirmedHistoryAbsenceIsDistinctAndAvailableResultsRequireArtifact()
    {
        Assert.NotEqual(ArchiveAvailability.Missing, new ArchiveDownloadResult(ArchiveAvailability.ConfirmedNoTradingHistory, null).Availability);
        Assert.Throws<ArgumentException>(() => new ArchiveDownloadResult(ArchiveAvailability.Available, null));
    }

    [Fact]
    public void RejectsInvalidConfiguration()
    {
        Assert.False(new BinanceArchiveDownloadOptions { TemporaryDirectory = "relative" }.IsValid());
        Assert.False(new BinanceArchiveDownloadOptions { MaxArchiveBytes = 0 }.IsValid());
        Assert.False(new BinanceArchiveDownloadOptions { MaxStorageBytes = 1 }.IsValid());
        Assert.False(new BinanceArchiveDownloadOptions { MaxAttempts = 0 }.IsValid());
        Assert.False(new BinanceArchiveDownloadOptions { AttemptTimeout = TimeSpan.Zero }.IsValid());
        Assert.False(new BinanceArchiveDownloadOptions { BaseRetryDelay = TimeSpan.FromSeconds(-1) }.IsValid());
    }

    private static byte[] Zip(string open = "1")
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            var entry = zip.CreateEntry("BTCUSDT-1m-2025-01-01.csv");
            entry.LastWriteTime = Start;
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write($"1735689600000000,{open},2,1,1.5,0,1735689659999999,0,0,0,0,0\n");
        }
        return stream.ToArray();
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private sealed class Fixture : IDisposable
    {
        public string DirectoryPath { get; } = Path.Combine(AppContext.BaseDirectory, "archive-tests", Guid.NewGuid().ToString("N"));
        public byte[] Bytes { get; set; } = Zip();
        public string? ChecksumText { get; set; }
        public HttpStatusCode ArchiveStatus { get; set; } = HttpStatusCode.OK;
        public HttpStatusCode ChecksumStatus { get; set; } = HttpStatusCode.OK;
        public string Filename => Path.GetFileName(Request.Origin.AbsolutePath);
        public string ValidChecksum => Hash(Bytes) + "  " + Filename + "\n";
        public ArchiveDownloadRequest Request { get; }
        public ManualTime Clock { get; }
        public Handler Handler { get; }
        public BinanceArchiveDownloader Downloader { get; }
        public RestSyncTests.RecordingThrottle Throttle { get; } = new();
        private readonly HttpClient client;

        public Fixture(Action<BinanceArchiveDownloadOptions>? configure = null, DateTimeOffset? now = null)
        {
            Directory.CreateDirectory(DirectoryPath);
            Clock = new(now ?? Start.AddDays(3));
            Request = new BinanceArchivePlanner(Clock).Plan(Market()).Single();
            Handler = new() { Respond = (request, _) => Task.FromResult(Response(request)) };
            client = RestSyncTests.ThrottledClient("BinanceArchives", Throttle, Handler);
            var options = new BinanceArchiveDownloadOptions { TemporaryDirectory = DirectoryPath, MaxAttempts = 3, BaseRetryDelay = TimeSpan.Zero };
            configure?.Invoke(options);
            var settings = Options.Create(options);
            Downloader = new(client, Clock, new ArchiveTemporaryStorage(settings), settings, NullLogger<BinanceArchiveDownloader>.Instance);
        }

        public HttpResponseMessage Response(HttpRequestMessage request) => request.RequestUri!.AbsolutePath.EndsWith(".CHECKSUM", StringComparison.Ordinal)
            ? new(ChecksumStatus) { Content = new StringContent(ChecksumText ?? ValidChecksum) }
            : new(ArchiveStatus) { Content = new ByteArrayContent(Bytes) };

        public void Dispose()
        {
            client.Dispose();
            Assert.Empty(Directory.GetFiles(DirectoryPath));
            Directory.Delete(DirectoryPath);
        }
    }

    private sealed class Handler : HttpMessageHandler
    {
        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Respond { get; set; } = null!;
        public List<Uri> Requests { get; } = [];
        public List<string> CacheControls { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            CacheControls.Add(request.Headers.CacheControl!.ToString());
            return Respond(request, cancellationToken);
        }
    }

    private sealed class ChunkedStream(byte[] bytes, int chunkSize, bool failAfterFirst = false, Action? onFirstRead = null) : Stream
    {
        private int position;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (position > 0 && failAfterFirst) throw new IOException("Simulated partial response.");
            var count = Math.Min(Math.Min(chunkSize, buffer.Length), bytes.Length - position);
            bytes.AsMemory(position, count).CopyTo(buffer);
            if (position == 0) onFirstRead?.Invoke();
            position += count;
            return ValueTask.FromResult(count);
        }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class ManualTime(DateTimeOffset now) : TimeProvider
    {
        private readonly List<ManualTimer> timers = [];
        public override DateTimeOffset GetUtcNow() => now;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(callback, state, now + dueTime);
            timers.Add(timer);
            return timer;
        }
        public void Advance(TimeSpan duration)
        {
            now += duration;
            foreach (var timer in timers.ToArray()) timer.Fire(now);
        }
        private sealed class ManualTimer(TimerCallback callback, object? state, DateTimeOffset due) : ITimer
        {
            private bool disposed;
            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
            public void Dispose() => disposed = true;
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
            public void Fire(DateTimeOffset current)
            {
                if (disposed || due > current) return;
                disposed = true;
                callback(state);
            }
        }
    }
}
