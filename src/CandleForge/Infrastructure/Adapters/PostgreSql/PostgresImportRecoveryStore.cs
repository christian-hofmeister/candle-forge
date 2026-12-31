using CandleForge.Application.Configuration;
using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;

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
        await PostgresCandleStore.SavePageInTransactionAsync(connection, transaction, work.Market, runId,
            page.Start, page.End, page.Candles, page.MissingIntervals, page, cancellationToken);
        await UpdateAsync(connection, transaction, work, page.IsFinal ? ImportWorkState.Completed : ImportWorkState.Running,
            page.SourceRowEnd, null, cancellationToken);
        var result = (await ReadAsync(connection, transaction, runId, false, cancellationToken))!;
        await transaction.CommitAsync(cancellationToken);
        return result;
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
