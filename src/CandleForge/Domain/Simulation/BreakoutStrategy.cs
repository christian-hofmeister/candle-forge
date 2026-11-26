namespace CandleForge.Domain;

public sealed class BreakoutStrategy(BreakoutParameters parameters, decimal feeRate = 0m, decimal slippageRate = 0m) : ITradingStrategy
{
    public string Code => "breakout";
    public string Version => parameters.TakeProfitPercent.HasValue || parameters.StopLossPercent.HasValue ? "2" : "1";

    public StrategyDecision Decide(IReadOnlyList<Candle> history, Portfolio portfolio)
    {
        if (portfolio.Quantity > 0)
        {
            if (Version == "2")
            {
                if (portfolio.EntryCost <= 0 || history.Count == 0)
                    throw new InvalidDataException("Exit targets require the position's actual entry cost and a completed candle.");
                // This is a close-time estimate. The following open can gap through either target.
                var proceedsPerPrice = portfolio.Quantity * (1m - slippageRate) * (1m - feeRate);
                var estimatedReturn = (history[^1].Close * proceedsPerPrice / portfolio.EntryCost - 1m) * 100m;
                if (parameters.StopLossPercent is { } stopLoss && estimatedReturn <= -stopLoss)
                    return new("Sell", "StopLossReached", Quantity: portfolio.Quantity,
                        Threshold: portfolio.EntryCost * (1m - stopLoss / 100m) / proceedsPerPrice);
                if (parameters.TakeProfitPercent is { } takeProfit && estimatedReturn >= takeProfit)
                    return new("Sell", "TakeProfitReached", Quantity: portfolio.Quantity,
                        Threshold: portfolio.EntryCost * (1m + takeProfit / 100m) / proceedsPerPrice);
            }
            return portfolio.BarsHeld >= parameters.HoldingBars
                ? new("Sell", Version == "1" ? "HoldingPeriodReached" : "MaximumHoldingPeriodReached", Quantity: portfolio.Quantity)
                : new("Hold", "HoldingPosition");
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
