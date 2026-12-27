namespace CandleForge.Domain;

public sealed class TradeExcursionCalculator
{
    private readonly IReadOnlyDictionary<DateTimeOffset, Candle> candles;
    private readonly int intervalSeconds;

    public TradeExcursionCalculator(IReadOnlyList<Candle> snapshot, int intervalSeconds)
    {
        if (intervalSeconds <= 0) throw new ArgumentException("A positive candle interval is required.");
        this.intervalSeconds = intervalSeconds;
        candles = snapshot.ToDictionary(candle => candle.OpenTime);
    }

    public TradeExcursion Calculate(DateTimeOffset entryTime, DateTimeOffset endTime,
        decimal entryPrice, decimal quantity, decimal? exitPrice = null)
    {
        if (entryTime > endTime || entryPrice <= 0 || quantity <= 0 || exitPrice <= 0 ||
            (endTime - entryTime).Ticks % (intervalSeconds * TimeSpan.TicksPerSecond) != 0)
            throw new InvalidDataException("Invalid trade boundaries or prices for excursion calculation.");
        var high = entryPrice;
        var low = entryPrice;
        // At a next-open exit, later highs/lows of the exit candle were never held.
        for (var time = entryTime; time < endTime; time = time.AddSeconds(intervalSeconds))
        {
            if (!candles.TryGetValue(time, out var candle))
                throw new InvalidDataException("The trade's snapshot is incomplete; excursions cannot be calculated.");
            high = Math.Max(high, candle.High);
            low = Math.Min(low, candle.Low);
        }
        // The executed exit itself is known, including any gap and simulated slippage.
        if (exitPrice is { } price)
        {
            high = Math.Max(high, price);
            low = Math.Min(low, price);
        }
        return new((high - entryPrice) * quantity, (high / entryPrice - 1m) * 100m,
            (low - entryPrice) * quantity, (low / entryPrice - 1m) * 100m);
    }
}
