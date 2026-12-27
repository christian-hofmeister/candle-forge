namespace CandleForge.Domain;

public sealed record Portfolio(decimal Cash, decimal Quantity, int BarsHeld, decimal EntryCost = 0m,
    int AdditionalEntries = 0, int? BarsSinceStopLoss = null);
