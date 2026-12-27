using CandleForge.Domain;
using Xunit;

namespace CandleForge.Tests;

public sealed class ExitRuleTests
{
    private static readonly DateTimeOffset Start = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(102, "TakeProfitReached")]
    [InlineData(98, "StopLossReached")]
    [InlineData(100, "HoldingPosition")]
    public void TestsInclusiveCloseTargets(decimal close, string reason)
    {
        var decision = Strategy().Decide([Bar(0, 100, close)], new(0, 1, 1, 100));
        Assert.Equal(reason, decision.Reason);
        Assert.Equal(reason == "HoldingPosition" ? "Hold" : "Sell", decision.Action);
    }

    [Fact]
    public void IncludesEntryFeesAndEstimatedExitCosts()
    {
        var strategy = new BreakoutStrategy(new(1, 24, 100, 2, 2), 0.01m, 0.01m);
        // Entry cost includes the buy fee. A 4% price rise is still below a 2% net target.
        Assert.Equal("HoldingPosition", strategy.Decide([Bar(0, 100, 104)], new(0, 1, 1, 101)).Reason);
        Assert.Equal("TakeProfitReached", strategy.Decide([Bar(0, 100, 106)], new(0, 1, 1, 101)).Reason);
        Assert.Equal("StopLossReached", strategy.Decide([Bar(0, 100, 100)], new(0, 1, 1, 101)).Reason);
    }

    [Fact]
    public void IgnoresIntrabarTargetCrossings()
    {
        var decision = Strategy().Decide([new(Start, 100, 110, 90, 100, 1)], new(0, 1, 1, 100));
        Assert.Equal("HoldingPosition", decision.Reason);
    }

    [Fact]
    public void TargetsHavePriorityOverMaximumHoldingPeriod()
    {
        Assert.Equal("StopLossReached", Strategy().Decide([Bar(0, 100, 97)], new(0, 1, 24, 100)).Reason);
        Assert.Equal("TakeProfitReached", Strategy().Decide([Bar(0, 100, 103)], new(0, 1, 24, 100)).Reason);
        Assert.Equal("MaximumHoldingPeriodReached", Strategy().Decide([Bar(0, 100, 100)], new(0, 1, 24, 100)).Reason);
    }

    [Fact]
    public void TargetSignalFillsOnlyAtNextOpenAndCanLoseThroughAGap()
    {
        Candle[] candles = [Bar(0, 90, 90), Bar(1, 100, 100), Bar(2, 100, 102), Bar(3, 90, 90)];
        var result = new SimulationEngine().Run(candles, 3600, 1000, 0, 0, Strategy(), default);
        Assert.Equal("TakeProfitReached", result.Decisions[2].Reason);
        Assert.Equal(102, result.Decisions[2].Threshold);
        Assert.Equal(90, result.Fills.Single(fill => fill.Side == "Sell").Price);
        Assert.Equal(900, result.FinalEquity);
    }

    [Fact]
    public void EndOfDataCancelsAnUnexecutableExitSignal()
    {
        var result = new SimulationEngine().Run([Bar(0, 90, 90), Bar(1, 100, 100), Bar(2, 100, 102)],
            3600, 1000, 0, 0, Strategy(), default);
        Assert.Equal("TakeProfitReached", result.Decisions[^1].Reason);
        Assert.Equal("EndOfData", result.Orders[^1].Reason);
        Assert.Equal(10, result.FinalQuantity);
    }

    [Fact]
    public void OldConfigurationsKeepVersionOneAndItsExitReason()
    {
        var old = new BreakoutStrategy(new(1, 24, 20));
        Assert.Equal("1", old.Version);
        Assert.Equal("HoldingPeriodReached", old.Decide([Bar(0, 100, 50)], new(0, 1, 24)).Reason);
        Assert.Equal("2", Strategy().Version);
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(2, 0)]
    [InlineData(2, 100)]
    [InlineData(-1, 2)]
    public void RejectsInvalidTargets(decimal profit, decimal loss) =>
        Assert.Throws<ArgumentException>(() => new BreakoutParameters(1, 24, 20, profit, loss).Validate());

    private static BreakoutStrategy Strategy() => new(new(1, 24, 100, 2, 2));
    private static Candle Bar(int hour, decimal open, decimal close) => new(Start.AddHours(hour), open,
        Math.Max(open, close), Math.Min(open, close), close, 1);
}
