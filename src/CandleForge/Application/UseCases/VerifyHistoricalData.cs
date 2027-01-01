using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;

namespace CandleForge.Application.UseCases;

public sealed class VerifyHistoricalData(
    IVerificationReader reader, 
    TimeProvider clock)
{
    public async Task<VerificationReport> ExecuteAsync(ImportRequest market, CancellationToken cancellationToken)
    {
        var verifiedAt = clock.GetUtcNow();
        var cutoff = verifiedAt.UtcTicks / (market.IntervalSeconds * TimeSpan.TicksPerSecond)
            * (market.IntervalSeconds * TimeSpan.TicksPerSecond);
        if (market.End.UtcTicks > cutoff)
            throw new ArgumentException("Verification requires completed candles before the current interval.");

        await using var snapshot = await reader.OpenAsync(market, cancellationToken);
        return await VerifySnapshotAsync(market, snapshot, verifiedAt, cancellationToken);
    }

    internal static async Task<VerificationReport> VerifySnapshotAsync(ImportRequest market,
        IVerificationSnapshot snapshot, DateTimeOffset verifiedAt, CancellationToken cancellationToken)
    {
        var step = TimeSpan.FromSeconds(market.IntervalSeconds);
        var segments = CoverageSegments(market, snapshot.Coverage, step);
        var findings = new List<VerificationFinding>();
        long omitted = 0, actual = 0, invalid = 0, missing = 0, expected = 0, unknown = 0, excluded = 0, unexpected = 0;
        void Add(string kind, DateTimeOffset start, DateTimeOffset end, string detail)
        {
            if (findings.Count < 1000) findings.Add(new(kind, start, end, detail));
            else omitted++;
        }
        foreach (var segment in segments)
        {
            var count = (segment.End - segment.Start).Ticks / step.Ticks;
            if (segment.Kind == "Expected") expected += count;
            else if (segment.Kind == "Unknown")
            {
                unknown += count;
                Add("UnknownCoverage", segment.Start, segment.End, "No documented trading coverage.");
            }
            else excluded += count;
        }

        void Gap(DateTimeOffset start, DateTimeOffset end)
        {
            foreach (var segment in segments)
            {
                if (segment.Kind != "Expected") continue;
                var from = start > segment.Start ? start : segment.Start;
                var until = end < segment.End ? end : segment.End;
                if (from >= until) continue;
                missing += (until - from).Ticks / step.Ticks;
                Add("Missing", from, until, "Expected candles are absent.");
            }
        }

        var segmentIndex = 0;
        var cursor = market.Start;
        var queryStart = market.Start;
        while (queryStart < market.End)
        {
            var page = await snapshot.ReadPageAsync(queryStart, 2000, cancellationToken);
            if (page.Count == 0) break;
            foreach (var row in page)
            {
                cancellationToken.ThrowIfCancellationRequested();
                actual += row.Copies;
                if (row.Copies > 1)
                {
                    invalid += row.Copies - 1;
                    Add("DuplicateStoredIdentity", row.OpenTime, row.OpenTime, "Multiple stored rows share a candle identity.");
                }
                var aligned = row.OpenTime.UtcTicks % step.Ticks == 0;
                var valid = row.ValuesValid;
                if (!aligned || !valid)
                {
                    invalid++;
                    Add(!aligned ? "Boundary" : "InvalidValues", row.OpenTime, row.OpenTime,
                        !aligned ? "Opening time is not interval aligned." : "Invalid OHLC or volume.");
                }
                if (!aligned) continue;
                while (segmentIndex < segments.Count - 1 && row.OpenTime >= segments[segmentIndex].End) segmentIndex++;
                if (segments[segmentIndex].Kind == "Excluded")
                {
                    unexpected += row.Copies;
                    Add("UnexpectedCandle", row.OpenTime, row.OpenTime + step, "Candle lies outside documented trading coverage.");
                }
                if (row.OpenTime > cursor) Gap(cursor, row.OpenTime);
                cursor = row.OpenTime + step;
            }
            var last = page[^1].OpenTime;
            if (last < queryStart) throw new InvalidDataException("Verification reader did not advance.");
            // PostgreSQL timestamps have microsecond precision.
            queryStart = last.AddTicks(10);
        }
        if (cursor < market.End) Gap(cursor, market.End);
        if (snapshot.ProvenanceConflicts > 0)
            Add("ConflictingProvenance", market.Start, market.End, "Overlapping archive work references different revisions of the same origin.");
        if (!snapshot.UniqueIdentityEnforced)
            Add("UniquenessNotEnforced", market.Start, market.End, "The candle identity unique index is absent.");
        var execution = await snapshot.CompleteAsync(verifiedAt, cancellationToken);
        return new(verifiedAt, market, snapshot.Coverage, snapshot.UniqueIdentityEnforced, actual, expected,
            missing, invalid, unknown, excluded, unexpected, snapshot.ProvenanceConflicts, snapshot.Provenance, snapshot.OmittedProvenance, findings, omitted)
        { ArchiveAnomalies = snapshot.ArchiveAnomalies, Execution = execution };
    }

    private static IReadOnlyList<(DateTimeOffset Start, DateTimeOffset End, string Kind)> CoverageSegments(
        ImportRequest market, MarketCoverage? coverage, TimeSpan step)
    {
        var boundaries = new SortedSet<DateTimeOffset> { market.Start, market.End };
        if (coverage is not null)
        {
            foreach (var time in new[] { coverage.ListedAt, coverage.DocumentedUntil }
                         .Concat(coverage.DelistedAt is { } end ? [end] : Array.Empty<DateTimeOffset>())
                         .Concat(coverage.Exceptions.SelectMany(x => new[] { x.Start, x.End })))
            {
                if (time.Offset != TimeSpan.Zero || time.UtcTicks % step.Ticks != 0)
                    throw new InvalidDataException("Coverage metadata must use aligned UTC boundaries.");
                if (time > market.Start && time < market.End) boundaries.Add(time);
            }
        }
        var points = boundaries.ToArray();
        var segments = new List<(DateTimeOffset, DateTimeOffset, string)>();
        for (var i = 0; i < points.Length - 1; i++)
        {
            var start = points[i];
            var kind = coverage is null ? "Unknown" :
                start < coverage.ListedAt || coverage.DelistedAt is { } delisted && start >= delisted ? "Excluded" :
                start >= coverage.DocumentedUntil ? "Unknown" :
                coverage.Exceptions.Any(x => start >= x.Start && start < x.End) ? "Excluded" : "Expected";
            segments.Add((start, points[i + 1], kind));
        }
        return segments;
    }
}
