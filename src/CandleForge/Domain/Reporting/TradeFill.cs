namespace CandleForge.Domain;

public sealed record TradeFill(DateTimeOffset Time, int DecisionSequence, string Side, decimal Price,
    decimal Quantity, decimal Fee, string DecisionReason);
