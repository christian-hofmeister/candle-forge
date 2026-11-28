using CandleForge.Domain;
using Xunit;

namespace CandleForge.Tests;

public sealed class ScaleInTests
{
    private static readonly DateTimeOffset Start = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static BreakoutStrategy Strategy(int holding = 4) => new(new(1, holding, 20, 2, 20, 5, 20));

    [Fact]
    public void ProposesTwentyPercentOfRemainingCashAtInclusiveNetLossThreshold()
    {
        var decision = Strategy().Decide([Bar(0, 95, 95)], new(800, 2, 1, 200));
        Assert.Equal("3", Strategy().Version);
        Assert.Equal("Buy", decision.Action);
        Assert.Equal("ScaleInLossReached", decision.Reason);
        Assert.Equal(160m, decision.Budget);
        Assert.Equal(95m, decision.Threshold);
    }

    [Fact]
    public void DoesNotAverageAtEveryNegativeCloseOrAfterSuccessfulScaleIn()
    {
        Assert.Equal("Hold", Strategy().Decide([Bar(0, 99, 99)], new(800, 2, 1, 200)).Action);
        Assert.Equal("Hold", Strategy().Decide([Bar(0, 90, 90)], new(640, 3, 2, 300, 1)).Action);
        Assert.Equal("Hold", Strategy().Decide([Bar(0, 90, 90)], new(0, 2, 1, 200)).Action);
    }

    [Theory]
    [InlineData(79, 1, "StopLossReached")]
    [InlineData(103, 1, "TakeProfitReached")]
    [InlineData(94, 4, "MaximumHoldingPeriodReached")]
    public void ExitsAlwaysTakePriority(decimal close, int barsHeld, string reason)
    {
        var decision = Strategy().Decide([Bar(0, close, close)], new(800, 2, barsHeld, 200));
        Assert.Equal("Sell", decision.Action);
        Assert.Equal(reason, decision.Reason);
    }

    [Fact]
    public void KeepsOriginalClockAndCombinedCostAndAllowsOnlyOneFilledScaleIn()
    {
        var strategy = new Observer(Strategy(3));
        Candle[] candles = [Bar(0, 90, 90), Bar(1, 100, 100), Bar(2, 100, 94),
            Bar(3, 90, 90), Bar(4, 90, 90), Bar(5, 90, 90)];
        var result = new SimulationEngine().Run(candles, 3600, 1000, 0, 0, strategy, default);
        Assert.Equal(2, result.Fills.Count(fill => fill.Side == "Buy"));
        Assert.Equal(360m, strategy.States[3].EntryCost);
        Assert.Equal(640m, strategy.States[3].Cash);
        Assert.Equal(1, strategy.States[3].AdditionalEntries);
        Assert.Equal(2, strategy.States[3].BarsHeld);
        Assert.Equal(3, strategy.States[4].BarsHeld);
        Assert.Equal("MaximumHoldingPeriodReached", result.Decisions[4].Reason);
        Assert.Equal(Start.AddHours(5), result.Fills.Single(fill => fill.Side == "Sell").Time);
        Assert.Equal(0, strategy.States[5].AdditionalEntries);
        Assert.Equal(0, strategy.States[5].EntryCost);
        Assert.All(result.Equity, point => Assert.True(point.Cash >= 0));
        var fills = result.Fills.Select(fill => new TradeFill(fill.Time, fill.DecisionSequence, fill.Side,
            fill.Price, fill.Quantity, fill.Fee, result.Decisions[fill.DecisionSequence].Reason)).ToArray();
        var phase = Assert.Single(new PositionPhaseCalculator().Calculate(fills, 90));
        Assert.Equal(2, phase.Entries.Count);
        Assert.True(phase.IsClosed);
        Assert.Equal(360, phase.EntryCost);
        Assert.InRange(phase.AverageEntryPrice, 95.29m, 95.30m);
        Assert.InRange(phase.Profit, -20.0000001m, -19.9999999m);
    }

    [Fact]
    public void CombinedPositionTriggersExitAgainstAverageCost()
    {
        var strategy = new Observer(Strategy());
        var result = new SimulationEngine().Run([Bar(0, 90, 90), Bar(1, 100, 100), Bar(2, 100, 94),
            Bar(3, 90, 90), Bar(4, 95, 100), Bar(5, 100, 100)], 3600, 1000, 0, 0, strategy, default);
        Assert.Equal("TakeProfitReached", result.Decisions[4].Reason);
        Assert.Equal(strategy.States[4].Quantity, result.Fills.Single(fill => fill.Side == "Sell").Quantity);
    }

    [Fact]
    public void NetLossIncludesFeesAndScaleInBudgetRemainsFeeInclusive()
    {
        var strategy = new BreakoutStrategy(new(1, 24, 20, null, 20, 2, 20), 0.01m, 0.01m);
        // Raw price is unchanged, but entry fee and estimated sale costs exceed a 2% net loss.
        var decision = strategy.Decide([Bar(0, 100, 100)], new(800, 2, 1, 202));
        Assert.Equal("ScaleInLossReached", decision.Reason);
        Assert.Equal(160, decision.Budget);
    }

    [Fact]
    public void OpenPhaseIncludesBothEntriesAndReconcilesFees()
    {
        TradeFill[] fills = [new(Start, 0, "Buy", 100, 2, 2, "Entry"),
            new(Start.AddHours(1), 1, "Buy", 90, 1, 0.9m, "ScaleInLossReached")];
        var phase = Assert.Single(new PositionPhaseCalculator().Calculate(fills, 95));
        Assert.False(phase.IsClosed);
        Assert.Equal(3, phase.RemainingQuantity);
        Assert.Equal(-7.9m, phase.Profit);
        Assert.Equal(2.9m, phase.TotalFees);
    }

    [Theory]
    [InlineData(0, 20, 10)]
    [InlineData(5, 0, 10)]
    [InlineData(5, 101, 10)]
    [InlineData(5, 20, 5)]
    [InlineData(10, 20, 5)]
    public void RejectsInvalidOrUnreachableScaleIn(decimal loss, decimal allocation, decimal stop) =>
        Assert.Throws<ArgumentException>(() => new BreakoutParameters(1, 24, 20, 2, stop, loss, allocation).Validate());

    [Fact]
    public void RequiresBothScaleInFieldsAndKeepsEarlierVersions()
    {
        Assert.Throws<ArgumentException>(() => new BreakoutParameters(ScaleInLossPercent: 2).Validate());
        Assert.Throws<ArgumentException>(() => new BreakoutParameters(ScaleInAllocationPercent: 20).Validate());
        Assert.Equal("1", new BreakoutStrategy(new()).Version);
        Assert.Equal("2", new BreakoutStrategy(new(TakeProfitPercent: 2)).Version);
    }

    private static Candle Bar(int hour, decimal open, decimal close) => new(Start.AddHours(hour), open,
        Math.Max(open, close), Math.Min(open, close), close, 1);

    private sealed class Observer(ITradingStrategy inner) : ITradingStrategy
    {
        public string Code => inner.Code;
        public string Version => inner.Version;
        public List<Portfolio> States { get; } = [];
        public StrategyDecision Decide(IReadOnlyList<Candle> history, Portfolio portfolio)
        {
            States.Add(portfolio);
            return inner.Decide(history, portfolio);
        }
    }
}
