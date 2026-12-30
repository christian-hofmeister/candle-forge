using System.Globalization;

namespace CandleForge.Infrastructure.Adapters.Binance;

internal static class BinanceDecimal
{
    public static decimal Parse(string value)
    {
        // Decimal.Parse can round excess fractional digits. Compare its exact fixed-point
        // representation to the input so rounding or underflow cannot silently change data.
        if (value.Length == 0 || value.Any(character => character is not (>= '0' and <= '9') and not '.') || value.Count(c => c == '.') > 1)
            throw new FormatException("Expected an unsigned invariant decimal.");
        var number = decimal.Parse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
        static string Normalize(string text)
        {
            if (text.Contains('.')) text = text.TrimEnd('0').TrimEnd('.');
            text = text.TrimStart('0');
            return text.Length == 0 ? "0" : text.StartsWith('.') ? "0" + text : text;
        }
        if (Normalize(value) != Normalize(number.ToString("0.############################", CultureInfo.InvariantCulture)))
            throw new FormatException("Value cannot be represented exactly as decimal.");
        return number;
    }
}
