namespace CandleForge.Domain;

public interface ITradingStrategy
{
    string Code { get; }
    string Version { get; }
    StrategyDecision Decide(IReadOnlyList<Candle> history, Portfolio portfolio);
}
