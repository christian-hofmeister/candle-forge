namespace CandleForge.Domain;

public sealed class BreakoutStrategy(BreakoutParameters parameters, decimal feeRate = 0m, decimal slippageRate = 0m) : ITradingStrategy
{
    public string Code => "breakout";
    public string Version => parameters.ScaleInLossPercent.HasValue ? "3"
        : parameters.TakeProfitPercent.HasValue || parameters.StopLossPercent.HasValue ? "2" : "1";

    public StrategyDecision Decide(IReadOnlyList<Candle> history, Portfolio portfolio)
    {
        if (portfolio.Quantity > 0)
        {
            if (Version == "1")
                return portfolio.BarsHeld >= parameters.HoldingBars
                    ? new("Sell", "HoldingPeriodReached", Quantity: portfolio.Quantity) : new("Hold", "HoldingPosition");
            if (history.Count == 0) throw new InvalidDataException("A completed candle is required for exit rules.");
            var exit = PositionExitRules.Decide(history[^1].Close, portfolio, parameters.HoldingBars,
                parameters.TakeProfitPercent, parameters.StopLossPercent, feeRate, slippageRate);
            if (exit is not null) return exit;
            if (parameters.ScaleInLossPercent is { } loss &&
                PositionExitRules.NetReturnPercent(history[^1].Close, portfolio, feeRate, slippageRate) <= -loss &&
                portfolio.AdditionalEntries == 0 && portfolio.Cash > 0)
                return new("Buy", "ScaleInLossReached", portfolio.Cash * parameters.ScaleInAllocationPercent!.Value / 100m,
                    Threshold: PositionExitRules.PriceForReturn(-loss, portfolio, feeRate, slippageRate));
            return new("Hold", "HoldingPosition");
        }
        if (history.Count <= parameters.LookbackBars)
            return new("Hold", "InsufficientHistory");
        var threshold = history.Skip(history.Count - parameters.LookbackBars - 1)
            .Take(parameters.LookbackBars).Max(candle => candle.High);
        return history[^1].Close > threshold
            ? new("Buy", "CloseAbovePreviousHigh", portfolio.Cash * parameters.AllocationPercent / 100m, Threshold: threshold)
            : new("Hold", "NoBreakout", Threshold: threshold);
    }
}
