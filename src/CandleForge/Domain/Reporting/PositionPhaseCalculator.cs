namespace CandleForge.Domain;

public sealed class PositionPhaseCalculator
{
    public IReadOnlyList<PositionPhase> Calculate(IReadOnlyList<TradeFill> fills, decimal markPrice)
    {
        var phases = new List<PositionPhase>();
        var entries = new List<TradeFill>();
        var exits = new List<TradeFill>();
        var quantity = 0m;
        foreach (var fill in fills.OrderBy(fill => fill.Time).ThenBy(fill => fill.DecisionSequence))
        {
            if (fill.Quantity <= 0 || fill.Price <= 0 || fill.Fee < 0)
                throw new InvalidDataException("Invalid fill in position phase.");
            if (fill.Side == "Buy")
            {
                entries.Add(fill);
                quantity += fill.Quantity;
            }
            else if (fill.Side == "Sell" && fill.Quantity <= quantity)
            {
                exits.Add(fill);
                quantity -= fill.Quantity;
                if (quantity == 0)
                {
                    phases.Add(new(phases.Count + 1, entries.ToArray(), exits.ToArray(), fill.Time, markPrice));
                    entries.Clear();
                    exits.Clear();
                }
            }
            else throw new InvalidDataException("Fills do not describe a funded long-only position phase.");
        }
        if (quantity > 0) phases.Add(new(phases.Count + 1, entries.ToArray(), exits.ToArray(), null, markPrice));
        return phases;
    }
}
