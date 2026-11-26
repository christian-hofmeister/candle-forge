using CandleForge.Domain;
using Xunit;

namespace CandleForge.Tests;

public sealed class MeanReversionTests
{
    private static readonly DateTimeOffset Start = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(95, "Buy")]
    [InlineData(94, "Buy")]
    [InlineData(96, "Hold")]
    public void UsesInclusiveDropFromExactlyTheLookbackClose(decimal close, string action)
    {
        var strategy = new MeanReversionStrategy(new(2, 5));
        // A high between the two closes must not turn this into a peak-drawdown rule.
        var decision = strategy.Decide([Bar(0, 100), new(Start.AddHours(1), 101, 500, 100, 101, 1), Bar(2, close)], new(1000, 0, 0));
        Assert.Equal(action, decision.Action);
        Assert.Equal(95, decision.Threshold);
        if (action == "Buy")
        {
            Assert.Equal("CloseBelowLookbackDrop", decision.Reason);
            Assert.Equal(200, decision.Budget);
        }
    }

    [Fact]
    public void RequiresOneMoreCloseThanLookbackAndDoesNotBuyWhileHolding()
    {
        var strategy = new MeanReversionStrategy(new(2, 5));
        Assert.Equal("InsufficientHistory", strategy.Decide([Bar(0, 100), Bar(1, 90)], new(1000, 0, 0)).Reason);
        Assert.Equal("Hold", strategy.Decide([Bar(0, 90)], new(800, 2, 1, 180)).Action);
        Assert.Equal("StopLossReached", strategy.Decide([Bar(0, 90)], new(800, 2, 1, 200)).Reason);
    }

    [Fact]
    public void BuysOnlyAtNextOpenAndUsesSharedExitRules()
    {
        var parameters = new MeanReversionParameters(1, 5, 24, 20, 2, 4);
        Candle[] candles = [Bar(0, 100), Bar(1, 95), new(Start.AddHours(2), 90, 100, 90, 100, 1), Bar(3, 101)];
        var result = new SimulationEngine().Run(candles, 3600, 1000, 0, 0, new MeanReversionStrategy(parameters), default);
        Assert.Equal(90, result.Fills[0].Price);
        Assert.Equal(Start.AddHours(2), result.Fills[0].Time);
        Assert.Equal("TakeProfitReached", result.Decisions[2].Reason);
        Assert.Equal(101, result.Fills[1].Price);
        Assert.Equal(2, result.Fills.Count);
    }

    [Fact]
    public void EarlierDecisionsDoNotDependOnLaterPrices()
    {
        var strategy = new MeanReversionStrategy(new(1, 5));
        var prefix = new[] { Bar(0, 100), Bar(1, 95) };
        var shortRun = new SimulationEngine().Run(prefix, 3600, 1000, 0, 0, strategy, default);
        var extended = new SimulationEngine().Run([.. prefix, Bar(2, 1000)], 3600, 1000, 0, 0, strategy, default);
        Assert.Equal(shortRun.Decisions, extended.Decisions.Take(2));
        Assert.Equal("EndOfData", shortRun.Orders[^1].Reason);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(100)]
    public void RejectsInvalidDropThreshold(decimal drop) =>
        Assert.Throws<ArgumentException>(() => new MeanReversionParameters(DropPercent: drop).Validate());

    [Fact]
    public async Task LoadsExplicitStrategyAndKeepsLegacyFilesOnBreakout()
    {
        var file = Path.GetTempFileName();
        try
        {
            const string configuration = """
                {"instrument":"BTC-EUR","intervalSeconds":3600,"start":"2025-01-01T00:00:00Z",
                 "end":"2025-02-01T00:00:00Z","initialCapital":1000,"lookbackBars":24,
                 "strategy":"mean-reversion","dropPercent":5,"takeProfitPercent":2,"stopLossPercent":4}
                """;
            await File.WriteAllTextAsync(file, configuration);
            var request = await SimulationConfiguration.LoadAsync(file);
            Assert.IsType<MeanReversionParameters>(request.Parameters);
            Assert.Equal("mean-reversion", request.CreateStrategy().Code);
            await File.WriteAllTextAsync(file, configuration.Replace("mean-reversion", "unknown"));
            await Assert.ThrowsAsync<ArgumentException>(() => SimulationConfiguration.LoadAsync(file));
            await File.WriteAllTextAsync(file, configuration.Replace("\"strategy\":\"mean-reversion\",\"dropPercent\":5,", ""));
            Assert.Equal("breakout", (await SimulationConfiguration.LoadAsync(file)).CreateStrategy().Code);
            await File.WriteAllTextAsync(file, configuration.Replace("\"dropPercent\":5", "\"dropPercent\":5,\"scaleInLossPercent\":2,\"scaleInAllocationPercent\":20"));
            await Assert.ThrowsAsync<ArgumentException>(() => SimulationConfiguration.LoadAsync(file));
        }
        finally { File.Delete(file); }
    }

    private static Candle Bar(int hour, decimal close) => new(Start.AddHours(hour), close, close, close, close, 1);
}
