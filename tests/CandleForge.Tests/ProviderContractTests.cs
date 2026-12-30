using System.Text.Json;
using CandleForge.Application.Contracts;
using CandleForge.Infrastructure.Adapters.Coinbase;
using Xunit;

namespace CandleForge.Tests;

public sealed class ProviderContractTests
{
    private static readonly DateTimeOffset Start = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(MarketProviders.Coinbase, "BTC-EUR")]
    [InlineData(MarketProviders.Coinbase, "BTC-USDT")]
    [InlineData(MarketProviders.BinanceSpot, "BTCUSDT")]
    [InlineData(MarketProviders.BinanceSpot, "ETHBTC")]
    public void CarriesExplicitIdentity(string provider, string instrument)
    {
        var request = new ImportRequest(instrument, 60, Start, Start.AddMinutes(1), provider);
        Assert.Equal(provider, request.Provider);
        Assert.Equal(instrument, request.Instrument);
    }

    [Theory]
    [InlineData(MarketProviders.Coinbase, "BTCUSDT")]
    [InlineData(MarketProviders.BinanceSpot, "BTC-EUR")]
    [InlineData(MarketProviders.BinanceSpot, "btcusdt")]
    [InlineData(MarketProviders.BinanceSpot, "BTCUSDT\n")]
    [InlineData("unknown", "BTC-EUR")]
    [InlineData(null, "BTC-EUR")]
    public void RejectsInvalidCombinations(string? provider, string instrument) =>
        Assert.Throws<ArgumentException>(() => new ImportRequest(instrument, 60, Start, Start.AddMinutes(1), provider!));

    [Fact]
    public void LegacyJsonDefaultsToCoinbaseAndExplicitProviderRoundTrips()
    {
        const string json = """
            {"Instrument":"BTC-EUR","IntervalSeconds":60,"Start":"2025-01-01T00:00:00Z",
             "End":"2025-01-02T00:00:00Z","InitialCapital":1000}
            """;
        var configuration = JsonSerializer.Deserialize<SimulationConfigurationRequest>(json)!;
        var legacy = configuration.ToRequest();
        Assert.Equal(MarketProviders.Coinbase, legacy.Market.Provider);
        Assert.Equal("BTC-EUR", legacy.Market.Instrument);
        Assert.Equal("1", legacy.CreateStrategy().Version);
        var binance = configuration with { Provider = MarketProviders.BinanceSpot, Instrument = "BTCEUR" };
        var restored = JsonSerializer.Deserialize<SimulationConfigurationRequest>(JsonSerializer.Serialize(binance))!.ToRequest();
        Assert.Equal(MarketProviders.BinanceSpot, restored.Market.Provider);
        Assert.Equal("BTCEUR", restored.Market.Instrument);
        Assert.NotEqual(legacy.Market, restored.Market);
        Assert.NotEqual(restored.Market, new ImportRequest("BTCUSDT", 60, restored.Market.Start, restored.Market.End, MarketProviders.BinanceSpot));
    }

    [Fact]
    public async Task CoinbaseRejectsBinanceBeforeNetworkAccess()
    {
        using var client = new HttpClient(new RejectNetwork());
        var source = new CoinbaseCandleSource(client, TimeProvider.System);
        var request = new ImportRequest("BTCUSDT", 60, Start, Start.AddMinutes(1), MarketProviders.BinanceSpot);
        await Assert.ThrowsAsync<ArgumentException>(() => source.FetchAsync(request, Start, request.End, default));
    }

    private sealed class RejectNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Network access must not occur.");
    }
}
