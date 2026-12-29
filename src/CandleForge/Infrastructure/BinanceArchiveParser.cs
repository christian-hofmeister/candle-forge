using System.Globalization;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using CandleForge.Application;
using CandleForge.Domain;

namespace CandleForge.Infrastructure;

public enum BinanceArchiveTimestampUnit { Milliseconds, Microseconds }

public sealed class BinanceArchiveParser : IArchiveCandleParser
{
    private static readonly DateTimeOffset MicrosecondBoundary = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private const string Header = "open_time,open,high,low,close,volume,close_time,quote_volume,count,taker_buy_volume,taker_buy_quote_volume,ignore";

    public IAsyncEnumerable<ArchiveCandleBatch> ParseAsync(
        Stream stream, 
        string source, 
        ImportRequest market,
        DateTimeOffset sourceStart, 
        DateTimeOffset completedThrough, 
        int batchSize, 
        long resumeSourceRow, 
        CancellationToken cancellationToken)
         => ParseAsync(
            stream, 
            source, 
            market, 
            // Determine the timestamp unit based on the source start year.
            sourceStart.Year >= 2025 ? BinanceArchiveTimestampUnit.Microseconds : BinanceArchiveTimestampUnit.Milliseconds,
            completedThrough, 
            batchSize, 
            cancellationToken, 
            resumeSourceRow);

    // Reuse the parser's bounded container checks at the download handoff. Record
    // validation and decompressed entry CRC checks still occur during parsing.
    internal static void ValidateArchiveStructure(Stream stream, string source)
    {
        using var archive = OpenArchive(stream, source);
        using var entry = OpenEntry(GetEntry(archive, source), source);
    }

    public async IAsyncEnumerable<ArchiveCandleBatch> ParseAsync(
        Stream archiveStream, 
        string source,
        ImportRequest request, 
        BinanceArchiveTimestampUnit timestampUnit, 
        DateTimeOffset completedThrough,
        int batchSize = 1000, 
        [EnumeratorCancellation] CancellationToken cancellationToken = default, long resumeSourceRow = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentNullException.ThrowIfNull(archiveStream);
        ArgumentNullException.ThrowIfNull(request);
        if (!archiveStream.CanRead || !archiveStream.CanSeek)
            throw new ArgumentException("Supply a readable, seekable archive stream; nonseekable ZIP buffering is not allowed.", nameof(archiveStream));
        if (request.Provider != MarketProviders.BinanceSpot || request.IntervalSeconds != 60)
            throw new ArgumentException("Binance archives currently support only Spot one-minute requests.", nameof(request));
        if (!Enum.IsDefined(timestampUnit) || completedThrough.Offset != TimeSpan.Zero)
            throw new ArgumentException("Use an explicit timestamp unit and UTC completion cutoff.");
        if (batchSize is < 1 or > 100_000)
            throw new ArgumentOutOfRangeException(nameof(batchSize));
        if (resumeSourceRow < 0) throw new ArgumentOutOfRangeException(nameof(resumeSourceRow));
        cancellationToken.ThrowIfCancellationRequested();

        using var archive = OpenArchive(archiveStream, source);
        var entry = GetEntry(archive, source);
        await using var stream = OpenEntry(entry, source);
        var reader = new ArchiveRecordReader(stream, entry, source);
        var candles = new List<Candle>(batchSize);
        BinanceRecord? previous = null;
        long offset = 0, batchStart = resumeSourceRow;
        var firstLine = true;
        while (await reader.ReadLineAsync(offset, cancellationToken) is { } line)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (firstLine && line == Header)
            {
                firstLine = false;
                continue;
            }
            firstLine = false;
            BinanceRecord record;
            try
            {
                record = ParseRecord(line, timestampUnit);
                if (previous is not null && record.Candle.OpenTime < previous.Candle.OpenTime)
                    throw new InvalidDataException("Records are out of order.");
                if (previous is not null && record.Candle.OpenTime == previous.Candle.OpenTime && record != previous)
                    throw new InvalidDataException("Conflicting duplicate candle.");
            }
            catch (Exception exception) when (exception is ArgumentException or FormatException or OverflowException or InvalidDataException)
            {
                throw new InvalidDataException($"Source '{source}', entry '{entry.FullName}', data record {offset}: {exception.Message}", exception);
            }

            if (offset < resumeSourceRow)
            {
                previous = record;
                offset++;
                continue;
            }
            // Hold a full batch until the next record validates, or EOF validates the ZIP length/CRC.
            if (offset - batchStart == batchSize)
            {
                yield return new(batchStart, offset, candles.ToArray(), false);
                cancellationToken.ThrowIfCancellationRequested();
                batchStart = offset;
                candles.Clear();
            }
            if (record != previous && record.Candle.OpenTime >= request.Start && record.Candle.OpenTime < request.End &&
                record.Candle.OpenTime.AddMinutes(1) <= completedThrough)
                candles.Add(record.Candle);
            previous = record;
            offset++;
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (offset < resumeSourceRow) throw new InvalidDataException($"Source '{source}': checkpoint exceeds validated source length.");
        yield return new(batchStart, offset, candles.ToArray(), true);
    }

    private static ZipArchive OpenArchive(Stream stream, string source)
    {
        try
        {
            // ZipArchive materializes the central directory. Bound it before opening so
            // malformed archives with many entries cannot bypass the streaming memory limit.
            ValidateDirectory(stream);
            return new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException)
        {
            throw new InvalidDataException($"Source '{source}': invalid ZIP archive. {exception.Message}", exception);
        }
    }

    private static void ValidateDirectory(Stream stream)
    {
        var tail = new byte[(int)Math.Min(stream.Length, 65_557)];
        stream.Position = stream.Length - tail.Length;
        stream.ReadExactly(tail);
        for (var index = tail.Length - 22; index >= 0; index--)
        {
            var end = tail.AsSpan(index);
            if (System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(end) != 0x06054b50 ||
                index + 22 + System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(end[20..]) != tail.Length)
                continue;
            var disk = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(end[4..]);
            var directoryDisk = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(end[6..]);
            var diskEntries = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(end[8..]);
            var entries = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(end[10..]);
            var size = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(end[12..]);
            var offset = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(end[16..]);
            if (disk != 0 || directoryDisk != 0 || diskEntries != 1 || entries != 1 || size > 4096 ||
                (long)offset + size != stream.Length - tail.Length + index)
                throw new InvalidDataException("Expected a single-entry, single-disk ZIP with a central directory at most 4096 bytes; ZIP64 is unsupported.");
            stream.Position = 0;
            return;
        }
        throw new InvalidDataException("ZIP end directory is missing or truncated.");
    }

    private static ZipArchiveEntry GetEntry(ZipArchive archive, string source)
    {
        try
        {
            if (archive.Entries.Count != 1 || !archive.Entries[0].FullName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Expected exactly one CSV entry.");
            return archive.Entries[0];
        }
        catch (InvalidDataException exception)
        {
            throw new InvalidDataException($"Source '{source}': invalid ZIP directory. {exception.Message}", exception);
        }
    }

    private static Stream OpenEntry(ZipArchiveEntry entry, string source)
    {
        try { return entry.Open(); }
        catch (InvalidDataException exception)
        {
            throw new InvalidDataException($"Source '{source}', entry '{entry.FullName}': cannot open CSV stream.", exception);
        }
    }

    private static BinanceRecord ParseRecord(string line, BinanceArchiveTimestampUnit unit)
    {
        var fields = line.Split(',');
        if (fields.Length != 12)
            throw new InvalidDataException("Expected exactly 12 CSV fields.");
        var openTime = Timestamp(fields[0], unit);
        var closeTime = Timestamp(fields[6], unit);
        if ((openTime >= MicrosecondBoundary) != (unit == BinanceArchiveTimestampUnit.Microseconds))
            throw new InvalidDataException("Timestamp unit does not match the Spot archive date.");
        var precision = unit == BinanceArchiveTimestampUnit.Microseconds ? 10 : TimeSpan.TicksPerMillisecond;
        if (openTime.Ticks % TimeSpan.TicksPerMinute != 0 || closeTime != openTime.AddMinutes(1).AddTicks(-precision))
            throw new InvalidDataException("Invalid minute alignment or inclusive closing timestamp.");
        var candle = new Candle(openTime, Number(fields[1]), Number(fields[2]), Number(fields[3]), Number(fields[4]), Number(fields[5]));
        var quoteVolume = Number(fields[7]);
        var trades = long.Parse(fields[8], NumberStyles.None, CultureInfo.InvariantCulture);
        var takerBase = Number(fields[9]);
        var takerQuote = Number(fields[10]);
        return new(candle, closeTime, quoteVolume, trades, takerBase, takerQuote, Number(fields[11]));
    }

    private static DateTimeOffset Timestamp(string value, BinanceArchiveTimestampUnit unit)
    {
        var raw = long.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture);
        return DateTimeOffset.UnixEpoch.AddTicks(checked(raw * (unit == BinanceArchiveTimestampUnit.Microseconds ? 10 : TimeSpan.TicksPerMillisecond)));
    }

    private static decimal Number(string value)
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

    private sealed record BinanceRecord(Candle Candle, DateTimeOffset CloseTime, decimal QuoteVolume,
        long Trades, decimal TakerBase, decimal TakerQuote, decimal Ignore);

    private sealed class ArchiveRecordReader(Stream stream, ZipArchiveEntry entry, string source)
    {
        private readonly byte[] buffer = new byte[4096];
        private int position, available;
        private long bytesRead;
        private uint crc = uint.MaxValue;
        private bool exhausted;

        public async Task<string?> ReadLineAsync(long offset, CancellationToken cancellationToken)
        {
            try { return await ReadCoreAsync(cancellationToken); }
            catch (Exception exception) when (exception is IOException or InvalidDataException)
            {
                throw new InvalidDataException($"Source '{source}', entry '{entry.FullName}', data record {offset}: {exception.Message}", exception);
            }
        }

        private async Task<string?> ReadCoreAsync(CancellationToken cancellationToken)
        {
            var line = new System.Text.StringBuilder();
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (position == available)
                {
                    if (exhausted) return null;
                    available = await stream.ReadAsync(buffer, cancellationToken);
                    position = 0;
                    if (available == 0)
                    {
                        exhausted = true;
                        if (bytesRead != entry.Length || ~crc != entry.Crc32)
                            throw new InvalidDataException("ZIP entry length or CRC mismatch.");
                        return line.Length == 0 ? null : line.ToString().TrimEnd('\r');
                    }
                    bytesRead = checked(bytesRead + available);
                    foreach (var value in buffer.AsSpan(0, available))
                    {
                        crc ^= value;
                        for (var bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0);
                    }
                }
                var character = buffer[position++];
                if (character == '\n') return line.ToString().TrimEnd('\r');
                if (character > 127 || line.Length == 4096)
                    throw new InvalidDataException("CSV records must be ASCII and at most 4096 bytes long.");
                line.Append((char)character);
            }
        }
    }
}
