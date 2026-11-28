using System.Net;
using CandleForge.Application;
using CandleForge.Infrastructure;
using Xunit;

namespace CandleForge.Tests;

public sealed class CoinbaseTests
{
    [Fact]
    public async Task MapsDecimalStringsAndBuildsPublicRequest()
    {
        var handler = new Handler(_ => new(HttpStatusCode.OK)
        {
            Content = new StringContent("""
                {"candles":[{"start":"1735689600","open":"1.123456789012345678","high":"2","low":"1","close":"1.5","volume":"0"}]}
                """)
        });
        using var client = new HttpClient(handler) { BaseAddress = new("https://api.coinbase.com/") };
        var source = new CoinbaseCandleSource(client, TimeProvider.System);
        var start = DateTimeOffset.FromUnixTimeSeconds(1735689600);
        var candles = await source.FetchAsync(new("BTC-EUR", 3600, start, start.AddHours(1)), start, start.AddHours(1), default);
        Assert.Equal(1.123456789012345678m, Assert.Single(candles).Open);
        Assert.Contains("/market/products/BTC-EUR/candles?", handler.Uri!.ToString());
        Assert.Contains("granularity=ONE_HOURXXX", handler.Uri.ToString());
    }

    [Fact]
    public async Task DoesNotRetryClientErrors()
    {
        var handler = new Handler(_ => new(HttpStatusCode.BadRequest));
        using var client = new HttpClient(handler) { BaseAddress = new("https://api.coinbase.com/") };
        var source = new CoinbaseCandleSource(client, TimeProvider.System);
        var start = DateTimeOffset.FromUnixTimeSeconds(1735689600);
        await Assert.ThrowsAsync<HttpRequestException>(() => source.FetchAsync(new("BTC-EUR", 60, start, start.AddMinutes(1)), start, start.AddMinutes(1), default));
        Assert.Equal(1, handler.Calls);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> response) : HttpMessageHandler
    {
        public Uri? Uri { get; private set; }
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uri = request.RequestUri;
            Calls++;
            return Task.FromResult(response(request));
        }
    }
}
