using CandleForge.Domain;

namespace CandleForge.Application;

public sealed record SimulationTradeReport(TradeReportData Run, TradeReport Trades, decimal? BuyAndHoldEquity)
{
    public decimal ReturnPercent => (Run.FinalEquity / Run.InitialCapital - 1m) * 100m;
    public decimal? BuyAndHoldReturnPercent => BuyAndHoldEquity is { } value ? (value / Run.InitialCapital - 1m) * 100m : null;
}
