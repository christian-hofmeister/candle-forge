using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;
using CandleForge.Application.UseCases;
using Xunit;

namespace CandleForge.Tests;

public sealed class HistoricalVerificationTests
{
    private static readonly DateTimeOffset Start = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Start.AddDays(1);
    }

    private sealed class Reader(MarketCoverage? coverage, params VerificationRow[] rows) : IVerificationReader, IVerificationSnapshot
    {
        public MarketCoverage? Coverage => coverage;
        public bool UniqueIdentityEnforced => true;
        public long ProvenanceConflicts => 0;
        public long OmittedProvenance => 0;
        public IReadOnlyList<VerificationProvenance> Provenance => [];
        public Task<IVerificationSnapshot> OpenAsync(ImportRequest market, CancellationToken cancellationToken) =>
            Task.FromResult<IVerificationSnapshot>(this);
        public Task<IReadOnlyList<VerificationRow>> ReadPageAsync(DateTimeOffset start, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<VerificationRow>>(rows.Where(x => x.OpenTime >= start).Take(Math.Min(limit, 2)).ToArray());
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static ImportRequest Request() => new("BTCUSDT", 60, Start, Start.AddMinutes(6), MarketProviders.BinanceSpot);
    private static VerificationRow Row(int minute, bool valid = true, long copies = 1) => new(Start.AddMinutes(minute), copies, valid);

    [Fact]
    public async Task AccountsForListingExceptionsAndGapsAcrossPages()
    {
        var coverage = new MarketCoverage(Start.AddMinutes(1), Start.AddMinutes(5), Start.AddMinutes(5), "listing record",
            [new(Start.AddMinutes(3), Start.AddMinutes(4), "documented outage")]);
        var report = await new VerifyHistoricalData(new Reader(coverage, Row(1), Row(4)), new Clock())
            .ExecuteAsync(Request(), default);
        Assert.Equal(3, report.Expected);
        Assert.Equal(3, report.ExcludedIntervals);
        Assert.Equal(1, report.Missing);
        Assert.Equal(2, report.Actual);
        Assert.Equal(2, report.ExitCode);
        Assert.Equal(Start.AddMinutes(2), Assert.Single(report.Findings).Start);
    }

    [Fact]
    public async Task UnknownCoverageDoesNotInventMissingCandles()
    {
        var report = await new VerifyHistoricalData(new Reader(null, Row(2)), new Clock()).ExecuteAsync(Request(), default);
        Assert.Equal(0, report.Expected);
        Assert.Equal(0, report.Missing);
        Assert.Equal(6, report.UnknownIntervals);
        Assert.Equal(2, report.ExitCode);
        var status = new MarketStatusReport(report, new(null, null, null, null, null, null, null, null, null));
        Assert.Null(status.CompletenessPercentage);
        Assert.Equal("Unknown", status.CoverageState);
        Assert.Equal("FreshSnapshot", status.FindingsState);
    }

    [Fact]
    public async Task ValidEmptyRangeAndStaleSynchronizationRemainDistinct()
    {
        var coverage = new MarketCoverage(Start.AddMinutes(6), null, Start.AddDays(1), "listing", []);
        var verification = await new VerifyHistoricalData(new Reader(coverage), new Clock()).ExecuteAsync(Request(), default);
        var status = new MarketStatusReport(verification, new(null, null, null, Start, Start, null, null, null, null));
        Assert.Equal("ValidEmptyRange", status.CoverageState);
        Assert.Null(status.CompletenessPercentage);
        Assert.Equal("Stale", status.SyncFreshness);
        Assert.Equal(2, status.ExitCode);
    }

    [Fact]
    public async Task CleanSeriesAndInvalidStoredIdentitiesAreDistinguished()
    {
        var coverage = new MarketCoverage(Start, null, Start.AddMinutes(6), "documented", []);
        var clean = await new VerifyHistoricalData(new Reader(coverage, Enumerable.Range(0, 6).Select(i => Row(i)).ToArray()), new Clock())
            .ExecuteAsync(Request(), default);
        Assert.Equal(0, clean.ExitCode);
        var invalid = await new VerifyHistoricalData(new Reader(coverage, Row(0, false, 2), Row(2)), new Clock())
            .ExecuteAsync(Request(), default);
        Assert.Equal(2, invalid.Invalid);
        Assert.Equal(4, invalid.Missing);
        Assert.Equal(2, invalid.ExitCode);
    }

    [Fact]
    public async Task RejectsFormingIntervals()
    {
        var request = new ImportRequest("BTCUSDT", 60, Start.AddDays(1), Start.AddDays(1).AddMinutes(1), MarketProviders.BinanceSpot);
        await Assert.ThrowsAsync<ArgumentException>(() => new VerifyHistoricalData(new Reader(null), new Clock()).ExecuteAsync(request, default));
    }
}
