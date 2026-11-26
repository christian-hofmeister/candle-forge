namespace CandleForge.Domain;

public sealed class BreakoutStrategy(BreakoutParameters parameters) : ITradingStrategy
{
    public string Code => "breakout";
    public string Version => "1";

    public StrategyDecision Decide(IReadOnlyList<Candle> history, Portfolio portfolio)
    {
        if (portfolio.Quantity > 0)
            return portfolio.BarsHeld >= parameters.HoldingBars
                ? new("Sell", "HoldingPeriodReached", Quantity: portfolio.Quantity)
                : new("Hold", "HoldingPosition");
        if (history.Count <= parameters.LookbackBars)
            return new("Hold", "InsufficientHistory");
        var threshold = history.Skip(history.Count - parameters.LookbackBars - 1)
            .Take(parameters.LookbackBars).Max(candle => candle.High);
        return history[^1].Close > threshold
            ? new("Buy", "CloseAbovePreviousHigh", portfolio.Cash * parameters.AllocationPercent / 100m, Threshold: threshold)
            : new("Hold", "NoBreakout", Threshold: threshold);
    }
}
