using CandleForge.Domain;

namespace CandleForge.Application.Contracts;

public sealed record SimulationTradeReport(TradeReportData Run, TradeReport Trades, decimal? BuyAndHoldEquity)
{
    public decimal? BuyAndHoldMaxDrawdownPercent { get; init; }
    public decimal? TwentyPercentBuyAndHoldEquity { get; init; }
    public decimal? TwentyPercentBuyAndHoldMaxDrawdownPercent { get; init; }
    public decimal? TwentyPercentBuyAndHoldReturnPercent => TwentyPercentBuyAndHoldEquity is { } value
        ? (value / Run.InitialCapital - 1m) * 100m : null;
    public decimal ReturnPercent => (Run.FinalEquity / Run.InitialCapital - 1m) * 100m;
    public decimal? BuyAndHoldReturnPercent => BuyAndHoldEquity is { } value ? (value / Run.InitialCapital - 1m) * 100m : null;
}
