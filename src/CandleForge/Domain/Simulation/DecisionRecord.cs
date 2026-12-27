namespace CandleForge.Domain;

public sealed record DecisionRecord(int Sequence, DateTimeOffset Time, string Action, string Reason,
    decimal Budget, decimal Quantity, decimal? Threshold, decimal SignalClose, decimal Cash, decimal PositionQuantity);
