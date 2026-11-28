namespace CandleForge.Domain;

public sealed record PositionPhase(int Number, IReadOnlyList<TradeFill> Entries, IReadOnlyList<TradeFill> Exits,
    DateTimeOffset? ExitTime, decimal MarkPrice)
{
    public DateTimeOffset EntryTime => Entries[0].Time;
    public decimal EntryQuantity => Entries.Sum(fill => fill.Quantity);
    public decimal RemainingQuantity => EntryQuantity - Exits.Sum(fill => fill.Quantity);
    public decimal EntryCost => Entries.Sum(fill => fill.Price * fill.Quantity + fill.Fee);
    public decimal AverageEntryPrice => Entries.Sum(fill => fill.Price * fill.Quantity) / EntryQuantity;
    public decimal AverageCost => EntryCost / EntryQuantity;
    public decimal TotalFees => Entries.Sum(fill => fill.Fee) + Exits.Sum(fill => fill.Fee);
    public decimal Profit => Exits.Sum(fill => fill.Price * fill.Quantity - fill.Fee) + RemainingQuantity * MarkPrice - EntryCost;
    public bool IsClosed => ExitTime.HasValue;
}
