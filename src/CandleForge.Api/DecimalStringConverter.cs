using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace CandleForge.Api;

public sealed class DecimalStringConverter : JsonConverter<decimal>
{
    public const string Pattern = @"^-?(0|[1-9][0-9]*)(\.[0-9]{1,28})?$";
    private const string Format = "0.############################";
    private static readonly Regex Syntax = new(Pattern, RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);

    public override decimal Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
            throw new JsonException("Decimal values must be JSON strings using a decimal point.");

        var text = reader.GetString()!;
        if (!Syntax.IsMatch(text) || !decimal.TryParse(text,
                NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value))
            throw new JsonException("Invalid decimal string or value outside the decimal range.");

        // Decimal parsing can silently round. Compare normalized text to reject precision loss.
        var normalized = text.Contains('.') ? text.TrimEnd('0').TrimEnd('.') : text;
        if (normalized == "-0") normalized = "0";
        if (normalized != value.ToString(Format, CultureInfo.InvariantCulture))
            throw new JsonException("Decimal value cannot be represented exactly.");

        return value;
    }

    public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString(Format, CultureInfo.InvariantCulture));
}
