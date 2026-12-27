namespace CandleForge.Domain;

public sealed class TradeReportCalculator
{
    public TradeReport Calculate(IReadOnlyList<TradeFill> fills, decimal finalClose)
    {
        if (finalClose <= 0) throw new ArgumentException("A positive final mark price is required.");
        var lots = new Queue<OpenTrade>();
        var closed = new List<ClosedTrade>();
        foreach (var fill in fills.OrderBy(fill => fill.Time).ThenBy(fill => fill.DecisionSequence))
        {
            if (fill.Quantity <= 0 || fill.Price <= 0 || fill.Fee < 0)
                throw new InvalidDataException("Invalid persisted fill values.");
            if (fill.Side == "Buy")
            {
                lots.Enqueue(new(fill.Time, fill.Quantity, fill.Price, fill.Fee, fill.DecisionReason, finalClose));
                continue;
            }
            if (fill.Side != "Sell" || fill.Quantity > lots.Sum(lot => lot.Quantity))
                throw new InvalidDataException("Fills do not describe a funded long-only portfolio.");
            var quantity = fill.Quantity;
            var fee = fill.Fee;
            // FIFO also handles partial exits. The final fragment retains fee rounding remainders.
            while (quantity > 0)
            {
                var lot = lots.Dequeue();
                var matched = Math.Min(quantity, lot.Quantity);
                var entryFee = matched == lot.Quantity ? lot.EntryFee : lot.EntryFee * matched / lot.Quantity;
                var exitFee = matched == quantity ? fee : fee * matched / quantity;
                closed.Add(new(lot.EntryTime, fill.Time, matched, lot.EntryPrice, fill.Price, entryFee, exitFee,
                    lot.EntryReason, fill.DecisionReason));
                quantity -= matched;
                fee -= exitFee;
                if (matched < lot.Quantity)
                {
                    // The remainder of the oldest lot must stay before any later entries.
                    var remaining = new[] { lot with { Quantity = lot.Quantity - matched, EntryFee = lot.EntryFee - entryFee } };
                    lots = new Queue<OpenTrade>(remaining.Concat(lots));
                }
            }
        }
        return new(closed, lots.ToArray());
    }
}
