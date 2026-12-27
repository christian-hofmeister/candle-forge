namespace CandleForge.Domain;

public sealed record StrategyDecision(string Action, string Reason, decimal Budget = 0, decimal Quantity = 0,
    decimal? Threshold = null);
