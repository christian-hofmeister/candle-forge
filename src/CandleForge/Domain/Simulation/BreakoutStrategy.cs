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
            decimal? estimatedReturn = null;
            var proceedsPerPrice = 0m;
            if (Version != "1")
            {
                if (portfolio.EntryCost <= 0 || history.Count == 0)
                    throw new InvalidDataException("Exit targets require the position's actual entry cost and a completed candle.");
                // This is a close-time estimate. The following open can gap through either target.
                proceedsPerPrice = portfolio.Quantity * (1m - slippageRate) * (1m - feeRate);
                estimatedReturn = (history[^1].Close * proceedsPerPrice / portfolio.EntryCost - 1m) * 100m;
                if (parameters.StopLossPercent is { } stopLoss && estimatedReturn <= -stopLoss)
                    return new("Sell", "StopLossReached", Quantity: portfolio.Quantity,
                        Threshold: portfolio.EntryCost * (1m - stopLoss / 100m) / proceedsPerPrice);
                if (parameters.TakeProfitPercent is { } takeProfit && estimatedReturn >= takeProfit)
                    return new("Sell", "TakeProfitReached", Quantity: portfolio.Quantity,
                        Threshold: portfolio.EntryCost * (1m + takeProfit / 100m) / proceedsPerPrice);
            }
            if (portfolio.BarsHeld >= parameters.HoldingBars)
                return new("Sell", Version == "1" ? "HoldingPeriodReached" : "MaximumHoldingPeriodReached", Quantity: portfolio.Quantity);
            if (parameters.ScaleInLossPercent is { } loss && estimatedReturn <= -loss &&
                portfolio.AdditionalEntries == 0 && portfolio.Cash > 0)
                return new("Buy", "ScaleInLossReached", portfolio.Cash * parameters.ScaleInAllocationPercent!.Value / 100m,
                    Threshold: portfolio.EntryCost * (1m - loss / 100m) / proceedsPerPrice);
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
