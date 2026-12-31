using System.IO.Compression;
using System.Text;
using CandleForge.Application.Configuration;
using CandleForge.Application.Contracts;
using CandleForge.Application.UseCases;
using CandleForge.Domain;
using CandleForge.Infrastructure.Adapters.Binance;
using Microsoft.Extensions.Options;
using Xunit;

namespace CandleForge.Tests;

public sealed class SourcePageAssemblerTests
{
    private static readonly DateTimeOffset Start = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static Candle At(int minute) => new(Start.AddMinutes(minute), 1, 2, 1, 1.5m, 0);
    private static ImportWork Work() => new(Guid.NewGuid(), new("BTCUSDT", 60, Start, Start.AddMinutes(6), MarketProviders.BinanceSpot),
        new("https://example.test/a.zip", new string('a', 64)), ImportWorkState.Running, 0, 1, Start, null);
    private static SourcePageAssembler Assembler(int candles = 2, int records = 1000) =>
        new(Options.Create(new ArchivePersistenceOptions { MaxCandlesPerPage = candles, MaxSourceBatchRecords = records }));

    [Fact]
    public async Task MapsGapsAndFilteredRecordsToConsecutiveAtomicPages()
    {
        var pages = await Collect(Work(), Batches(new ArchiveCandleBatch(0, 2, [At(0), At(1)], false), new(2, 10, [], false), new(10, 12, [At(3), At(5)], true)));
        Assert.Equal(2, pages.Count);
        Assert.Equal((0L, 10L, Start, Start.AddMinutes(3), 1, false),
            (pages[0].SourceRowStart, pages[0].SourceRowEnd, pages[0].Start, pages[0].End, pages[0].MissingIntervals, pages[0].IsFinal));
        Assert.Equal((10L, 12L, Start.AddMinutes(3), Start.AddMinutes(6), 1, true),
            (pages[1].SourceRowStart, pages[1].SourceRowEnd, pages[1].Start, pages[1].End, pages[1].MissingIntervals, pages[1].IsFinal));
    }

    [Fact]
    public async Task ActualZipParserPreservesFilteredAndDuplicatePositionsDuringPageMapping()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            var entry = zip.CreateEntry("fixture.csv");
            entry.LastWriteTime = Start;
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            foreach (var minute in new[] { 0, 1, 1, 2, 4, 5 })
            {
                var open = Start.AddMinutes(minute).ToUnixTimeMilliseconds() * 1000;
                writer.Write(FormattableString.Invariant($"{open},1,2,1,1.5,0,{open + 60_000_000 - 1},0,0,0,0,0\n"));
            }
        }
        stream.Position = 0;
        var work = Work() with { Market = new("BTCUSDT", 60, Start.AddMinutes(1), Start.AddMinutes(5), MarketProviders.BinanceSpot) };
        var input = new BinanceArchiveParser().ParseAsync(stream, "fixture.zip", work.Market,
            BinanceArchiveTimestampUnit.Microseconds, Start.AddDays(1), 2);
        var pages = await Collect(work, input);
        Assert.Equal(2, pages.Count);
        Assert.Equal(4, pages[0].SourceRowEnd);
        Assert.Equal(Start.AddMinutes(4), pages[0].End);
        Assert.Equal(1, pages[0].MissingIntervals);
        Assert.Equal(6, pages[1].SourceRowEnd);
        Assert.Equal(3, pages.Sum(page => page.Candles.Count));
    }

    [Fact]
    public async Task EmptyPrefixAndTailConsumeOffsetsWithoutBufferingOrInventingCandles()
    {
        var pages = await Collect(Work(), Batches(new ArchiveCandleBatch(0, 1000, [], false), new(1000, 1002, [At(0), At(5)], false), new(1002, 2002, [], true)));
        var final = Assert.Single(pages);
        Assert.Equal(2002, final.SourceRowEnd);
        Assert.Equal(4, final.MissingIntervals);
        Assert.Equal(2, final.Candles.Count);
        Assert.True(final.IsFinal);
    }

    [Fact]
    public async Task DeduplicatedBoundaryRecordsRetainTheirSourceOffsets()
    {
        var pages = await Collect(Work(), Batches(new ArchiveCandleBatch(0, 1, [At(0)], false), new(1, 2, [], false), new(2, 3, [At(1)], true)), Assembler(1));
        Assert.Equal(2, pages.Count);
        Assert.Equal(2, pages[0].SourceRowEnd);
        Assert.Equal(2, pages[1].SourceRowStart);
        Assert.Equal(3, pages[1].SourceRowEnd);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    public async Task EmptyFinalSourceRetainsMissingIntervals(int rows)
    {
        var final = Assert.Single(await Collect(Work(), Batches(new ArchiveCandleBatch(0, rows, [], true))));
        Assert.Equal(6, final.MissingIntervals);
        Assert.Empty(final.Candles);
        Assert.Equal(rows, final.SourceRowEnd);
    }

    [Fact]
    public async Task ResumesUsingBothCommittedSourceOffsetAndTimeBoundary()
    {
        var work = Work() with { NextSourceRow = 10, LastPageEnd = Start.AddMinutes(2) };
        var final = Assert.Single(await Collect(work, Batches(new ArchiveCandleBatch(10, 12, [At(2), At(5)], true))));
        Assert.Equal(10, final.SourceRowStart);
        Assert.Equal(Start.AddMinutes(2), final.Start);
        Assert.Equal(2, final.MissingIntervals);
    }

    [Theory]
    [InlineData("offset")]
    [InlineData("backward-offset")]
    [InlineData("zero-progress")]
    [InlineData("record-limit")]
    [InlineData("candle-limit")]
    [InlineData("candle-count")]
    [InlineData("outside")]
    [InlineData("unaligned")]
    [InlineData("unordered")]
    [InlineData("duplicate")]
    public async Task RejectsInvalidInputBeforeEmittingPages(string kind)
    {
        var batch = kind switch
        {
            "offset" => new ArchiveCandleBatch(1, 2, [At(0)], true),
            "backward-offset" => new(0, -1, [], true),
            "zero-progress" => new(0, 0, [], false),
            "record-limit" => new(0, 1001, [], true),
            "candle-limit" => new(0, 3, [At(0), At(1), At(2)], true),
            "candle-count" => new(0, 0, [At(0)], true),
            "outside" => new(0, 1, [At(6)], true),
            "unaligned" => new(0, 1, [new(Start.AddSeconds(1), 1, 1, 1, 1, 0)], true),
            "unordered" => new(0, 2, [At(1), At(0)], true),
            _ => new(0, 2, [At(0), At(0)], true)
        };
        await Assert.ThrowsAsync<InvalidDataException>(() => Collect(Work(), Batches(batch)));
    }

    [Fact]
    public async Task RejectsDuplicateCandlesAcrossBatches()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => Collect(Work(), Batches(new ArchiveCandleBatch(0, 1, [At(0)], false), new(1, 2, [At(0)], true))));
    }

    [Fact]
    public async Task MissingFinalMarkerCannotFinalizeAFullPage()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => Collect(Work(), Batches(new ArchiveCandleBatch(0, 2, [At(0), At(5)], false))));
    }

    [Fact]
    public async Task RejectsRecordsAfterFinalMarkerAndLateProducerFailure()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => Collect(Work(), Batches(new ArchiveCandleBatch(0, 1, [At(0)], true), new(1, 2, [At(1)], true))));
        await Assert.ThrowsAsync<IOException>(() => Collect(Work(), Broken()));
        static async IAsyncEnumerable<ArchiveCandleBatch> Broken()
        {
            yield return new(0, 1, [At(0)], true);
            await Task.CompletedTask;
            throw new IOException("Simulated late integrity failure.");
        }
    }

    [Fact]
    public async Task DoesNotEmitFinalPageAfterCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in Assembler().AssembleAsync(Work(), Batches(new ArchiveCandleBatch(0, 0, [], true)), cancellation.Token)) { }
        });
    }

    [Fact]
    public async Task StreamsLargeInputWithinTheConfiguredPageSize()
    {
        var work = Work() with { Market = new("BTCUSDT", 60, Start, Start.AddMinutes(10_000), MarketProviders.BinanceSpot) };
        var pageCount = 0;
        await foreach (var page in Assembler(10).AssembleAsync(work, Generate()))
        {
            Assert.InRange(page.Candles.Count, 1, 10);
            pageCount++;
        }
        Assert.Equal(1000, pageCount);
        static async IAsyncEnumerable<ArchiveCandleBatch> Generate()
        {
            for (var row = 0; row < 10_000; row++) yield return new(row, row + 1, [At(row)], row == 9999);
            await Task.CompletedTask;
        }
    }

    [Fact]
    public async Task RequiresRunningWorkAndValidConfiguration()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Collect(Work() with { State = ImportWorkState.Completed }, Batches(new ArchiveCandleBatch(0, 0, [], true))));
        Assert.Throws<ArgumentException>(() => Assembler(0));
        Assert.Throws<ArgumentException>(() => Assembler(records: 100001));
    }

    private static async Task<List<SourceImportPage>> Collect(ImportWork work, IAsyncEnumerable<ArchiveCandleBatch> batches,
        SourcePageAssembler? assembler = null)
    {
        var pages = new List<SourceImportPage>();
        await foreach (var page in (assembler ?? Assembler()).AssembleAsync(work, batches))
        {
            page.Validate(work);
            pages.Add(page);
            work = work with { NextSourceRow = page.SourceRowEnd, LastPageEnd = page.End };
        }
        return pages;
    }

    private static async IAsyncEnumerable<ArchiveCandleBatch> Batches(params ArchiveCandleBatch[] batches)
    {
        foreach (var batch in batches) yield return batch;
        await Task.CompletedTask;
    }
}
