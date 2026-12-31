using System.Data;
using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;
using Npgsql;

namespace CandleForge.Infrastructure.Adapters.PostgreSql;

public sealed class PostgresVerificationReader(NpgsqlDataSource dataSource) : IVerificationReader, IMarketStatusReader
{
    public async Task<IVerificationSnapshot> OpenAsync(ImportRequest market, CancellationToken cancellationToken) =>
        (await OpenSnapshotAsync(market, market.End, false, false, cancellationToken)).Snapshot;

    public Task<(ImportRequest Scope, MarketStatusMetadata Metadata, IVerificationSnapshot Snapshot)> OpenStatusAsync(
        ImportRequest market, DateTimeOffset completedCutoff, bool automaticScope, CancellationToken cancellationToken) =>
        OpenSnapshotAsync(market, completedCutoff, true, automaticScope, cancellationToken);

    private async Task<(ImportRequest Scope, MarketStatusMetadata Metadata, IVerificationSnapshot Snapshot)> OpenSnapshotAsync(
        ImportRequest market, DateTimeOffset completedCutoff, bool status, bool automaticScope, CancellationToken cancellationToken)
    {
        var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        NpgsqlTransaction? transaction = null;
        try
        {
            transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
            await using (var readOnly = new NpgsqlCommand("SET TRANSACTION READ ONLY", connection, transaction))
                await readOnly.ExecuteNonQueryAsync(cancellationToken);
            var snapshot = new Snapshot(connection, transaction, market);
            var metadata = status ? await snapshot.ReadStatusAsync(completedCutoff, cancellationToken) : new MarketStatusMetadata(null, null, null, null, null, null, null, null, null);
            if (automaticScope)
            {
                var start = new[] { metadata.EarliestCandle, metadata.RequestedStart, metadata.SyncStart }
                    .Where(x => x.HasValue && x < market.End).Min();
                if (start is { } first)
                {
                    var ticks = market.IntervalSeconds * TimeSpan.TicksPerSecond;
                    market = new ImportRequest(market.Instrument, market.IntervalSeconds,
                        new DateTimeOffset(first.UtcTicks / ticks * ticks, TimeSpan.Zero), market.End, market.Provider);
                }
                snapshot.SetScope(market);
            }
            await snapshot.InitializeAsync(cancellationToken);
            return (market, metadata, snapshot);
        }
        catch
        {
            if (transaction is not null) await transaction.DisposeAsync();
            await connection.DisposeAsync();
            throw;
        }
    }

    private sealed class Snapshot(NpgsqlConnection connection, NpgsqlTransaction transaction, ImportRequest market)
        : IVerificationSnapshot
    {
        public MarketCoverage? Coverage { get; private set; }
        public bool UniqueIdentityEnforced { get; private set; }
        public long ProvenanceConflicts { get; private set; }
        public long OmittedProvenance { get; private set; }
        public IReadOnlyList<VerificationProvenance> Provenance { get; private set; } = [];
        public ArchiveAnomalySummary ArchiveAnomalies { get; private set; } = ArchiveAnomalySummary.Empty;

        public void SetScope(ImportRequest scope) => market = scope;

        public async Task<MarketStatusMetadata> ReadStatusAsync(DateTimeOffset completedCutoff, CancellationToken cancellationToken)
        {
            await using var command = Command("""
                WITH series AS (SELECT id FROM providers WHERE code = $1)
                SELECT
                    (SELECT min(open_time) FROM candles WHERE provider_id = (SELECT id FROM series)
                        AND instrument = $2 AND interval_seconds = $3),
                    (SELECT max(open_time) FROM candles WHERE provider_id = (SELECT id FROM series)
                        AND instrument = $2 AND interval_seconds = $3
                        AND open_time <= $4 - make_interval(secs => $3)),
                    (SELECT min(start_time) FROM (
                        SELECT requested_start AS start_time FROM import_runs WHERE provider_id = (SELECT id FROM series)
                            AND instrument = $2 AND interval_seconds = $3
                        UNION ALL
                        SELECT listed_at FROM market_coverage WHERE provider_id = (SELECT id FROM series)
                            AND instrument = $2 AND interval_seconds = $3
                    ) starts),
                    (SELECT start_time FROM sync_progress WHERE provider_id = (SELECT id FROM series)
                        AND instrument = $2 AND interval_seconds = $3),
                    (SELECT cursor_time FROM sync_progress WHERE provider_id = (SELECT id FROM series)
                        AND instrument = $2 AND interval_seconds = $3),
                    (SELECT max(committed_at) FROM sync_pages WHERE provider_id = (SELECT id FROM series)
                        AND instrument = $2 AND interval_seconds = $3),
                    (SELECT max(finished_at) FROM sync_attempts WHERE provider = $1 AND instrument = $2
                        AND $3 = 60 AND outcome = 'Succeeded'),
                    latest.started_at, latest.outcome
                FROM (SELECT 1) anchor LEFT JOIN LATERAL (
                    SELECT started_at, outcome FROM sync_attempts
                    WHERE provider = $1 AND instrument = $2 AND $3 = 60
                    ORDER BY started_at DESC, id DESC LIMIT 1
                ) latest ON true
                """);
            command.Parameters.AddWithValue(completedCutoff);
            await using var rows = await command.ExecuteReaderAsync(cancellationToken);
            await rows.ReadAsync(cancellationToken);
            DateTimeOffset? Timestamp(int index) => rows.IsDBNull(index) ? null : rows.GetFieldValue<DateTimeOffset>(index);
            return new(Timestamp(0), Timestamp(1), Timestamp(2), Timestamp(3), Timestamp(4),
                Timestamp(5), Timestamp(6), Timestamp(7), rows.IsDBNull(8) ? null : rows.GetString(8));
        }

        private NpgsqlCommand Command(string sql)
        {
            var command = new NpgsqlCommand(sql, connection, transaction);
            command.Parameters.AddWithValue(market.Provider);
            command.Parameters.AddWithValue(market.Instrument);
            command.Parameters.AddWithValue(market.IntervalSeconds);
            return command;
        }

        public async Task InitializeAsync(CancellationToken cancellationToken)
        {
            ArchiveAnomalies = await PostgresArchiveAnomalySummary.ReadAsync(connection, transaction, market, cancellationToken);
            await using (var command = Command("""
                SELECT listed_at, delisted_at, documented_until, evidence FROM market_coverage
                JOIN providers p ON p.id = provider_id
                WHERE p.code = $1 AND instrument = $2 AND interval_seconds = $3
                """))
            await using (var rows = await command.ExecuteReaderAsync(cancellationToken))
            {
                if (await rows.ReadAsync(cancellationToken))
                    Coverage = new(rows.GetFieldValue<DateTimeOffset>(0),
                        rows.IsDBNull(1) ? null : rows.GetFieldValue<DateTimeOffset>(1),
                        rows.GetFieldValue<DateTimeOffset>(2), rows.GetString(3), []);
            }
            if (Coverage is not null)
            {
                var exceptions = new List<CoverageWindow>();
                await using var command = Command("""
                    SELECT start_time, end_time, evidence FROM market_coverage_exceptions
                    JOIN providers p ON p.id = provider_id
                    WHERE p.code = $1 AND instrument = $2 AND interval_seconds = $3
                    ORDER BY start_time LIMIT 1001
                    """);
                await using var rows = await command.ExecuteReaderAsync(cancellationToken);
                while (await rows.ReadAsync(cancellationToken))
                    exceptions.Add(new(rows.GetFieldValue<DateTimeOffset>(0), rows.GetFieldValue<DateTimeOffset>(1), rows.GetString(2)));
                if (exceptions.Count > 1000) throw new InvalidDataException("Too many coverage exceptions.");
                Coverage = Coverage with { Exceptions = exceptions };
            }

            await using (var command = new NpgsqlCommand("""
                SELECT EXISTS (
                    SELECT 1 FROM pg_index i
                    WHERE i.indrelid = 'candles'::regclass AND i.indisunique AND i.indisvalid
                      AND i.indpred IS NULL AND i.indexprs IS NULL AND i.indnkeyatts = 4
                      AND (SELECT array_agg(a.attname::text ORDER BY k.ordinality)
                           FROM unnest(i.indkey) WITH ORDINALITY k(attnum, ordinality)
                           JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum
                           WHERE k.ordinality <= i.indnkeyatts)
                          = ARRAY['provider_id','instrument','interval_seconds','open_time']
                )
                """, connection, transaction))
                UniqueIdentityEnforced = (bool)(await command.ExecuteScalarAsync(cancellationToken))!;

            const string sources = """
                SELECT DISTINCT s.origin, s.content_sha256, r.requested_start AS start_time, r.requested_end AS end_time
                FROM import_runs r JOIN providers p ON p.id = r.provider_id
                JOIN import_sources s ON s.id = r.source_id
                WHERE p.code = $1 AND r.instrument = $2 AND r.interval_seconds = $3
                  AND r.requested_start < $5 AND r.requested_end > $4
                """;
            await using (var command = Command($"""
                WITH sources AS ({sources})
                SELECT origin, content_sha256, start_time, end_time, count(*) OVER ()
                FROM sources ORDER BY origin, content_sha256, start_time, end_time LIMIT 1000
                """))
            {
                command.Parameters.AddWithValue(market.Start);
                command.Parameters.AddWithValue(market.End);
                var provenance = new List<VerificationProvenance>();
                await using var rows = await command.ExecuteReaderAsync(cancellationToken);
                while (await rows.ReadAsync(cancellationToken))
                {
                    provenance.Add(new(rows.GetString(0), rows.GetString(1), rows.GetFieldValue<DateTimeOffset>(2),
                        rows.GetFieldValue<DateTimeOffset>(3)));
                    OmittedProvenance = Math.Max(0, rows.GetInt64(4) - 1000);
                }
                Provenance = provenance;
            }
            await using (var command = Command($"""
                WITH sources AS ({sources})
                SELECT count(*) FROM sources a JOIN sources b ON a.origin = b.origin
                  AND a.content_sha256 < b.content_sha256
                  AND a.start_time < b.end_time AND b.start_time < a.end_time
                """))
            {
                command.Parameters.AddWithValue(market.Start);
                command.Parameters.AddWithValue(market.End);
                ProvenanceConflicts = (long)(await command.ExecuteScalarAsync(cancellationToken))!;
            }
        }

        public async Task<IReadOnlyList<VerificationRow>> ReadPageAsync(DateTimeOffset start, int limit, CancellationToken cancellationToken)
        {
            await using var command = Command("""
                SELECT open_time, count(*), bool_and(
                    open::text NOT IN ('NaN','Infinity','-Infinity') AND high::text NOT IN ('NaN','Infinity','-Infinity')
                    AND low::text NOT IN ('NaN','Infinity','-Infinity') AND close::text NOT IN ('NaN','Infinity','-Infinity')
                    AND volume::text NOT IN ('NaN','Infinity','-Infinity') AND low > 0 AND high >= low
                    AND open BETWEEN low AND high AND close BETWEEN low AND high AND volume >= 0)
                FROM candles c JOIN providers p ON p.id = c.provider_id
                WHERE p.code = $1 AND c.instrument = $2 AND c.interval_seconds = $3
                  AND open_time >= $4 AND open_time < $5
                GROUP BY open_time ORDER BY open_time LIMIT $6
                """);
            command.Parameters.AddWithValue(start);
            command.Parameters.AddWithValue(market.End);
            command.Parameters.AddWithValue(limit);
            var result = new List<VerificationRow>();
            await using var rows = await command.ExecuteReaderAsync(cancellationToken);
            while (await rows.ReadAsync(cancellationToken))
                result.Add(new(rows.GetFieldValue<DateTimeOffset>(0), rows.GetInt64(1), rows.GetBoolean(2)));
            return result;
        }

        public async ValueTask DisposeAsync()
        {
            await transaction.DisposeAsync();
            await connection.DisposeAsync();
        }
    }
}
