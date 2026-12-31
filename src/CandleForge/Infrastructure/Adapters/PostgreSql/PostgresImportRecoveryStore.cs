using CandleForge.Application.Configuration;
using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;
using System.Text.Json;

namespace CandleForge.Infrastructure.Adapters.PostgreSql;

public sealed class PostgresImportRecoveryStore : IImportRecoveryStore
{
    private readonly PostgresConnectionAccess access;
    private readonly TimeProvider timeProvider;
    private readonly ArchivePersistenceOptions options;

    public PostgresImportRecoveryStore(NpgsqlDataSource dataSource, TimeProvider timeProvider,
        IOptions<ArchivePersistenceOptions>? settings = null) : this(new PostgresConnectionAccess(dataSource), timeProvider, settings) { }
    internal PostgresImportRecoveryStore(PostgresConnectionAccess access, TimeProvider timeProvider,
        IOptions<ArchivePersistenceOptions>? settings = null)
    {
        this.access = access;
        this.timeProvider = timeProvider;
        options = ValidateOptions(settings?.Value ?? new());
    }

    private static ArchivePersistenceOptions ValidateOptions(ArchivePersistenceOptions options) =>
        options.IsValid() ? options : throw new ArgumentException("Invalid archive persistence limits.");

    public async Task<ImportWork> GetOrCreateAsync(ImportRequest market, ImportSource source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(market);
        ArgumentNullException.ThrowIfNull(source);
        access.ValidateMarket(market);
        await using var scope = await access.OpenAsync(cancellationToken);
        var connection = scope.Connection;
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var now = timeProvider.GetUtcNow();
        await using var provenance = Command(connection, transaction, """
            INSERT INTO import_sources(id, origin, content_sha256, checksum_status, published_sha256, observed_at)
            VALUES ($1,$2,$3,$4,$5,$6)
            ON CONFLICT (origin, content_sha256) DO UPDATE SET origin = EXCLUDED.origin
            WHERE import_sources.checksum_status = EXCLUDED.checksum_status
              AND import_sources.published_sha256 IS NOT DISTINCT FROM EXCLUDED.published_sha256
            RETURNING id
            """, Guid.NewGuid(), source.Origin, source.ContentSha256, source.ChecksumStatus,
            new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)source.PublishedSha256 ?? DBNull.Value }, now);
        var sourceId = await provenance.ExecuteScalarAsync(cancellationToken)
            ?? throw new InvalidOperationException("Source revision was already registered with different checksum metadata.");
        await using var provider = Command(connection, transaction, """
            INSERT INTO providers(code) VALUES ($1) ON CONFLICT (code) DO UPDATE SET code = EXCLUDED.code RETURNING id
            """, market.Provider);
        var providerId = (await provider.ExecuteScalarAsync(cancellationToken))!;
        await using var run = Command(connection, transaction, """
            INSERT INTO import_runs(id, provider_id, instrument, interval_seconds, requested_start, requested_end, source_id, created_at)
            VALUES ($1,$2,$3,$4,$5,$6,$7,$8)
            ON CONFLICT (provider_id, instrument, interval_seconds, requested_start, requested_end, source_id)
                WHERE source_id IS NOT NULL
            DO UPDATE SET source_id = EXCLUDED.source_id
            RETURNING id
            """, Guid.NewGuid(), providerId, market.Instrument, market.IntervalSeconds, market.Start, market.End, sourceId, now);
        var runId = (Guid)(await run.ExecuteScalarAsync(cancellationToken))!;
        await using var work = Command(connection, transaction, """
            INSERT INTO import_work(run_id, state) VALUES ($1,'Pending')
            ON CONFLICT (run_id) DO NOTHING
            """, runId);
        await work.ExecuteNonQueryAsync(cancellationToken);
        var result = (await ReadAsync(connection, transaction, runId, false, cancellationToken))!;
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    public async Task<ImportWork?> GetAsync(Guid runId, CancellationToken cancellationToken)
    {
        await using var scope = await access.OpenAsync(cancellationToken);
        var connection = scope.Connection;
        return await ReadAsync(connection, null, runId, false, cancellationToken);
    }

    public async Task<ImportWork> TransitionAsync(Guid runId, long expectedRevision, ImportWorkState target,
        string? errorCode, CancellationToken cancellationToken)
    {
        await using var scope = await access.OpenAsync(cancellationToken);
        var connection = scope.Connection;
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var work = await LockAsync(connection, transaction, runId, expectedRevision, cancellationToken);
        access.ValidateMarket(work.Market);
        work.ValidateTransition(target, errorCode);
        await UpdateAsync(connection, transaction, work, target, work.NextSourceRow, errorCode, cancellationToken);
        var result = (await ReadAsync(connection, transaction, runId, false, cancellationToken))!;
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    public async Task<ImportWork> CommitPageAsync(Guid runId, long expectedRevision, SourceImportPage page,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (page.Candles.Count > options.MaxCandlesPerPage)
            throw new ArgumentException("Source page exceeds the configured candle limit.", nameof(page));
        await using var scope = await access.OpenAsync(cancellationToken);
        var connection = scope.Connection;
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var work = await LockAsync(connection, transaction, runId, expectedRevision, cancellationToken);
        access.ValidateMarket(work.Market);
        page.Validate(work);
        if (page.Start < page.End)
            await PostgresCandleStore.SavePageInTransactionAsync(connection, transaction, work.Market, runId,
                page.Start, page.End, page.Candles, page.MissingIntervals, page, cancellationToken);
        if (page.Rejections.Count > 0)
            await SaveRejectionsAsync(connection, transaction, work, page.Rejections, cancellationToken);
        await UpdateAsync(connection, transaction, work, page.IsFinal ? ImportWorkState.Completed : ImportWorkState.Running,
            page.SourceRowEnd, null, cancellationToken);
        var result = (await ReadAsync(connection, transaction, runId, false, cancellationToken))!;
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    private static async Task SaveRejectionsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        ImportWork work, IReadOnlyList<ArchiveRejectedRecord> rejections, CancellationToken cancellationToken)
    {
        var records = JsonSerializer.Serialize(rejections.Select(r => new
        {
            source_row = r.SourceRow, open_time = r.OpenTime, close_time = r.CloseTime,
            raw_record = r.RawRecord, reason = r.Reason
        }));
        await using var command = Command(connection, transaction, """
            WITH records AS (
                SELECT *, date_trunc('minute', open_time, 'UTC') AS affected_start,
                    date_trunc('minute', greatest(open_time, close_time - interval '1 microsecond'), 'UTC')
                        + interval '1 minute' AS affected_end
                FROM jsonb_to_recordset($2::jsonb) AS r(source_row bigint, open_time timestamptz,
                    close_time timestamptz, raw_record text, reason text)
            ), source AS (
                SELECT id, source_id, provider_id, instrument, interval_seconds, requested_start, requested_end
                FROM import_runs WHERE id = $1
            ), audit AS (
                INSERT INTO archive_rejections(source_id, source_row, run_id, open_time, close_time,
                    raw_record, reason, affected_start, affected_end)
                SELECT s.source_id, r.source_row, s.id, r.open_time, r.close_time, r.raw_record,
                    r.reason, r.affected_start, r.affected_end FROM records r CROSS JOIN source s
                ON CONFLICT (source_id, source_row) DO NOTHING
            )
            INSERT INTO archive_anomaly_intervals(provider_id,instrument,interval_seconds,open_time)
            SELECT DISTINCT s.provider_id,s.instrument,s.interval_seconds,t
            FROM records r CROSS JOIN source s
            CROSS JOIN LATERAL generate_series(greatest(r.affected_start,s.requested_start),
                least(r.affected_end,s.requested_end)-interval '1 minute',interval '1 minute') t
            ON CONFLICT DO NOTHING
            """, work.RunId, records);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<DateTimeOffset>> ReadAnomalyIntervalsAsync(ImportRequest market,
        DateTimeOffset? after, CancellationToken cancellationToken)
    {
        access.ValidateMarket(market);
        await using var scope = await access.OpenAsync(cancellationToken);
        await using var command = Command(scope.Connection, null, """
            SELECT a.open_time FROM archive_anomaly_intervals a JOIN providers p ON p.id=a.provider_id
            WHERE p.code=$1 AND a.instrument=$2 AND a.interval_seconds=$3
                AND a.open_time >= $4 AND a.open_time < $5 AND a.open_time > $6
                AND a.status IN ('Pending','Unresolved','Failed')
            ORDER BY a.open_time LIMIT 1000
            """, market.Provider, market.Instrument, market.IntervalSeconds, market.Start, market.End,
            after ?? market.Start.AddTicks(-10));
        var result = new List<DateTimeOffset>();
        await using var rows = await command.ExecuteReaderAsync(cancellationToken);
        while (await rows.ReadAsync(cancellationToken))
            result.Add(rows.GetFieldValue<DateTimeOffset>(0));
        return result;
    }

    public async Task<ArchiveAnomalySummary> ReadAnomalySummaryAsync(ImportRequest market, CancellationToken cancellationToken)
    {
        access.ValidateMarket(market);
        await using var scope = await access.OpenAsync(cancellationToken);
        return await PostgresArchiveAnomalySummary.ReadAsync(scope.Connection, null, market, cancellationToken);
    }

    public async Task CompleteAnomalyAttemptAsync(ImportRequest market, Guid? repairRunId, bool failed,
        CancellationToken cancellationToken, bool reconcileOnly = false)
    {
        access.ValidateMarket(market);
        await using var scope = await access.OpenAsync(cancellationToken);
        await using var command = Command(scope.Connection, null, """
            WITH updated AS (
            UPDATE archive_anomaly_intervals a SET
                status = CASE
                    WHEN EXISTS (SELECT 1 FROM candles c WHERE c.provider_id=a.provider_id
                        AND c.instrument=a.instrument AND c.interval_seconds=a.interval_seconds AND c.open_time=a.open_time
                        AND c.low > 0 AND c.high >= c.low AND c.open BETWEEN c.low AND c.high
                        AND c.close BETWEEN c.low AND c.high AND c.volume >= 0
                        AND c.open::text NOT IN ('NaN','Infinity','-Infinity') AND c.high::text NOT IN ('NaN','Infinity','-Infinity')
                        AND c.low::text NOT IN ('NaN','Infinity','-Infinity') AND c.close::text NOT IN ('NaN','Infinity','-Infinity')
                        AND c.volume::text NOT IN ('NaN','Infinity','-Infinity'))
                    THEN CASE WHEN EXISTS (SELECT 1 FROM repair_changes rc JOIN repair_runs rr ON rr.id=rc.run_id
                        WHERE rr.provider_id=a.provider_id AND rr.instrument=a.instrument AND rr.interval_seconds=a.interval_seconds
                        AND rc.open_time=a.open_time) THEN 'Repaired' ELSE 'Covered' END
                    WHEN EXISTS (SELECT 1 FROM market_coverage mc WHERE mc.provider_id=a.provider_id
                        AND mc.instrument=a.instrument AND mc.interval_seconds=a.interval_seconds
                        AND (a.open_time < mc.listed_at OR a.open_time >= mc.delisted_at OR
                            (a.open_time < mc.documented_until AND EXISTS (SELECT 1 FROM market_coverage_exceptions e
                                WHERE e.provider_id=a.provider_id AND e.instrument=a.instrument AND e.interval_seconds=a.interval_seconds
                                AND a.open_time >= e.start_time AND a.open_time < e.end_time)))) THEN 'Excluded'
                    WHEN $8 THEN CASE WHEN a.status IN ('Covered','Repaired','Excluded') THEN 'Pending' ELSE a.status END
                    WHEN $7 THEN 'Failed' ELSE 'Unresolved' END,
                repair_run_id = coalesce($6, a.repair_run_id, (SELECT rc.run_id FROM repair_changes rc
                    JOIN repair_runs rr ON rr.id=rc.run_id WHERE rr.provider_id=a.provider_id
                        AND rr.instrument=a.instrument AND rr.interval_seconds=a.interval_seconds AND rc.open_time=a.open_time
                    ORDER BY rr.observed_at DESC, rr.id DESC LIMIT 1)),
                attempted_at=CASE WHEN $8 THEN a.attempted_at ELSE clock_timestamp() END
            FROM providers p WHERE p.id=a.provider_id AND p.code=$1 AND a.instrument=$2 AND a.interval_seconds=$3
                AND a.open_time >= $4 AND a.open_time < $5 AND ($8 OR a.status IN ('Pending','Unresolved','Failed'))
            RETURNING a.provider_id, a.status
            )
            INSERT INTO archive_anomaly_attempts(id,provider_id,instrument,interval_seconds,start_time,end_time,repair_run_id,outcome)
            SELECT $9, provider_id, $2, $3, $4, $5, $6,
                CASE WHEN $7 THEN 'Failed' WHEN bool_or(status IN ('Pending','Unresolved','Failed'))
                    THEN 'Unresolved' ELSE 'Succeeded' END
            FROM updated WHERE NOT $8 GROUP BY provider_id
            """, market.Provider, market.Instrument, market.IntervalSeconds, market.Start, market.End,
            new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Uuid, Value = (object?)repairRunId ?? DBNull.Value },
            failed, reconcileOnly, Guid.NewGuid());
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task UpdateAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, ImportWork work,
        ImportWorkState state, long nextRow, string? errorCode, CancellationToken cancellationToken)
    {
        await using var command = Command(connection, transaction, """
            UPDATE import_work SET state = $2, next_source_row = $3, revision = revision + 1, error_code = $4
            WHERE run_id = $1
            """, work.RunId, state.ToString(), nextRow,
            new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)errorCode ?? DBNull.Value });
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<ImportWork> LockAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        Guid runId, long expectedRevision, CancellationToken cancellationToken)
    {
        var work = await ReadAsync(connection, transaction, runId, true, cancellationToken)
            ?? throw new InvalidOperationException("Import work does not exist.");
        if (work.Revision != expectedRevision)
            throw new InvalidOperationException("Import work changed. Reload committed progress before retrying.");
        return work;
    }

    private static async Task<ImportWork?> ReadAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction,
        Guid runId, bool forUpdate, CancellationToken cancellationToken)
    {
        var sql = """
            SELECT w.state, w.next_source_row, w.revision, w.updated_at, w.error_code,
                p.code, r.instrument, r.interval_seconds, r.requested_start, r.requested_end,
                s.origin, s.content_sha256, s.published_sha256,
                a.last_end, a.candles, a.missing, a.pages
            FROM import_work w JOIN import_runs r ON r.id = w.run_id
            JOIN providers p ON p.id = r.provider_id JOIN import_sources s ON s.id = r.source_id
            CROSS JOIN LATERAL (SELECT max(end_time) AS last_end, COALESCE(sum(candle_count),0)::bigint AS candles,
                COALESCE(sum(missing_intervals),0)::bigint AS missing, count(*) AS pages FROM import_pages WHERE run_id = w.run_id) a
            WHERE w.run_id = $1
            """;
        if (forUpdate) sql += " FOR UPDATE OF w";
        await using var command = Command(connection, transaction, sql, runId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return new(runId, new(reader.GetString(6), reader.GetInt32(7), reader.GetFieldValue<DateTimeOffset>(8),
                reader.GetFieldValue<DateTimeOffset>(9), reader.GetString(5)),
            new(reader.GetString(10), reader.GetString(11), reader.IsDBNull(12) ? null : reader.GetString(12)),
            Enum.Parse<ImportWorkState>(reader.GetString(0)), reader.GetInt64(1), reader.GetInt64(2),
            reader.GetFieldValue<DateTimeOffset>(3), reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.IsDBNull(13) ? null : reader.GetFieldValue<DateTimeOffset>(13), reader.GetInt64(14), reader.GetInt64(15), reader.GetInt64(16));
    }

    private static NpgsqlCommand Command(NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql, params object[] values)
    {
        var command = new NpgsqlCommand(sql, connection, transaction);
        foreach (var value in values)
            if (value is NpgsqlParameter parameter) command.Parameters.Add(parameter);
            else command.Parameters.AddWithValue(value);
        return command;
    }
}
