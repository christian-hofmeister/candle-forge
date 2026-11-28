namespace CandleForge.Domain;

public sealed class MeanReversionStrategy(MeanReversionParameters parameters, decimal feeRate = 0m, decimal slippageRate = 0m) : ITradingStrategy
{
    public string Code => "mean-reversion";
    public string Version => parameters.CooldownAfterStopLossBars > 0 ? "2" : "1";

    public StrategyDecision Decide(IReadOnlyList<Candle> history, Portfolio portfolio)
    {
        if (portfolio.Quantity > 0)
        {
            if (history.Count == 0) throw new InvalidDataException("A completed candle is required for exit rules.");
            return PositionExitRules.Decide(history[^1].Close, portfolio, parameters.HoldingBars,
                parameters.TakeProfitPercent, parameters.StopLossPercent, feeRate, slippageRate)
                ?? new StrategyDecision("Hold", "HoldingPosition");
        }
        if (portfolio.BarsSinceStopLoss is { } elapsed && elapsed < parameters.CooldownAfterStopLossBars)
            return new("Hold", "StopLossCooldownActive");
        if (history.Count <= parameters.LookbackBars)
            return new("Hold", "InsufficientHistory");
        // N intervals separate these closes. The current candle is not part of the reference price.
        var reference = history[history.Count - 1 - parameters.LookbackBars].Close;
        var threshold = reference * (1m - parameters.DropPercent / 100m);
        return history[^1].Close <= threshold
            ? new("Buy", "CloseBelowLookbackDrop", portfolio.Cash * parameters.AllocationPercent / 100m, Threshold: threshold)
            : new("Hold", "DropThresholdNotReached", Threshold: threshold);
    }
}
