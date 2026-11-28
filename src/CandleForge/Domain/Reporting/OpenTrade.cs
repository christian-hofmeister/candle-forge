namespace CandleForge.Domain;

public sealed record OpenTrade(DateTimeOffset EntryTime, decimal Quantity, decimal EntryPrice,
    decimal EntryFee, string EntryReason, decimal MarkPrice)
{
    public TradeExcursion? Excursion { get; init; }
    public decimal UnrealizedProfit => Quantity * (MarkPrice - EntryPrice) - EntryFee;
}
