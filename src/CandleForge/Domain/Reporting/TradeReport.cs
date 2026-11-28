namespace CandleForge.Domain;

public sealed record TradeReport(IReadOnlyList<ClosedTrade> ClosedTrades, IReadOnlyList<OpenTrade> OpenTrades)
{
    public IReadOnlyList<PositionPhase> Phases { get; init; } = [];
    public int Wins => ClosedTrades.Count(trade => trade.NetProfit > 0);
    public int Losses => ClosedTrades.Count(trade => trade.NetProfit < 0);
    public int Breakeven => ClosedTrades.Count(trade => trade.NetProfit == 0);
    public decimal? WinRatePercent => ClosedTrades.Count == 0 ? null : Wins * 100m / ClosedTrades.Count;
    public decimal RealizedProfit => ClosedTrades.Sum(trade => trade.NetProfit);
    public decimal UnrealizedProfit => OpenTrades.Sum(trade => trade.UnrealizedProfit);
    public decimal? AverageNetProfit => ClosedTrades.Count == 0 ? null : RealizedProfit / ClosedTrades.Count;
    public decimal TotalFees => ClosedTrades.Sum(trade => trade.EntryFee + trade.ExitFee) + OpenTrades.Sum(trade => trade.EntryFee);
}
