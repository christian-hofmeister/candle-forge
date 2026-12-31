using System.Text.RegularExpressions;

namespace CandleForge.Infrastructure.Adapters.Binance;

internal sealed record ArchiveRecordDiagnostic(string Source, string Entry, long Offset, string Reason)
{
    private static readonly object Key = new();
    private static readonly Regex PublicArchive = new(
        @"\Ahttps://data\.binance\.vision/data/spot/(monthly|daily)/klines/[A-Z0-9]+/1m/[A-Z0-9]+-1m-[0-9]{4}-[0-9]{2}(-[0-9]{2})?\.zip\z",
        RegexOptions.CultureInvariant);
    private static readonly Regex PublicEntry = new(
        @"\A[A-Z0-9]+-1m-[0-9]{4}-[0-9]{2}(-[0-9]{2})?\.csv\z", RegexOptions.CultureInvariant);

    public static InvalidDataException Create(string source, string entry, long offset, Exception cause)
    {
        var exception = new InvalidDataException(
            $"Source '{source}', entry '{entry}', data record {offset}: {cause.Message}", cause);
        // Only fixed validation reasons and public archive identifiers may reach CLI output.
        var reason = cause switch
        {
            InvalidDataException { Message: "Invalid minute alignment." } => "Invalid minute alignment.",
            InvalidDataException { Message: "Invalid closing timestamp." } => "Invalid closing timestamp.",
            InvalidDataException { Message: "Timestamp unit does not match the Spot archive date." } => "Timestamp unit does not match the Spot archive date.",
            InvalidDataException { Message: "Records are out of order." } => "Records are out of order.",
            InvalidDataException { Message: "Conflicting duplicate candle." } => "Conflicting duplicate candle.",
            InvalidDataException { Message: "Expected exactly 12 CSV fields." } => "Expected exactly 12 CSV fields.",
            InvalidDataException { Message: "ZIP entry length or CRC mismatch." } => "ZIP entry length or CRC mismatch.",
            InvalidDataException { Message: "CSV records must be ASCII and at most 4096 bytes long." } => "CSV records must be ASCII and at most 4096 bytes long.",
            ArgumentException { Message: "Invalid OHLC prices or volume." } => "Invalid OHLC prices or volume.",
            FormatException => "Invalid numeric field format or precision.",
            OverflowException => "Numeric field exceeds supported range.",
            ArgumentException => "Invalid candle or timestamp value.",
            _ => "Invalid archive record or stream."
        };
        exception.Data[Key] = new ArchiveRecordDiagnostic(
            source.Length <= 512 && PublicArchive.IsMatch(source) ? source : "[redacted]",
            entry.Length <= 128 && PublicEntry.IsMatch(entry) ? entry : "[redacted]",
            offset, reason);
        return exception;
    }

    public static ArchiveRecordDiagnostic? From(Exception exception) =>
        exception.Data[Key] as ArchiveRecordDiagnostic;
}
