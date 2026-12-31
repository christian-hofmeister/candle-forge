using System.Net;
using System.Text.Json;
using CandleForge.Application.Configuration;
using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;
using CandleForge.Infrastructure.Adapters;
using CandleForge.Infrastructure.Adapters.Binance;
using CandleForge.Infrastructure.Adapters.Coinbase;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace CandleForge.Tests;

public sealed class RestSyncTests
{
    internal static readonly DateTimeOffset Start = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
    internal static object[] Row(int minute, string open = "1.5") =>
        [Start.AddMinutes(minute).ToUnixTimeMilliseconds(), open, "2", "1", "1.5", "0",
            Start.AddMinutes(minute + 1).ToUnixTimeMilliseconds() - 1, "0", 0, "0", "0", "0"];
    internal static ImportRequest Market(int start, int end) => new("BTCUSDT", 60, Start.AddMinutes(start), Start.AddMinutes(end), MarketProviders.BinanceSpot);

    [Fact]
    public async Task RestUsesExplicitMillisecondsInclusiveEndAndFiltersBoundaryOverlapAndFormingCandle()
    {
        var handler = new Stub(_ => Json(new[] { Row(-1), Row(0), Row(0), Row(1), Row(2) }));
        using var client = new HttpClient(handler);
        var clock = new Clock(Start.AddMinutes(2).AddSeconds(30));
        var page = await new BinanceRestCandleSource(client, clock, Options.Create(new RestSyncOptions())).FetchAsync(Market(0, 2), default);
        Assert.Equal(2, page.Candles.Count);
        Assert.Equal(0m, page.Candles[0].Volume);
        Assert.Contains("endTime=" + (Start.AddMinutes(2).ToUnixTimeMilliseconds() - 1), handler.Requests.Single().Query);
        Assert.Contains("limit=1000", handler.Requests.Single().Query);
        Assert.Equal("MILLISECOND", handler.TimeUnit);
        Assert.Equal(64, page.ResponseSha256.Length);
        Assert.Equal(clock.Now, page.ObservedAt);
    }

    [Fact]
    public async Task MaximumPageIsBoundedToOneThousandRecords()
    {
        var handler = new Stub(_ => Json(Enumerable.Range(0, 1000).Select(i => Row(i)).ToArray()));
        using var client = new HttpClient(handler);
        var adapter = new BinanceRestCandleSource(client, new Clock(Start.AddDays(1)), Options.Create(new RestSyncOptions()));
        Assert.Equal(1000, (await adapter.FetchAsync(Market(0, 1000), default)).Candles.Count);
        await Assert.ThrowsAsync<ArgumentException>(() => adapter.FetchAsync(Market(0, 1001), default));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task AnomalyRepairKeepsValidRestCandlesAndLeavesIrregularIntervalsAbsent()
    {
        var shortRow = Row(0);
        shortRow[6] = Start.AddSeconds(20).ToUnixTimeMilliseconds();
        var shifted = Row(1);
        shifted[0] = Start.AddMinutes(1).AddSeconds(20).ToUnixTimeMilliseconds();
        shifted[6] = Start.AddMinutes(2).AddSeconds(20).ToUnixTimeMilliseconds() - 1;
        using var client = new HttpClient(new Stub(_ => Json(new[] { shortRow, shifted, Row(2) })));
        var adapter = new BinanceRestCandleSource(client, new Clock(Start.AddDays(1)), Options.Create(new RestSyncOptions()));
        var result = await adapter.FetchForAnomalyRepairAsync(Market(0, 3), default);
        Assert.Equal(Start.AddMinutes(2), Assert.Single(result.Candles).OpenTime);
        await Assert.ThrowsAsync<InvalidDataException>(() => adapter.FetchAsync(Market(0, 3), default));
    }

    [Fact]
    public async Task AnomalyRepairStillRejectsConflictingRestDuplicates()
    {
        var shortRow = Row(0);
        shortRow[6] = Start.AddSeconds(20).ToUnixTimeMilliseconds();
        using var client = new HttpClient(new Stub(_ => Json(new[] { shortRow, Row(0) })));
        var adapter = new BinanceRestCandleSource(client, new Clock(Start.AddDays(1)), Options.Create(new RestSyncOptions()));
        await Assert.ThrowsAsync<InvalidDataException>(() => adapter.FetchForAnomalyRepairAsync(Market(0, 1), default));
    }

    [Theory]
    [InlineData("shape")]
    [InlineData("too-many")]
    [InlineData("fields")]
    [InlineData("microseconds")]
    [InlineData("close-time")]
    [InlineData("unaligned")]
    [InlineData("order")]
    [InlineData("conflict")]
    [InlineData("price")]
    [InlineData("negative-volume")]
    [InlineData("huge-body")]
    [InlineData("precision")]
    [InlineData("trades")]
    [InlineData("duplicate-metadata")]
    public async Task RejectsInvalidResponseBeforeReturningAnyPage(string defect)
    {
        var row = Row(0);
        object payload = new[] { row };
        switch (defect)
        {
            case "shape": payload = new { error = "bad" }; break;
            case "too-many": payload = Enumerable.Range(0, 1001).Select(i => Row(i)).ToArray(); break;
            case "fields": payload = new[] { row[..6] }; break;
            case "microseconds": row[0] = Start.ToUnixTimeMilliseconds() * 1000; break;
            case "close-time": row[6] = Start.AddMinutes(1).ToUnixTimeMilliseconds(); break;
            case "unaligned": row[0] = Start.AddSeconds(1).ToUnixTimeMilliseconds(); break;
            case "order": payload = new[] { Row(1), Row(0) }; break;
            case "conflict": payload = new[] { row, Row(0, "1.6") }; break;
            case "price": row[1] = "3"; break;
            case "negative-volume": row[5] = "-1"; break;
            case "huge-body": payload = new string('x', 1024 * 1024); break;
            case "precision": row[1] = "1.50000000000000000000000000001"; break;
            case "trades": row[8] = -1; break;
            case "duplicate-metadata": var second = Row(0); second[8] = 1; payload = new[] { row, second }; break;
        }
        using var client = new HttpClient(new Stub(_ => Json(payload)));
        var adapter = new BinanceRestCandleSource(client, new Clock(Start.AddDays(1)), Options.Create(new RestSyncOptions()));
        await Assert.ThrowsAnyAsync<Exception>(() => adapter.FetchAsync(Market(0, 2), default));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task EmptyAndShortResponsesReturnWithoutInventingCandles(int count)
    {
        using var client = new HttpClient(new Stub(_ => Json(Enumerable.Range(0, count).Select(i => Row(i)).ToArray())));
        var page = await new BinanceRestCandleSource(client, new Clock(Start.AddDays(1)), Options.Create(new RestSyncOptions()))
            .FetchAsync(Market(0, 3), default);
        Assert.Equal(count, page.Candles.Count);
    }

    [Theory]
    [InlineData(429)]
    [InlineData(418)]
    [InlineData(503)]
    public async Task EveryRestRetryObtainsPermissionAndPublishesCooldown(int status)
    {
        var throttle = new RecordingThrottle();
        var transport = new Stub(_ => new((HttpStatusCode)status));
        using var client = ThrottledClient("BinanceRest", throttle, transport);
        await Assert.ThrowsAsync<HttpRequestException>(() => new BinanceRestCandleSource(client, TimeProvider.System,
            Options.Create(new RestSyncOptions { MaxAttempts = 3 })).FetchAsync(Market(0, 1), default));
        Assert.Equal(3, throttle.Costs.Count);
        Assert.All(throttle.Costs, c => Assert.Equal(("BinanceRest", 2), c));
        Assert.Equal(3, throttle.Releases);
        Assert.All(throttle.Feedback, f => Assert.True(f.Cooldown > TimeSpan.Zero));
    }

    [Fact]
    public async Task CoinbaseRetryUsesSharedPolicyAndReleasesEachPermit()
    {
        var throttle = new RecordingThrottle();
        var transport = new Stub(n => n == 1 ? new(HttpStatusCode.ServiceUnavailable) : Json(new { candles = Array.Empty<object>() }));
        using var client = ThrottledClient("Coinbase", throttle, transport);
        client.BaseAddress = new("https://api.coinbase.com/");
        var market = new ImportRequest("BTC-EUR", 60, Start, Start.AddMinutes(1));
        await new CoinbaseCandleSource(client, TimeProvider.System).FetchAsync(market, market.Start, market.End, default);
        Assert.Equal(2, throttle.Costs.Count);
        Assert.Equal(2, throttle.Releases);
        Assert.Equal(TimeSpan.FromMilliseconds(250), new ThrottleOptions().Policies["Coinbase"].MinimumInterval);
    }

    [Fact]
    public async Task HttpPermitCoversBodyLifetimeAndReleasesOnEarlyDisposal()
    {
        var throttle = new RecordingThrottle();
        using var client = ThrottledClient("BinanceArchives", throttle, new Stub(_ => new(HttpStatusCode.OK) { Content = new StringContent("body") }));
        using (var response = await client.GetAsync("https://data.binance.vision/test", HttpCompletionOption.ResponseHeadersRead))
        {
            Assert.Equal(0, throttle.Releases);
            await using var body = await response.Content.ReadAsStreamAsync();
            Assert.Equal(0, throttle.Releases);
            var bytes = new byte[10];
            Assert.Equal(4, await body.ReadAsync(bytes));
            Assert.Equal(0, throttle.Releases);
            Assert.Equal(0, await body.ReadAsync(bytes));
            Assert.Equal(1, throttle.Releases);
        }
        using (await client.GetAsync("https://data.binance.vision/test", HttpCompletionOption.ResponseHeadersRead))
            Assert.Equal(1, throttle.Releases);
        Assert.Equal(2, throttle.Releases);
    }

    [Theory]
    [InlineData("120", 120)]
    [InlineData("invalid", 300)]
    [InlineData("-1", 300)]
    public void RetryAfterNeverShortensProviderCooldown(string value, int expectedSeconds)
    {
        using var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        response.Headers.TryAddWithoutValidation("Retry-After", value);
        var feedback = ProviderThrottleHandler.ReadFeedback(response, new ThrottlePolicy(), true, Start);
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), feedback.Cooldown);
    }

    [Fact]
    public void DateRetryAfterAndUsageHeadersNormalizeWithoutResettingOnMalformedUsage()
    {
        var policy = new ThrottleOptions().Policies["BinanceRest"];
        using var response = new HttpResponseMessage((HttpStatusCode)418);
        response.Headers.RetryAfter = new(Start.AddDays(2));
        response.Headers.Add("X-MBX-USED-WEIGHT-1M", "1100");
        var feedback = ProviderThrottleHandler.ReadFeedback(response, policy, true, Start);
        Assert.Equal(TimeSpan.FromDays(2), feedback.Cooldown);
        Assert.Equal(1102, feedback.UsedWeights[60]);
        Assert.Empty(ProviderThrottleHandler.ReadFeedback(response, policy, false, Start).UsedWeights);
        response.Headers.Remove("X-MBX-USED-WEIGHT-1M");
        response.Headers.TryAddWithoutValidation("X-MBX-USED-WEIGHT-1M", ["bad", "20"]);
        Assert.Empty(ProviderThrottleHandler.ReadFeedback(response, policy, true, Start).UsedWeights);
    }

    [Fact]
    public async Task CancellationBeforeAdmissionDispatchesNothing()
    {
        var transport = new Stub(_ => Json(Array.Empty<object>()));
        var throttle = new RecordingThrottle();
        using var client = ThrottledClient("BinanceRest", throttle, transport);
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetAsync("https://api.binance.com/", cancel.Token));
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public void PartialThrottleConfigurationPreservesOtherDefaultPoliciesAndCoinbasePacing()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Throttle:Policies:BinanceRest:MinimumInterval"] = "00:00:00.500",
            ["Throttle:Policies:BinanceRest:Windows:0:Capacity"] = "1000"
        }).Build();
        var options = configuration.GetSection("Throttle").Get<ThrottleOptions>()!;
        Assert.True(options.IsValid());
        Assert.Equal(3, options.Policies.Count);
        Assert.Equal(TimeSpan.FromMilliseconds(500), options.Policies["BinanceRest"].MinimumInterval);
        Assert.Equal(1000, options.Policies["BinanceRest"].Windows[0].Capacity);
        Assert.Equal(TimeSpan.FromMilliseconds(250), options.Policies["Coinbase"].MinimumInterval);
    }

    [Fact]
    public void InvalidThrottleAndSyncLimitsAreRejected()
    {
        Assert.False(new RestSyncOptions { BootstrapStart = DateTimeOffset.UnixEpoch.AddMinutes(-1) }.IsValid());
        Assert.False(new RestSyncOptions { OverlapMinutes = 1441 }.IsValid());
        Assert.False(new RestSyncOptions { PageMinutes = 1001 }.IsValid());
        Assert.False(new RestSyncOptions { MaxAttempts = 0 }.IsValid());
        var policies = new ThrottleOptions();
        policies.Policies["BinanceRest"].Windows[0].Capacity = 1;
        Assert.False(policies.IsValid());
        Assert.False(new ThrottlePolicy { Provider = "provider", Service = "service", MaxConcurrency = 0 }.IsValid());
        Assert.False(new ThrottlePolicy { Provider = "provider", Service = "service", MaxWait = TimeSpan.FromMinutes(6) }.IsValid());
    }

    internal static HttpClient ThrottledClient(string policy, IRequestThrottle throttle, HttpMessageHandler transport) =>
        new(new ProviderThrottleHandler(policy, throttle, Options.Create(new ThrottleOptions()), TimeProvider.System) { InnerHandler = transport });
    internal static HttpResponseMessage Json(object payload) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(payload)) };

    internal sealed class Stub(Func<int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];
        public string? TimeUnit { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request.RequestUri!);
            if (request.Headers.TryGetValues("X-MBX-TIME-UNIT", out var unit)) TimeUnit = unit.Single();
            return Task.FromResult(respond(Requests.Count));
        }
    }
    internal sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
    internal sealed class RecordingThrottle : IRequestThrottle
    {
        public List<(string, int)> Costs { get; } = [];
        public List<ThrottleFeedback> Feedback { get; } = [];
        public int Releases { get; private set; }
        public ValueTask<IRequestPermit> AcquireAsync(string policy, int cost, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Costs.Add((policy, cost));
            return ValueTask.FromResult<IRequestPermit>(new Permit(this));
        }
        private sealed class Permit(RecordingThrottle owner) : IRequestPermit
        {
            private bool disposed;
            public Task ReportAsync(ThrottleFeedback feedback, CancellationToken cancellationToken)
            { owner.Feedback.Add(feedback); return Task.CompletedTask; }
            public ValueTask DisposeAsync() { if (!disposed) owner.Releases++; disposed = true; return ValueTask.CompletedTask; }
        }
    }
}
