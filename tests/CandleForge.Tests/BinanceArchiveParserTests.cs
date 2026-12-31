using System.Globalization;
using System.IO.Compression;
using System.Text;
using CandleForge.Application.Contracts;
using CandleForge.Infrastructure.Adapters.Binance;
using Xunit;

namespace CandleForge.Tests;

public sealed class BinanceArchiveParserTests
{
    private static readonly DateTimeOffset Start = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static ImportRequest Request(DateTimeOffset? start = null, int minutes = 10) =>
        new("BTCUSDT", 60, start ?? Start, (start ?? Start).AddMinutes(minutes), MarketProviders.BinanceSpot);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConvertsExplicitUnitsAndPreservesInclusiveClosePrecision(bool microseconds)
    {
        var start = microseconds ? Start : Start.AddMinutes(-1);
        using var zip = Archive(Row(start, microseconds));
        var batches = await Parse(zip, Request(start, 1), microseconds: microseconds);
        var candle = Assert.Single(Assert.Single(batches).Candles);
        Assert.Equal(start, candle.OpenTime);
        Assert.Equal(1.25m, candle.Open);
        Assert.Equal(0m, candle.Volume);
        Assert.True(batches[0].IsFinal);
        Assert.Equal(1, batches[0].SourceRowEnd);
        Assert.True(zip.CanRead);
    }

    [Fact]
    public async Task ResumesAcrossHistoricalSeptember2017CloseBoundary()
    {
        const string historical = "1504713540000,4603.74000000,4619.43000000,4603.74000000,4619.43000000,0.27733300,1504713600000,1277.13769335,2,0.02349700,108.54274671,11146.71897399";
        var time = DateTimeOffset.FromUnixTimeMilliseconds(1504713540000);
        const int historicalOffset = 8159;
        const int checkpoint = 7000;
        var start = time.AddMinutes(-historicalOffset);
        var records = Enumerable.Range(0, historicalOffset).Select(i => Row(start.AddMinutes(i), false))
            .Append(historical).Append(Row(time.AddMinutes(1), false));
        using var zip = Archive(string.Join('\n', records));
        var batches = new List<ArchiveCandleBatch>();
        await foreach (var batch in new BinanceArchiveParser().ParseAsync(zip, "fixture.zip",
            Request(start, historicalOffset + 2), BinanceArchiveTimestampUnit.Milliseconds, time.AddMinutes(2),
            batchSize: 1000, resumeSourceRow: checkpoint))
            batches.Add(batch);
        Assert.Equal(checkpoint, batches[0].SourceRowStart);
        Assert.Equal(historicalOffset + 2, batches[^1].SourceRowEnd);
        Assert.True(batches[^1].IsFinal);
        Assert.Equal(historicalOffset + 2 - checkpoint, batches.Sum(batch => batch.Candles.Count));
        Assert.Equal(start.AddMinutes(checkpoint), batches[0].Candles[0].OpenTime);
        var candle = Assert.Single(batches.SelectMany(batch => batch.Candles), c => c.OpenTime == time);
        Assert.Equal(time, candle.OpenTime);
        Assert.Equal(4603.74m, candle.Open);
        Assert.Equal(4619.43m, candle.Close);
        Assert.Equal(0.277333m, candle.Volume);
    }

    [Fact]
    public async Task December2017ShiftedAndShortCandlesAreRetainedAsRejectionsAcrossResume()
    {
        const string shortRow = "1512367200000,11476.87000000,11478.00000000,11476.87000000,11478.00000000,0.28948500,1512367220798,3322.46567959,4,0.28948500,3322.46567959,37184.18214844";
        const string shifted = "1512367220799,11478.00000000,11478.00000000,11478.00000000,11478.00000000,0.00000000,1512367280798,0.00000000,0,0.00000000,0.00000000,37184.17978073";
        var start = DateTimeOffset.FromUnixTimeMilliseconds(1512367200000);
        using var zip = Archive(string.Join('\n', Row(start.AddMinutes(-1), false), shortRow, shifted, Row(start.AddMinutes(2), false)));
        var batches = new List<ArchiveCandleBatch>();
        await foreach (var batch in new BinanceArchiveParser().ParseAsync(zip, "fixture.zip",
            Request(start.AddMinutes(-1), 4), BinanceArchiveTimestampUnit.Milliseconds, start.AddMinutes(3),
            batchSize: 1, resumeSourceRow: 1))
            batches.Add(batch);
        Assert.Equal(4, batches[^1].SourceRowEnd);
        Assert.True(batches[^1].IsFinal);
        var rejected = batches.SelectMany(x => x.Rejections).ToArray();
        Assert.Equal(new long[] { 1, 2 }, rejected.Select(x => x.SourceRow));
        Assert.Equal("InvalidClosingTimestamp", rejected[0].Reason);
        Assert.Equal("InvalidMinuteAlignment", rejected[1].Reason);
        Assert.Equal(shortRow, rejected[0].RawRecord);
        Assert.Equal(shifted, rejected[1].RawRecord);
        Assert.Equal(start.AddMinutes(2), Assert.Single(batches.SelectMany(x => x.Candles)).OpenTime);
    }

    [Theory]
    [InlineData(false, -2, false)]
    [InlineData(false, -1, true)]
    [InlineData(false, 0, true)]
    [InlineData(false, 1, false)]
    [InlineData(true, -2, false)]
    [InlineData(true, -1, true)]
    [InlineData(true, 0, true)]
    [InlineData(true, 1, false)]
    public async Task AcceptsOnlyTwoClosingTimestampConventions(bool microseconds, int offset, bool accepted)
    {
        var time = microseconds ? Start : Start.AddMinutes(-2);
        var fields = Row(time, microseconds).Split(',');
        fields[6] = (time.AddMinutes(1).ToUnixTimeMilliseconds() * (microseconds ? 1000 : 1) + offset)
            .ToString(CultureInfo.InvariantCulture);
        using var zip = Archive(string.Join(',', fields));
        if (accepted)
            Assert.Single(Assert.Single(await Parse(zip, Request(time, 1), microseconds)).Candles);
        else
        {
            var batch = Assert.Single(await Parse(zip, Request(time, 1), microseconds));
            Assert.Empty(batch.Candles);
            Assert.Equal("InvalidClosingTimestamp", Assert.Single(batch.Rejections).Reason);
        }
    }

    [Fact]
    public async Task ClosingBoundaryDoesNotAllowFormingCandlesOrConflictingDuplicates()
    {
        var fields = Row(Start).Split(',');
        fields[6] = (Start.AddMinutes(1).ToUnixTimeMilliseconds() * 1000).ToString(CultureInfo.InvariantCulture);
        var boundary = string.Join(',', fields);
        using var forming = Archive(boundary);
        Assert.Empty(Assert.Single(await Parse(forming, cutoff: Start.AddSeconds(59))).Candles);
        using var duplicate = Archive(string.Join('\n', Row(Start), boundary));
        await Assert.ThrowsAsync<InvalidDataException>(() => Parse(duplicate));
    }

    [Fact]
    public async Task CliDiagnosticIncludesSafePublicArchiveContextAndRecordOffset()
    {
        const string source = "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1m/BTCUSDT-1m-2025-01.zip";
        using var zip = Archive(Row(Start) + "\n" + "invalid", "BTCUSDT-1m-2025-01.csv");
        var exception = await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await foreach (var _ in new BinanceArchiveParser().ParseAsync(zip, source, Request(),
                BinanceArchiveTimestampUnit.Microseconds, Start.AddDays(1))) { }
        });
        var diagnostic = FailureDiagnostics.Describe(exception);
        Assert.Contains(source, diagnostic);
        Assert.Contains("BTCUSDT-1m-2025-01.csv", diagnostic);
        Assert.Contains("data record 1 (zero-based)", diagnostic);
        Assert.Contains("Expected exactly 12 CSV fields.", diagnostic);
    }

    [Fact]
    public async Task CliDiagnosticRedactsUntrustedArchiveNamesAndNumericValues()
    {
        using var zip = Archive(Row(Start).Replace("1.25", "secret-value"), "secret-entry.csv");
        var exception = await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await foreach (var _ in new BinanceArchiveParser().ParseAsync(zip,
                "https://user:secret-password@example.org/archive.zip?token=secret-token", Request(),
                BinanceArchiveTimestampUnit.Microseconds, Start.AddDays(1))) { }
        });
        var diagnostic = FailureDiagnostics.Describe(exception);
        Assert.Contains("Invalid numeric field format or precision.", diagnostic);
        Assert.DoesNotContain("secret", diagnostic);
    }

    [Fact]
    public async Task FiltersRangesAndIncompleteCandlesButCountsAllRecordsAndDuplicates()
    {
        var rows = new[] { Row(Start), Row(Start), Row(Start.AddMinutes(1)), Row(Start.AddMinutes(2)), Row(Start.AddMinutes(3)) };
        using var zip = Archive(string.Join("\r\n", rows));
        var batches = await Parse(zip, Request(Start.AddMinutes(1), 2), batchSize: 2, cutoff: Start.AddMinutes(2));
        Assert.Equal(new long[] { 0, 2, 4 }, batches.Select(b => b.SourceRowStart));
        Assert.Equal(new long[] { 2, 4, 5 }, batches.Select(b => b.SourceRowEnd));
        Assert.Equal(Start.AddMinutes(1), Assert.Single(batches.SelectMany(b => b.Candles)).OpenTime);
        Assert.All(batches.Take(2), batch => Assert.False(batch.IsFinal));
        Assert.True(batches[^1].IsFinal);
    }

    [Fact]
    public async Task IdenticalDuplicatesAcrossBatchBoundariesAreConsumedOnce()
    {
        using var zip = Archive(string.Join('\n', Row(Start), Row(Start), Row(Start.AddMinutes(1))));
        var batches = await Parse(zip, batchSize: 1);
        Assert.Equal(3, batches.Count);
        Assert.Equal(2, batches.Sum(batch => batch.Candles.Count));
        Assert.Empty(batches[1].Candles);
        Assert.Equal(3, batches[^1].SourceRowEnd);
    }

    [Theory]
    [InlineData("de-DE")]
    [InlineData("en-US")]
    public async Task ParsesInvariantDecimals(string culture)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            using var zip = Archive(Row(Start));
            Assert.Equal(1.25m, Assert.Single(Assert.Single(await Parse(zip)).Candles).Open);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Theory]
    [InlineData(1, "1.25000000000000000000000000001")]
    [InlineData(5, "0.00000000000000000000000000001")]
    [InlineData(1, "79228162514264337593543950336")]
    [InlineData(1, "NaN")]
    [InlineData(1, "1e0")]
    [InlineData(1, "0")]
    [InlineData(2, "1")]
    [InlineData(3, "2")]
    [InlineData(5, "-1")]
    [InlineData(7, "-1")]
    [InlineData(8, "1.5")]
    [InlineData(9, "-1")]
    [InlineData(10, "-1")]
    public async Task RejectsInvalidValuesWithContext(int field, string value)
    {
        var fields = Row(Start).Split(',');
        fields[field] = value;
        using var zip = Archive(string.Join(',', fields));
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => Parse(zip));
        Assert.Contains("fixture.zip", error.Message);
        Assert.Contains("fixture.csv", error.Message);
        Assert.Contains("data record 0", error.Message);
    }

    [Fact]
    public async Task ExactDecimalWithExtraTrailingZerosIsAccepted()
    {
        using var zip = Archive(Row(Start).Replace("1.25", "1.2500000000000000000000000000000000"));
        Assert.Equal(1.25m, Assert.Single(Assert.Single(await Parse(zip)).Candles).Open);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RejectsWrongTimestampUnits(bool microseconds)
    {
        using var zip = Archive(Row(Start, microseconds));
        await Assert.ThrowsAsync<InvalidDataException>(() => Parse(zip, microseconds: !microseconds));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RejectsConflictingDuplicatesAndOutOfOrderRecords(bool duplicate)
    {
        var next = duplicate ? Row(Start.AddMinutes(3)).Replace("1.25", "1.3") : Row(Start.AddMinutes(2));
        using var zip = Archive(string.Join('\n', Row(Start.AddMinutes(3)), next));
        await Assert.ThrowsAsync<InvalidDataException>(() => Parse(zip));
    }

    [Theory]
    [InlineData("")]
    [InlineData("\n")]
    [InlineData("1,2,3")]
    [InlineData("open_time,wrong_header")]
    public async Task EmptySourceIsDistinctFromMalformedRecords(string text)
    {
        using var zip = Archive(text);
        if (text.Length == 0)
        {
            var final = Assert.Single(await Parse(zip));
            Assert.True(final.IsFinal);
            Assert.Empty(final.Candles);
            Assert.Equal(0, final.SourceRowEnd);
        }
        else await Assert.ThrowsAsync<InvalidDataException>(() => Parse(zip));
    }

    [Fact]
    public async Task OptionalHeaderDoesNotCountAsDataRecord()
    {
        const string header = "open_time,open,high,low,close,volume,close_time,quote_volume,count,taker_buy_volume,taker_buy_quote_volume,ignore";
        using var zip = Archive(header + "\n" + Row(Start) + "\n");
        Assert.Equal(1, Assert.Single(await Parse(zip)).SourceRowEnd);
    }

    [Fact]
    public async Task LargeGeneratedSourceStaysInBoundedBatchesAndStreamsBeforeEnd()
    {
        const int count = 10_000;
        using var zip = Archive(string.Join('\n', Enumerable.Range(0, count).Select(i => Row(Start.AddMinutes(i)))));
        await using var parser = new BinanceArchiveParser().ParseAsync(zip, "fixture.zip", Request(minutes: count),
            BinanceArchiveTimestampUnit.Microseconds, Start.AddDays(10), 37).GetAsyncEnumerator();
        long offset = 0;
        var candles = 0;
        var finals = 0;
        while (await parser.MoveNextAsync())
        {
            var batch = parser.Current;
            Assert.Equal(offset, batch.SourceRowStart);
            Assert.InRange(batch.SourceRowEnd - batch.SourceRowStart, 1, 37);
            Assert.InRange(batch.Candles.Count, 1, 37);
            offset = batch.SourceRowEnd;
            candles += batch.Candles.Count;
            if (batch.IsFinal) finals++;
            if (offset == 37) Assert.True(zip.Position < zip.Length);
        }
        Assert.Equal(count, candles);
        Assert.Equal(count, offset);
        Assert.Equal(1, finals);
    }

    [Fact]
    public async Task InvalidLaterRecordNeverProducesFinalBatch()
    {
        using var zip = Archive(string.Join('\n', Row(Start), Row(Start.AddMinutes(1)), "truncated"));
        var seen = new List<ArchiveCandleBatch>();
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await foreach (var batch in new BinanceArchiveParser().ParseAsync(zip, "fixture.zip", Request(),
                BinanceArchiveTimestampUnit.Microseconds, Start.AddDays(1), 1)) seen.Add(batch);
        });
        Assert.Single(seen);
        Assert.All(seen, batch => Assert.False(batch.IsFinal));
    }

    [Fact]
    public async Task CancellationBeforeAndBetweenBatchesLeavesCallerStreamOpen()
    {
        using var zip = Archive(string.Join('\n', Row(Start), Row(Start.AddMinutes(1))));
        using var cancellation = new CancellationTokenSource();
        await using var parser = new BinanceArchiveParser().ParseAsync(zip, "fixture.zip", Request(),
            BinanceArchiveTimestampUnit.Microseconds, Start.AddDays(1), 1, cancellation.Token).GetAsyncEnumerator();
        Assert.True(await parser.MoveNextAsync());
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await parser.MoveNextAsync());
        Assert.True(zip.CanRead);
        zip.Position = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Parse(zip, token: cancellation.Token));
    }

    [Fact]
    public async Task RejectsOversizedRecordsAndMalformedZip()
    {
        using var longRecord = Archive(new string('1', 4097));
        await Assert.ThrowsAsync<InvalidDataException>(() => Parse(longRecord));
        using var invalidZip = new MemoryStream([1, 2, 3]);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => Parse(invalidZip));
        Assert.Contains("fixture.zip", error.Message);
    }

    [Fact]
    public async Task DetectsCorruptedEntryCrcBeforeFinalBatch()
    {
        using var archive = Archive(Row(Start));
        var bytes = archive.ToArray();
        var central = FindSignature(bytes, [0x50, 0x4b, 0x01, 0x02]);
        bytes[central + 16] ^= 0xff;
        using var corrupt = new MemoryStream(bytes);
        await Assert.ThrowsAsync<InvalidDataException>(() => Parse(corrupt));
    }

    [Fact]
    public async Task MissingMinutesRemainAbsentAndPartialMinuteCutoffExcludesFormingCandle()
    {
        using var zip = Archive(string.Join('\n', Row(Start), Row(Start.AddMinutes(2))));
        var batch = Assert.Single(await Parse(zip, cutoff: Start.AddMinutes(2).AddSeconds(59)));
        Assert.Equal(Start, Assert.Single(batch.Candles).OpenTime);
        Assert.Equal(2, batch.SourceRowEnd);
    }

    [Fact]
    public async Task EarlyEnumeratorDisposalReleasesEntryAndLeavesArchiveReusable()
    {
        using var zip = Archive(string.Join('\n', Row(Start), Row(Start.AddMinutes(1))));
        await using (var parser = new BinanceArchiveParser().ParseAsync(zip, "fixture.zip", Request(),
            BinanceArchiveTimestampUnit.Microseconds, Start.AddDays(1), 1).GetAsyncEnumerator())
            Assert.True(await parser.MoveNextAsync());
        zip.Position = 0;
        Assert.Equal(2, Assert.Single(await Parse(zip)).Candles.Count);
    }

    [Fact]
    public async Task RejectsTruncatedZipAndUnexpectedEntryLayouts()
    {
        using var valid = Archive(Row(Start));
        using var truncated = new MemoryStream(valid.ToArray()[..^8]);
        await Assert.ThrowsAsync<InvalidDataException>(() => Parse(truncated));
        using var multiple = new MemoryStream();
        using (var zip = new ZipArchive(multiple, ZipArchiveMode.Create, true))
        {
            zip.CreateEntry("one.csv");
            zip.CreateEntry("two.csv");
        }
        multiple.Position = 0;
        await Assert.ThrowsAsync<InvalidDataException>(() => Parse(multiple));
        using var wrong = new MemoryStream();
        using (var zip = new ZipArchive(wrong, ZipArchiveMode.Create, true)) zip.CreateEntry("not-csv.txt");
        wrong.Position = 0;
        await Assert.ThrowsAsync<InvalidDataException>(() => Parse(wrong));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100001)]
    public async Task RejectsInvalidBatchLimits(int size)
    {
        using var zip = Archive(Row(Start));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Parse(zip, batchSize: size));
    }

    [Fact]
    public async Task RejectsUnsupportedProviderIntervalAndNonUtcCutoff()
    {
        using var zip = Archive(Row(Start));
        await Assert.ThrowsAsync<ArgumentException>(() => Parse(zip, new("BTC-EUR", 60, Start, Start.AddMinutes(1))));
        await Assert.ThrowsAsync<ArgumentException>(() => Parse(zip, new("BTCUSDT", 300, Start, Start.AddMinutes(5), MarketProviders.BinanceSpot)));
        await Assert.ThrowsAsync<ArgumentException>(() => Parse(zip, cutoff: Start.ToOffset(TimeSpan.FromHours(1))));
    }

    [Fact]
    public async Task RejectsNonseekableStreamsInsteadOfBufferingEntireArchive()
    {
        using var archive = Archive(Row(Start));
        using var nonseekable = new NonseekableStream(archive.ToArray());
        await Assert.ThrowsAsync<ArgumentException>(() => Parse(nonseekable));
    }

    private sealed class NonseekableStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }

    private static int FindSignature(byte[] bytes, byte[] signature)
    {
        for (var i = 0; i <= bytes.Length - signature.Length; i++)
            if (bytes.AsSpan(i, signature.Length).SequenceEqual(signature)) return i;
        throw new InvalidOperationException("ZIP signature not found.");
    }

    private static string Row(DateTimeOffset time, bool microseconds = true)
    {
        var multiplier = microseconds ? 1000 : 1;
        var open = time.ToUnixTimeMilliseconds() * multiplier;
        var close = time.AddMinutes(1).ToUnixTimeMilliseconds() * multiplier - 1;
        return FormattableString.Invariant($"{open},1.25,2,1,1.5,0,{close},0,0,0,0,0");
    }

    private static MemoryStream Archive(string text, string entryName = "fixture.csv")
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
        using (var writer = new StreamWriter(archive.CreateEntry(entryName).Open(), new UTF8Encoding(false)))
            writer.Write(text);
        stream.Position = 0;
        return stream;
    }

    private static async Task<List<ArchiveCandleBatch>> Parse(Stream zip, ImportRequest? request = null,
        bool microseconds = true, int batchSize = 1000, DateTimeOffset? cutoff = null, CancellationToken token = default)
    {
        var batches = new List<ArchiveCandleBatch>();
        await foreach (var batch in new BinanceArchiveParser().ParseAsync(zip, "fixture.zip", request ?? Request(),
            microseconds ? BinanceArchiveTimestampUnit.Microseconds : BinanceArchiveTimestampUnit.Milliseconds,
            cutoff ?? Start.AddDays(1), batchSize, token)) batches.Add(batch);
        return batches;
    }
}
