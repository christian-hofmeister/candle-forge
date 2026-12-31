using CandleForge.Application.Contracts;
using CandleForge.Domain;
using Xunit;

namespace CandleForge.Tests;

public sealed class ImportRecoveryTests
{
    private static readonly DateTimeOffset Start = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static ImportWork Work(ImportWorkState state = ImportWorkState.Running, long nextRow = 0) => new(
        Guid.NewGuid(), new("BTCUSDT", 60, Start, Start.AddMinutes(2), MarketProviders.BinanceSpot),
        new("https://example.test/month.zip", new string('a', 64)), state, nextRow, 0, Start, null);

    [Fact]
    public void NormalizesContentIdentityAndDistinguishesUnavailableChecksum()
    {
        var source = new ImportSource("https://example.test/a.zip", new string('A', 64));
        Assert.Equal(new string('a', 64), source.ContentSha256);
        Assert.Equal("Unavailable", source.ChecksumStatus);
        Assert.Null(source.PublishedSha256);
        var published = new ImportSource(source.Origin, source.ContentSha256, new string('A', 64));
        Assert.Equal("Published", published.ChecksumStatus);
        Assert.NotEqual(source, published);
        Assert.Throws<ArgumentException>(() => new ImportSource(source.Origin, source.ContentSha256, new string('b', 64)));
    }

    [Theory]
    [InlineData("relative.zip", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("file:///a.zip", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("https://user:password@example.test/a.zip", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("https://example.test/a.zip#fragment", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("https://example.test/a.zip", "not-a-digest")]
    public void RejectsInvalidSourceMetadata(string origin, string hash) =>
        Assert.Throws<ArgumentException>(() => new ImportSource(origin, hash));

    [Theory]
    [InlineData(ImportWorkState.Pending, ImportWorkState.Running)]
    [InlineData(ImportWorkState.Running, ImportWorkState.Running)]
    [InlineData(ImportWorkState.Failed, ImportWorkState.Running)]
    [InlineData(ImportWorkState.Cancelled, ImportWorkState.Running)]
    [InlineData(ImportWorkState.Running, ImportWorkState.Cancelled)]
    [InlineData(ImportWorkState.Running, ImportWorkState.Failed)]
    public void AllowsExplicitStartResumeAndFailureTransitions(ImportWorkState from, ImportWorkState to) =>
        Work(from).ValidateTransition(to, to == ImportWorkState.Failed ? "InvalidDataException" : null);

    [Theory]
    [InlineData(ImportWorkState.Completed, ImportWorkState.Running)]
    [InlineData(ImportWorkState.Pending, ImportWorkState.Failed)]
    [InlineData(ImportWorkState.Running, ImportWorkState.Completed)]
    [InlineData(ImportWorkState.Running, ImportWorkState.Pending)]
    public void RejectsInvalidTransitionsAndSeparateCompletion(ImportWorkState from, ImportWorkState to) =>
        Assert.Throws<InvalidOperationException>(() => Work(from).ValidateTransition(to, null));

    [Fact]
    public void StoresErrorCodesRatherThanExceptionMessages()
    {
        Assert.Throws<ArgumentException>(() => Work().ValidateTransition(ImportWorkState.Failed, "Exception with connection details"));
        Assert.Throws<ArgumentException>(() => Work().ValidateTransition(ImportWorkState.Failed, null));
        Assert.Throws<ArgumentException>(() => Work().ValidateTransition(ImportWorkState.Cancelled, "Cancelled"));
    }

    [Fact]
    public void RecordOffsetIsNotCandleCountOrVerifiedCoverage()
    {
        var work = Work(nextRow: 100);
        // Three source records consumed, but only one candle falls in the requested page.
        new SourceImportPage(100, 103, Start, Start.AddMinutes(2), [new(Start, 1, 1, 1, 1, 0)], 1, true).Validate(work);
        new SourceImportPage(100, 100, Start, Start.AddMinutes(2), [], 2, true).Validate(work);
        Assert.Throws<ArgumentException>(() => new SourceImportPage(99, 103, Start, Start.AddMinutes(2), [], 2, true).Validate(work));
        Assert.Throws<ArgumentException>(() => new SourceImportPage(100, 100, Start, Start.AddMinutes(2), [], 2, false).Validate(work));
        Assert.Throws<ArgumentException>(() => new SourceImportPage(100, 103, Start, Start.AddMinutes(2), [], 2, false).Validate(work));
        Assert.Throws<ArgumentException>(() => new SourceImportPage(100, 103, Start, Start.AddMinutes(1), [], 1, true).Validate(work));
    }

    [Fact]
    public void RejectsUnreconciledUnorderedAndOutOfRangePages()
    {
        var work = Work();
        Candle first = new(Start, 1, 1, 1, 1, 0);
        Candle second = new(Start.AddMinutes(1), 1, 1, 1, 1, 0);
        var page = new SourceImportPage(0, 2, Start, Start.AddMinutes(2), [first, second], 0, true);
        page.Validate(work);
        Assert.Throws<ArgumentException>(() => (page with { MissingIntervals = 1 }).Validate(work));
        Assert.Throws<ArgumentException>(() => (page with { Candles = [second, first] }).Validate(work));
        Assert.Throws<ArgumentException>(() => (page with { Candles = [first, first] }).Validate(work));
        Assert.Throws<ArgumentException>(() => (page with { Start = Start.AddMinutes(-1) }).Validate(work));
        Assert.Throws<InvalidOperationException>(() => page.Validate(Work(ImportWorkState.Completed)));
    }
}
