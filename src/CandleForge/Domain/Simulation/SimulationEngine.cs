namespace CandleForge.Domain;

public sealed class SimulationEngine
{
    public const string Version = "4";

    public SimulationResult Run(IReadOnlyList<Candle> candles, int intervalSeconds, decimal initialCapital,
        decimal feeRate, decimal slippageRate, ITradingStrategy strategy, CancellationToken cancellationToken)
    {
        if (candles.Count == 0 || intervalSeconds <= 0 || initialCapital <= 0 || feeRate < 0 || feeRate >= 1 || slippageRate < 0 || slippageRate >= 1)
            throw new ArgumentException("Invalid simulation data, capital or execution rates.");
        var cash = initialCapital;
        var quantity = 0m;
        var entryCost = 0m;
        var barsHeld = 0;
        var additionalEntries = 0;
        var peak = initialCapital;
        var drawdown = 0m;
        var fees = 0m;
        var history = new List<Candle>();
        var decisions = new List<DecisionRecord>();
        var orders = new List<OrderRecord>();
        var fills = new List<FillRecord>();
        var equity = new List<EquityPoint>();
        StrategyDecision? pending = null;
        var pendingSequence = 0;
        int? lastStopLossIndex = null;

        for (var index = 0; index < candles.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var candle = candles[index];
            if (index > 0 && candle.OpenTime != candles[index - 1].OpenTime.AddSeconds(intervalSeconds))
                throw new InvalidDataException("Simulation requires consecutive candles; import or repair data gaps first.");

            // Only an earlier close can produce an order for this open. No current high/low/close is used to fill it.
            if (pending is not null)
            {
                var price = candle.Open * (pending.Action == "Buy" ? 1m + slippageRate : 1m - slippageRate);
                var fillQuantity = pending.Action == "Buy" ? pending.Budget / (price * (1m + feeRate)) : pending.Quantity;
                var notional = fillQuantity * price;
                var fee = notional * feeRate;
                // Division/multiplication can round upwards in decimal arithmetic. Clamp within the authorized budget.
                if (pending.Action == "Buy" && notional + fee > pending.Budget)
                {
                    fillQuantity = decimal.Round(fillQuantity, 18, MidpointRounding.ToZero);
                    notional = fillQuantity * price;
                    fee = notional * feeRate;
                }
                if (fillQuantity <= 0 || (pending.Action == "Buy" && (notional + fee > cash || notional + fee > pending.Budget)) ||
                    (pending.Action == "Sell" && fillQuantity > quantity))
                    orders.Add(new(pendingSequence, pending.Action, pending.Budget, pending.Quantity, "Rejected", "InsufficientFundsOrQuantity"));
                else
                {
                    var hadPosition = quantity > 0;
                    if (pending.Action == "Buy")
                    {
                        if (hadPosition) additionalEntries++;
                        else additionalEntries = 0;
                    }
                    entryCost = pending.Action == "Buy" ? entryCost + notional + fee
                        : fillQuantity == quantity ? 0m : entryCost * (quantity - fillQuantity) / quantity;
                    cash += pending.Action == "Buy" ? -(notional + fee) : notional - fee;
                    quantity += pending.Action == "Buy" ? fillQuantity : -fillQuantity;
                    if (!hadPosition || quantity == 0)
                    {
                        barsHeld = 0;
                        if (quantity == 0) additionalEntries = 0;
                    }
                    fees += fee;
                    orders.Add(new(pendingSequence, pending.Action, pending.Budget, pending.Quantity, "Filled", "NextOpen"));
                    fills.Add(new(pendingSequence, candle.OpenTime, pending.Action, price, fillQuantity, fee));
                    if (pending.Action == "Sell" && pending.Reason == "StopLossReached" && quantity == 0)
                        lastStopLossIndex = index;
                }
                pending = null;
            }

            if (quantity > 0) barsHeld++;
            var closeTime = candle.OpenTime.AddSeconds(intervalSeconds);
            var value = cash + quantity * candle.Close;
            peak = Math.Max(peak, value);
            drawdown = Math.Max(drawdown, (peak - value) / peak * 100m);
            equity.Add(new(closeTime, cash, quantity, candle.Close, value));
            history.Add(candle);
            // The next open is this close: N elapsed bars permit a fill exactly N intervals after the stop fill.
            var elapsedSinceStop = lastStopLossIndex is { } stopIndex ? (int?)(index - stopIndex + 1) : null;
            var decision = strategy.Decide(history.AsReadOnly(), new(cash, quantity, barsHeld, entryCost, additionalEntries, elapsedSinceStop));
            decisions.Add(new(index, closeTime, decision.Action, decision.Reason, decision.Budget, decision.Quantity,
                decision.Threshold, candle.Close, cash, quantity));
            if (decision.Action == "Hold") continue;
            var valid = decision.Action switch
            {
                "Buy" => decision.Budget > 0 && decision.Budget <= cash && decision.Quantity == 0,
                "Sell" => decision.Quantity > 0 && decision.Quantity <= quantity && decision.Budget == 0,
                _ => false
            };
            if (!valid)
                orders.Add(new(index, decision.Action, decision.Budget, decision.Quantity, "Rejected", "InvalidStrategyRequest"));
            else if (index == candles.Count - 1)
                orders.Add(new(index, decision.Action, decision.Budget, decision.Quantity, "Cancelled", "EndOfData"));
            else
            {
                pending = decision;
                pendingSequence = index;
            }
        }

        var finalEquity = equity[^1].Equity;
        return new(cash, quantity, finalEquity, (finalEquity / initialCapital - 1m) * 100m, drawdown, fees,
            decisions, orders, fills, equity);
    }
}
