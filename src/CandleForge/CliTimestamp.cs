using System.Globalization;

namespace CandleForge;

internal static class CliTimestamp
{
    /// <summary>
    public static DateTimeOffset ParseUtc(string value)
    {
        if (!value.EndsWith('Z') || !DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var timestamp))
            throw new ArgumentException("Timestamps must use ISO 8601 UTC with a trailing Z.");
        return timestamp;
    }
}
