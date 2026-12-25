using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace CandleForge.Api;

public sealed class UtcTimestampConverter : JsonConverter<DateTimeOffset>
{
    public const string Pattern = @"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]{1,7})?(Z|\+00:00)$";
    private static readonly Regex Syntax = new(Pattern, RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);

    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
            throw new JsonException("Timestamps must be UTC JSON strings.");

        var text = reader.GetString()!;
        var match = Syntax.Match(text);
        if (!match.Success || match.Length != text.Length || !DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var value))
            throw new JsonException("Timestamps must use UTC (Z or +00:00) with at most seven fractional digits.");

        return value;
    }

    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture));
}

public sealed class UtcDateTimeConverter : JsonConverter<DateTime>
{
    private static readonly UtcTimestampConverter TimestampConverter = new();

    public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        TimestampConverter.Read(ref reader, typeof(DateTimeOffset), options).UtcDateTime;

    public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options)
    {
        // Local/unspecified DateTime depends on server timezone and is not an API instant.
        if (value.Kind != DateTimeKind.Utc)
            throw new JsonException("DateTime values must have UTC kind.");
        TimestampConverter.Write(writer, new DateTimeOffset(value), options);
    }
}
