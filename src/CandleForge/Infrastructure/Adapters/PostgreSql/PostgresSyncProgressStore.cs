using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;
using CandleForge.Application.Exceptions;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace CandleForge.Infrastructure.Adapters.PostgreSql;

public sealed class PostgresSyncProgressStore : ISyncProgressStore
{
    private readonly PostgresConnectionAccess access;
    private readonly ILogger logger;
    internal PostgresSyncProgressStore(PostgresConnectionAccess access, ILogger logger) =>
        (this.access, this.logger) = (access, logger);

    public async Task<SyncProgress> LoadAsync(ImportRequest market, DateTimeOffset? bootstrap, CancellationToken cancellationToken)
    {
        access.ValidateMarket(market);
        await using var scope = await access.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand("""
            SELECT s.start_time, s.cursor_time, s.revision FROM sync_progress s
            JOIN providers p ON p.id = s.provider_id
            WHERE p.code = $1 AND s.instrument = $2 AND s.interval_seconds = $3
            """, scope.Connection);
        command.Parameters.AddWithValue(market.Provider);
        command.Parameters.AddWithValue(market.Instrument);
        command.Parameters.AddWithValue(market.IntervalSeconds);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (await reader.ReadAsync(cancellationToken))
        {
            var result = new SyncProgress(reader.GetFieldValue<DateTimeOffset>(0), reader.GetFieldValue<DateTimeOffset>(1), reader.GetInt64(2));
            if (bootstrap is not null && bootstrap != result.Start)
                throw new ArgumentException("Bootstrap cannot change an existing synchronization baseline.");
            return result;
        }
        if (bootstrap is null) throw new SyncBootstrapRequiredException();
        return new(bootstrap.Value, bootstrap.Value, 0);
    }

    public async Task<SyncProgress> CommitAsync(ImportRequest page, SyncProgress expected, Guid runId,
        RestCandlePage response, CancellationToken cancellationToken)
    {
        access.ValidateMarket(page);
        response.Validate(page, expected);
        await using var scope = await access.OpenAsync(cancellationToken);
        var connection = scope.Connection;
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var provider = new NpgsqlCommand("""
            INSERT INTO providers(code) VALUES ($1) ON CONFLICT(code) DO UPDATE SET code=EXCLUDED.code RETURNING id
            """, connection, transaction);
        provider.Parameters.AddWithValue(page.Provider);
        var providerId = (int)(await provider.ExecuteScalarAsync(cancellationToken))!;
        await using var baseline = new NpgsqlCommand("""
            INSERT INTO sync_progress(provider_id,instrument,interval_seconds,start_time,cursor_time,revision)
            VALUES($1,$2,60,$3,$3,0) ON CONFLICT DO NOTHING
            """, connection, transaction);
        baseline.Parameters.AddWithValue(providerId);
        baseline.Parameters.AddWithValue(page.Instrument);
        baseline.Parameters.AddWithValue(expected.Start);
        await baseline.ExecuteNonQueryAsync(cancellationToken);
        await PostgresCandleStore.SaveSourceCandlesAsync(connection, transaction, providerId, page, response.Candles, cancellationToken);
        await using var audit = new NpgsqlCommand("""
            INSERT INTO sync_pages(id,run_id,provider_id,instrument,interval_seconds,start_time,end_time,
                origin,observed_at,response_sha256,candle_count,missing_intervals)
            VALUES($1,$2,$3,$4,60,$5,$6,$7,$8,$9,$10,$11)
            """, connection, transaction);
        var pageId = Guid.NewGuid();
        audit.Parameters.AddWithValue(pageId);
        audit.Parameters.AddWithValue(runId);
        audit.Parameters.AddWithValue(providerId);
        audit.Parameters.AddWithValue(page.Instrument);
        audit.Parameters.AddWithValue(page.Start);
        audit.Parameters.AddWithValue(page.End);
        audit.Parameters.AddWithValue(response.Origin.AbsoluteUri);
        audit.Parameters.AddWithValue(response.ObservedAt);
        audit.Parameters.AddWithValue(response.ResponseSha256);
        audit.Parameters.AddWithValue(response.Candles.Count);
        audit.Parameters.AddWithValue((int)(page.End - page.Start).TotalMinutes - response.Candles.Count);
        await audit.ExecuteNonQueryAsync(cancellationToken);
        var cursor = page.End > expected.Cursor ? page.End : expected.Cursor;
        await using var update = new NpgsqlCommand("""
            UPDATE sync_progress SET cursor_time=$1, revision=revision+1
            WHERE provider_id=$2 AND instrument=$3 AND interval_seconds=60 AND start_time=$4 AND cursor_time=$5 AND revision=$6
            """, connection, transaction);
        update.Parameters.AddWithValue(cursor);
        update.Parameters.AddWithValue(providerId);
        update.Parameters.AddWithValue(page.Instrument);
        update.Parameters.AddWithValue(expected.Start);
        update.Parameters.AddWithValue(expected.Cursor);
        update.Parameters.AddWithValue(expected.Revision);
        if (await update.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException("Synchronization progress changed; reload under the series writer lease.");
        var extension = await ExtendCoverageAsync(connection, transaction, providerId, page,
            expected.Start, cursor, pageId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        if (extension is { } change)
            logger.LogInformation("REST sync {RunId} extended expected coverage for {Provider} {Instrument} {IntervalSeconds}s from {PreviousBoundary} to {NewBoundary}; page {PageId}",
                runId, page.Provider, page.Instrument, page.IntervalSeconds, change.Previous, change.Updated, pageId);
        return expected with { Cursor = cursor, Revision = expected.Revision + 1 };
    }

    private static async Task<(DateTimeOffset Previous, DateTimeOffset Updated)?> ExtendCoverageAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, int providerId, ImportRequest page,
        DateTimeOffset syncStart, DateTimeOffset cursor, Guid pageId, CancellationToken cancellationToken)
    {
        // The coverage row is operator-owned metadata. Lock it before calculating
        // the extension so concurrent corrections cannot be overwritten by a stale read.
        // A disconnected sync baseline cannot establish expectations for the intervening range.
        await using var command = new NpgsqlCommand("""
            WITH candidate AS (
                SELECT provider_id, instrument, interval_seconds, documented_until AS previous_until,
                    LEAST($4, COALESCE(delisted_at,$4)) AS next_until
                FROM market_coverage
                WHERE provider_id=$1 AND instrument=$2 AND interval_seconds=$3
                    AND documented_until >= $5
                    AND mod(extract(epoch FROM listed_at),$3)=0
                    AND mod(extract(epoch FROM documented_until),$3)=0
                    AND (delisted_at IS NULL OR mod(extract(epoch FROM delisted_at),$3)=0)
                FOR UPDATE
            )
            UPDATE market_coverage m SET documented_until=c.next_until, last_sync_page_id=$6
            FROM candidate c
            WHERE m.provider_id=c.provider_id AND m.instrument=c.instrument AND m.interval_seconds=c.interval_seconds
                AND c.next_until > m.documented_until
            RETURNING c.previous_until, m.documented_until
            """, connection, transaction);
        command.Parameters.AddWithValue(providerId);
        command.Parameters.AddWithValue(page.Instrument);
        command.Parameters.AddWithValue(page.IntervalSeconds);
        command.Parameters.AddWithValue(cursor);
        command.Parameters.AddWithValue(syncStart);
        command.Parameters.AddWithValue(pageId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? (reader.GetFieldValue<DateTimeOffset>(0), reader.GetFieldValue<DateTimeOffset>(1)) : null;
    }
}
