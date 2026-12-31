using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;
using CandleForge.Application.UseCases;
using CandleForge.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CandleForge.Tests;

public sealed class SimulationTests
{
    private static readonly DateTimeOffset Start = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void BreakoutExcludesCurrentHighAndFillsOnlyNextOpen()
    {
        Candle[] candles = [Bar(0, 10, 11), Bar(1, 12, 13), Bar(2, 20, 21), Bar(3, 22, 23)];
        var result = Run(candles, new BreakoutStrategy(new(1, 1, 50)));
        Assert.Equal("Buy", result.Decisions[1].Action);
        Assert.Equal(11, result.Decisions[1].Threshold);
        Assert.Equal(Start.AddHours(2), result.Decisions[1].Time);
        Assert.Equal(20, result.Fills[0].Price);
        Assert.Equal(Start.AddHours(2), result.Fills[0].Time);
        Assert.Equal("Sell", result.Fills[1].Side);
        Assert.Equal(22, result.Fills[1].Price);
    }

    [Fact]
    public void FeeInclusiveBudgetNeverBorrowsAndRemainingPositionIsMarkedToMarket()
    {
        Candle[] candles = [Bar(0, 10, 11), Bar(1, 12, 13), Bar(2, 20, 21)];
        var result = new SimulationEngine().Run(candles, 3600, 1000, 0.01m, 0.02m,
            new BreakoutStrategy(new(1, 24, 100)), default);
        var fill = Assert.Single(result.Fills);
        Assert.Equal(20.4m, fill.Price);
        Assert.InRange(fill.Quantity * fill.Price + fill.Fee, 999.999999m, 1000m);
        Assert.True(result.FinalCash >= 0);
        Assert.Equal(result.FinalCash + result.FinalQuantity * 21, result.FinalEquity);
        Assert.Equal(fill.Fee, result.TotalFees);
    }

    [Fact]
    public void EngineRejectsOverspendingAndShortSalesFromAnyStrategy()
    {
        var overspend = Run([Bar(0, 10, 11), Bar(1, 10, 11)], new FixedStrategy(new("Buy", "Test", Budget: 1001)));
        Assert.Empty(overspend.Fills);
        Assert.All(overspend.Orders, order => Assert.Equal("Rejected", order.Status));
        var shortSale = Run([Bar(0, 10, 11)], new FixedStrategy(new("Sell", "Test", Quantity: 1)));
        Assert.Equal("Rejected", Assert.Single(shortSale.Orders).Status);
    }

    [Fact]
    public void FinalSignalIsCancelledAndFutureChangesCannotChangeEarlierDecisions()
    {
        Candle[] original = [Bar(0, 10, 11), Bar(1, 12, 13)];
        var shortRun = Run(original, new BreakoutStrategy(new(1, 1, 50)));
        Assert.Empty(shortRun.Fills);
        Assert.Equal("EndOfData", Assert.Single(shortRun.Orders).Reason);
        var extended = Run([.. original, Bar(2, 100, 110)], new BreakoutStrategy(new(1, 1, 50)));
        Assert.Equal(shortRun.Decisions, extended.Decisions.Take(2));
    }

    [Fact]
    public void RejectsGapsAndRespectsCancellation()
    {
        Assert.Throws<InvalidDataException>(() => Run([Bar(0, 10, 11), Bar(2, 12, 13)], new BreakoutStrategy(new(1))));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => new SimulationEngine().Run([Bar(0, 10, 11)], 3600, 1000, 0, 0,
            new BreakoutStrategy(new()), cancellation.Token));
    }

    [Fact]
    public void ResultsAreDeterministicAndDrawdownIncludesInitialCapital()
    {
        Candle[] candles = [Bar(0, 10, 11), Bar(1, 12, 13), Bar(2, 20, 10), Bar(3, 8, 9)];
        var first = Run(candles, new BreakoutStrategy(new(1, 24, 100)));
        var second = Run(candles, new BreakoutStrategy(new(1, 24, 100)));
        Assert.Equal(first.FinalEquity, second.FinalEquity);
        Assert.Equal(first.Decisions, second.Decisions);
        Assert.Equal(first.Fills, second.Fills);
        Assert.Equal(55m, first.MaxDrawdownPercent);
    }

    [Theory]
    [InlineData(0, 24, 20)]
    [InlineData(24, 0, 20)]
    [InlineData(24, 24, 101)]
    public void RejectsInvalidParameters(int lookback, int holding, int allocation) =>
        Assert.Throws<ArgumentException>(() => new BreakoutParameters(lookback, holding, allocation).Validate());

    [Fact]
    public async Task IncompleteDataIsPersistedAsFailedWithoutResults()
    {
        var store = new Store([Bar(0, 10, 11)]);
        var useCase = new SimulateStrategy(store, new FixedTime(), NullLogger<SimulateStrategy>.Instance);
        await Assert.ThrowsAsync<InvalidDataException>(() => useCase.ExecuteAsync(
            new(new("BTC-EUR", 3600, Start, Start.AddHours(3)), 1000, new BreakoutParameters(1)), default));
        Assert.Equal("Failed", store.Status);
        Assert.False(store.Completed);
    }

    private static Candle Bar(int hour, decimal open, decimal close) => new(Start.AddHours(hour), open,
        Math.Max(open, close), Math.Min(open, close), close, 1);
    private static SimulationResult Run(Candle[] candles, ITradingStrategy strategy) =>
        new SimulationEngine().Run(candles, 3600, 1000, 0, 0, strategy, default);

    private sealed class FixedStrategy(StrategyDecision decision) : ITradingStrategy
    {
        public string Code => "test";
        public string Version => "1";
        public StrategyDecision Decide(IReadOnlyList<Candle> history, Portfolio portfolio) => decision;
    }

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Start.AddYears(1);
    }

    private sealed class Store(IReadOnlyList<Candle> candles) : ISimulationStore
    {
        public string? Status { get; private set; }
        public bool Completed { get; private set; }
        public Task<SimulationSnapshot> StartAsync(SimulationRequest request, DateTimeOffset now, CancellationToken cancellationToken) =>
            Task.FromResult(new SimulationSnapshot(Guid.NewGuid(), candles));
        public Task CompleteAsync(Guid runId, SimulationResult result, DateTimeOffset now, CancellationToken cancellationToken)
        {
            Completed = true;
            return Task.CompletedTask;
        }
        public Task FailAsync(Guid runId, string status, string errorCode, DateTimeOffset now, CancellationToken cancellationToken)
        {
            Status = status;
            return Task.CompletedTask;
        }
    }
}
