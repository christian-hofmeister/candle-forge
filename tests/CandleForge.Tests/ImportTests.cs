using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;
using CandleForge.Application.UseCases;
using CandleForge.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CandleForge.Tests;

public sealed class ImportTests
{
    private static readonly DateTimeOffset Start = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task PaginatesExclusiveRangeIncludingEmptyPages()
    {
        var source = new Source((_, _) => []);
        var store = new Store();
        var result = await Importer(source, store).ExecuteAsync(new("BTC-EUR", 60, Start, Start.AddMinutes(301)), default);
        Assert.NotEqual(Guid.Empty, result.RunId);
        Assert.Equal(0, result.CandleCount);
        Assert.Equal(301, result.MissingIntervals);
        Assert.Equal(2, result.PageCount);
        Assert.All(store.RunIds, runId => Assert.Equal(result.RunId, runId));
        Assert.Equal(new[] { (Start, Start.AddMinutes(300)), (Start.AddMinutes(300), Start.AddMinutes(301)) }, source.Ranges);
        Assert.Equal(new[] { 300, 1 }, store.Pages.Select(page => page.Missing));
    }

    [Fact]
    public async Task SortsDeduplicatesAndFiltersOverlappingCandles()
    {
        var first = CandleAt(Start);
        var second = CandleAt(Start.AddMinutes(1));
        var store = new Store();
        var source = new Source((_, _) => [second, first, first, CandleAt(Start.AddMinutes(-1)), CandleAt(Start.AddMinutes(3))]);
        var count = await Importer(source, store).ExecuteAsync(new("BTC-EUR", 60, Start, Start.AddMinutes(3)), default);
        Assert.Equal(2, count.CandleCount);
        Assert.Equal(1, count.MissingIntervals);
        Assert.Equal(1, count.PageCount);
        Assert.Equal(new[] { first, second }, store.Pages.Single().Candles);
        Assert.Equal(1, store.Pages.Single().Missing);
    }

    [Fact]
    public async Task RejectsConflictingDuplicatesBeforeWriting()
    {
        var source = new Source((_, _) => [CandleAt(Start), new(Start, 2, 3, 1, 2, 1)]);
        var store = new Store();
        await Assert.ThrowsAsync<InvalidDataException>(() => Importer(source, store)
            .ExecuteAsync(new("BTC-EUR", 60, Start, Start.AddMinutes(1)), default));
        Assert.Empty(store.Pages);
    }

    [Fact]
    public async Task RejectsUnfinishedCandles()
    {
        var source = new Source((_, _) => []);
        var importer = new ImportCandles(source, new TestWriterLock(new Store()), new FixedTime(Start.AddSeconds(30)), NullLogger<ImportCandles>.Instance);
        await Assert.ThrowsAsync<ArgumentException>(() => importer.ExecuteAsync(new("BTC-EUR", 60, Start, Start.AddMinutes(1)), default));
        Assert.Empty(source.Ranges);
    }

    [Fact]
    public async Task StoreFailureStopsPaginationAndSameRangeCanBeRetried()
    {
        var source = new Source((start, _) => [CandleAt(start)]);
        var store = new Store { Fail = true };
        var request = new ImportRequest("BTC-EUR", 60, Start, Start.AddMinutes(301));
        await Assert.ThrowsAsync<IOException>(() => Importer(source, store).ExecuteAsync(request, default));
        Assert.Single(source.Ranges);
        store.Fail = false;
        await Importer(source, store).ExecuteAsync(request, default);
        Assert.Equal(2, store.Pages.Count);
        Assert.Equal(Start, source.Ranges[1].Start);
    }

    [Fact]
    public void RejectsInvalidRangeAndPricesButAllowsZeroVolume()
    {
        Assert.Throws<ArgumentException>(() => new ImportRequest("BTC-EUR", 60, Start.AddSeconds(1), Start.AddMinutes(1)));
        Assert.Throws<ArgumentException>(() => new ImportRequest("BTC-EUR", 60, Start, Start));
        Assert.Throws<ArgumentException>(() => new ImportRequest("BTC-EUR", 61, Start, Start.AddMinutes(1)));
        Assert.Throws<ArgumentException>(() => new Candle(Start, 4, 3, 1, 2, 0));
        Assert.Equal(0, new Candle(Start, 2, 3, 1, 2, 0).Volume);
    }

    private static Candle CandleAt(DateTimeOffset time) => new(time, 1, 2, 1, 2, 0);
    private static ImportCandles Importer(Source source, Store store) =>
        new(source, new TestWriterLock(store), new FixedTime(Start.AddYears(1)), NullLogger<ImportCandles>.Instance);

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class Source(Func<DateTimeOffset, DateTimeOffset, IReadOnlyList<Candle>> response) : ICandleSource
    {
        public List<(DateTimeOffset Start, DateTimeOffset End)> Ranges { get; } = [];
        public Task<IReadOnlyList<Candle>> FetchAsync(ImportRequest request, DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Ranges.Add((start, end));
            return Task.FromResult(response(start, end));
        }
    }

    private sealed class Store : ICandleStore
    {
        public bool Fail { get; set; }
        public List<Guid> RunIds { get; } = [];
        public List<(IReadOnlyList<Candle> Candles, int Missing)> Pages { get; } = [];
        public Task SavePageAsync(ImportRequest request, Guid runId, DateTimeOffset start, DateTimeOffset end,
            IReadOnlyList<Candle> candles, int missingIntervals, CancellationToken cancellationToken)
        {
            if (Fail) throw new IOException("Simulated storage failure.");
            RunIds.Add(runId);
            Pages.Add((candles, missingIntervals));
            return Task.CompletedTask;
        }
    }
}
