namespace CandleForge.Domain;

public sealed record SimulationResult(decimal FinalCash, decimal FinalQuantity, decimal FinalEquity,
    decimal ReturnPercent, decimal MaxDrawdownPercent, decimal TotalFees,
    IReadOnlyList<DecisionRecord> Decisions, IReadOnlyList<OrderRecord> Orders,
    IReadOnlyList<FillRecord> Fills, IReadOnlyList<EquityPoint> Equity);
