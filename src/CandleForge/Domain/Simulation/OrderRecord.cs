namespace CandleForge.Domain;

public sealed record OrderRecord(int DecisionSequence, string Side, decimal Budget, decimal Quantity,
    string Status, string Reason);
