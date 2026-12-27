namespace CandleForge.Domain;

public static class PositionExitRules
{
    public static decimal NetReturnPercent(decimal close, Portfolio portfolio, decimal feeRate, decimal slippageRate)
    {
        if (portfolio.EntryCost <= 0 || portfolio.Quantity <= 0)
            throw new InvalidDataException("Position exit rules require actual entry cost and holdings.");
        var proceedsPerPrice = portfolio.Quantity * (1m - slippageRate) * (1m - feeRate);
        return (close * proceedsPerPrice / portfolio.EntryCost - 1m) * 100m;
    }

    public static decimal PriceForReturn(decimal returnPercent, Portfolio portfolio, decimal feeRate, decimal slippageRate) =>
        portfolio.EntryCost * (1m + returnPercent / 100m) / (portfolio.Quantity * (1m - slippageRate) * (1m - feeRate));

    public static StrategyDecision? Decide(decimal close, Portfolio portfolio, int holdingBars,
        decimal? takeProfitPercent, decimal? stopLossPercent, decimal feeRate, decimal slippageRate)
    {
        var estimatedReturn = NetReturnPercent(close, portfolio, feeRate, slippageRate);
        if (stopLossPercent is { } stop && estimatedReturn <= -stop)
            return new("Sell", "StopLossReached", Quantity: portfolio.Quantity,
                Threshold: PriceForReturn(-stop, portfolio, feeRate, slippageRate));
        if (takeProfitPercent is { } profit && estimatedReturn >= profit)
            return new("Sell", "TakeProfitReached", Quantity: portfolio.Quantity,
                Threshold: PriceForReturn(profit, portfolio, feeRate, slippageRate));
        return portfolio.BarsHeld >= holdingBars
            ? new("Sell", "MaximumHoldingPeriodReached", Quantity: portfolio.Quantity) : null;
    }
}
