namespace CandleForge.Domain;

public sealed record ClosedTrade(DateTimeOffset EntryTime, DateTimeOffset ExitTime, decimal Quantity,
    decimal EntryPrice, decimal ExitPrice, decimal EntryFee, decimal ExitFee, string EntryReason, string ExitReason)
{
    public TradeExcursion? Excursion { get; init; }
    public decimal Cost => Quantity * EntryPrice + EntryFee;
    public decimal GrossProfit => Quantity * (ExitPrice - EntryPrice);
    public decimal NetProfit => GrossProfit - EntryFee - ExitFee;
    public decimal ReturnPercent => NetProfit / Cost * 100m;
    public TimeSpan HoldingPeriod => ExitTime - EntryTime;
}
