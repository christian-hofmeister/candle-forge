namespace CandleForge.Domain;

public sealed record FillRecord(int DecisionSequence, DateTimeOffset Time, string Side, decimal Price,
    decimal Quantity, decimal Fee);
