namespace CandleForge.Domain;

public sealed record EquityPoint(DateTimeOffset Time, decimal Cash, decimal Quantity, decimal Close, decimal Equity);
