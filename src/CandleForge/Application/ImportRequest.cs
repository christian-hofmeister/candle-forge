using System.Text.RegularExpressions;

namespace CandleForge.Application;

public sealed record ImportRequest
{
    public const string Provider = "coinbase-advanced";
    public string Instrument { get; }
    public int IntervalSeconds { get; }
    public DateTimeOffset Start { get; }
    public DateTimeOffset End { get; }

    public ImportRequest(string instrument, int intervalSeconds, DateTimeOffset start, DateTimeOffset end)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instrument);
        if (!Regex.IsMatch(instrument, "^[A-Z0-9]+-[A-Z0-9]+$", RegexOptions.CultureInvariant))
            throw new ArgumentException("Instrument must be a Coinbase product ID, for example BTC-EUR.");
        if (intervalSeconds is not (60 or 300 or 900 or 1800 or 3600 or 7200 or 14400 or 21600 or 86400))
            throw new ArgumentException("Unsupported candle interval.");
        if (start.Offset != TimeSpan.Zero || end.Offset != TimeSpan.Zero || start >= end)
            throw new ArgumentException("Use a nonempty UTC range [start, end).");
        if (start.Ticks % (intervalSeconds * TimeSpan.TicksPerSecond) != 0 ||
            end.Ticks % (intervalSeconds * TimeSpan.TicksPerSecond) != 0)
            throw new ArgumentException("Time boundaries must align with the candle interval.");
        Instrument = instrument;
        IntervalSeconds = intervalSeconds;
        Start = start;
        End = end;
    }
}
