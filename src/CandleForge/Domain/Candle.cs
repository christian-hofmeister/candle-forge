namespace CandleForge.Domain;

public sealed record Candle
{
    public DateTimeOffset OpenTime { get; }
    public decimal Open { get; }
    public decimal High { get; }
    public decimal Low { get; }
    public decimal Close { get; }
    public decimal Volume { get; }

    public Candle(DateTimeOffset openTime, decimal open, decimal high, decimal low, decimal close, decimal volume)
    {
        if (openTime.Offset != TimeSpan.Zero)
            throw new ArgumentException("Candle timestamps must use UTC.", nameof(openTime));
        if (low <= 0 || high < low || open < low || open > high || close < low || close > high || volume < 0)
            throw new ArgumentException("Invalid OHLC prices or volume.");
        OpenTime = openTime;
        Open = open;
        High = high;
        Low = low;
        Close = close;
        Volume = volume;
    }
}
