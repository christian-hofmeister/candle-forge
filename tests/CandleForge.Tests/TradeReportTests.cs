using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;
using CandleForge.Application.UseCases;
using CandleForge.Domain;
using Xunit;

namespace CandleForge.Tests;

public sealed class TradeReportTests
{
    private static readonly DateTimeOffset Start = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void CalculatesNetProfitAndReasonsIncludingBothFees()
    {
        var report = new TradeReportCalculator().Calculate([
            new(Start, 0, "Buy", 100, 2, 2, "Breakout"),
            new(Start.AddHours(24), 1, "Sell", 110, 2, 2.2m, "HoldingPeriod")], 110);
        var trade = Assert.Single(report.ClosedTrades);
        Assert.Equal(20, trade.GrossProfit);
        Assert.Equal(15.8m, trade.NetProfit);
        Assert.Equal(24, trade.HoldingPeriod.TotalHours);
        Assert.Equal("Breakout", trade.EntryReason);
        Assert.Equal("HoldingPeriod", trade.ExitReason);
        Assert.Equal(100, report.WinRatePercent);
        Assert.Equal(4.2m, report.TotalFees);
        Assert.Empty(report.OpenTrades);
    }

    [Fact]
    public void PartialExitAllocatesFeesAndRetainsOpenCostBasis()
    {
        var report = new TradeReportCalculator().Calculate([
            new(Start, 0, "Buy", 10, 10, 1, "Entry"),
            new(Start.AddHours(1), 1, "Sell", 12, 4, 0.48m, "Exit")], 11);
        Assert.Equal(7.12m, report.RealizedProfit);
        Assert.Equal(5.4m, report.UnrealizedProfit);
        Assert.Equal(1.48m, report.TotalFees);
        Assert.Equal(6, Assert.Single(report.OpenTrades).Quantity);
    }

    [Fact]
    public void FifoMatchesMultipleEntriesAndConservesFeeRemainders()
    {
        var report = new TradeReportCalculator().Calculate([
            new(Start, 0, "Buy", 10, 3, 0.1m, "First"),
            new(Start.AddHours(1), 1, "Buy", 20, 2, 0.2m, "Second"),
            new(Start.AddHours(2), 2, "Sell", 30, 4, 0.7m, "Exit"),
            new(Start.AddHours(3), 3, "Sell", 15, 1, 0.3m, "Exit")], 15);
        Assert.Equal(3, report.ClosedTrades.Count);
        Assert.Equal("First", report.ClosedTrades[0].EntryReason);
        Assert.Equal(1.3m, report.TotalFees);
        Assert.Equal(2, report.Wins);
        Assert.Equal(1, report.Losses);
        Assert.Empty(report.OpenTrades);
    }

    [Fact]
    public void NoTradesHasUndefinedWinRateAndBreakevenIsNotAWin()
    {
        var empty = new TradeReportCalculator().Calculate([], 100);
        Assert.Null(empty.WinRatePercent);
        Assert.Null(empty.AverageNetProfit);
        var flat = new TradeReportCalculator().Calculate([
            new(Start, 0, "Buy", 100, 1, 0, "Entry"), new(Start.AddHours(1), 1, "Sell", 100, 1, 0, "Exit")], 100);
        Assert.Equal(1, flat.Breakeven);
        Assert.Equal(0, flat.Wins);
    }

    [Fact]
    public void UnfundedSalesAreNotSilentlyIgnored() => Assert.Throws<InvalidDataException>(() =>
        new TradeReportCalculator().Calculate([new(Start, 0, "Sell", 100, 1, 0, "Exit")], 100));

    [Fact]
    public async Task ReconcilesRealizedAndUnrealizedPnlAndBuildsFeeAdjustedBenchmark()
    {
        var data = Data() with
        {
            FinalEquity = 1012.52m, FinalQuantity = 6, TotalFees = 1.48m, FinalClose = 11,
            Fills = [new(Start, 0, "Buy", 10, 10, 1, "Entry"), new(Start.AddHours(1), 1, "Sell", 12, 4, 0.48m, "Exit")]
        };
        var report = await new BuildTradeReport(new Reader(data)).ExecuteAsync(data.RunId, default);
        Assert.Equal(12.52m, report.Trades.RealizedProfit + report.Trades.UnrealizedProfit);
        Assert.Equal(1100m, report.BuyAndHoldEquity);
        var text = TradeReportFormatter.Format(report);
        Assert.Contains("7.12", text);
        Assert.Contains("OPEN POSITIONS", text);
        Assert.Contains("Entry -> Exit", text);
    }

    [Fact]
    public async Task BenchmarkAccountsForEntryFeesAndHasNoHypotheticalExitFees()
    {
        var data = Data() with { BenchmarkOpen = 100, FinalClose = 110, FeeRate = 0.1m };
        var report = await new BuildTradeReport(new Reader(data)).ExecuteAsync(data.RunId, default);
        Assert.InRange(report.BuyAndHoldEquity!.Value, 999.999999m, 1000.000001m);
        var noEntry = await new BuildTradeReport(new Reader(data with { BenchmarkOpen = null, BenchmarkEntryTime = null })).ExecuteAsync(data.RunId, default);
        Assert.Null(noEntry.BuyAndHoldEquity);
        Assert.Null(noEntry.TwentyPercentBuyAndHoldEquity);
        Assert.Null(noEntry.TwentyPercentBuyAndHoldMaxDrawdownPercent);
    }

    [Fact]
    public async Task BenchmarksUseSnapshotClosesAfterWarmupAndKeepCashUninvested()
    {
        var data = Data() with
        {
            BenchmarkEntryTime = Start.AddHours(1), BenchmarkOpen = 100, FinalClose = 90,
            Candles = [new(Start, 100, 1000, 100, 1000, 1),
                new(Start.AddHours(1), 100, 120, 100, 120, 1),
                new(Start.AddHours(2), 120, 120, 90, 90, 1)]
        };
        var report = await new BuildTradeReport(new Reader(data)).ExecuteAsync(data.RunId, default);
        Assert.Equal(900m, report.BuyAndHoldEquity);
        Assert.Equal(25m, report.BuyAndHoldMaxDrawdownPercent);
        Assert.Equal(980m, report.TwentyPercentBuyAndHoldEquity);
        Assert.Equal(-2m, report.TwentyPercentBuyAndHoldReturnPercent);
        Assert.Equal(60m / 1040m * 100m, report.TwentyPercentBuyAndHoldMaxDrawdownPercent);
        Assert.Contains("20% buy-and-hold / 80% cash: equity 980.00", TradeReportFormatter.Format(report));
    }

    [Fact]
    public async Task BenchmarkDrawdownIncludesEntryFeesAndSlippageFromInitialCapital()
    {
        var data = Data() with
        {
            BenchmarkOpen = 100, FinalClose = 100, FeeRate = 0.1m, SlippageRate = 0.1m,
            Candles = [new(Start, 100, 100, 100, 100, 1)]
        };
        var report = await new BuildTradeReport(new Reader(data)).ExecuteAsync(data.RunId, default);
        Assert.InRange(report.TwentyPercentBuyAndHoldEquity!.Value, 965.289256m, 965.289257m);
        Assert.InRange(report.TwentyPercentBuyAndHoldMaxDrawdownPercent!.Value, 3.471074m, 3.471075m);
    }

    [Fact]
    public async Task RejectsPersistedTotalsThatDoNotMatchFills()
    {
        var data = Data() with { TotalFees = 12 };
        await Assert.ThrowsAsync<InvalidDataException>(() => new BuildTradeReport(new Reader(data)).ExecuteAsync(data.RunId, default));
    }

    private static TradeReportData Data() => new(Guid.NewGuid(), "BTC-EUR", "coinbase-advanced", "breakout", "1",
        Start, Start.AddDays(1), 1000, 1000, 0, 0, 0, 0, 0, 10, Start, 10, [])
        {
            IntervalSeconds = 3600,
            Candles = Enumerable.Range(0, 24).Select(hour => new Candle(Start.AddHours(hour), 10, 12, 9, 11, 1)).ToArray()
        };

    private sealed class Reader(TradeReportData data) : ITradeReportReader
    {
        public Task<TradeReportData> ReadAsync(Guid runId, CancellationToken cancellationToken) => Task.FromResult(data);
    }
}
