using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;
using CandleForge.Domain;
using Npgsql;
using NpgsqlTypes;

namespace CandleForge.Infrastructure.Adapters.PostgreSql;

public sealed class PostgresCandleStore : ICandleStore
{
    private readonly PostgresConnectionAccess access;
    public PostgresCandleStore(NpgsqlDataSource dataSource) : this(new PostgresConnectionAccess(dataSource)) { }
    internal PostgresCandleStore(PostgresConnectionAccess access) => this.access = access;

    public async Task SavePageAsync(ImportRequest request, Guid runId, DateTimeOffset start, DateTimeOffset end,
        IReadOnlyList<Candle> candles, int missingIntervals, CancellationToken cancellationToken)
    {
        access.ValidateMarket(request);
        await using var scope = await access.OpenAsync(cancellationToken);
        var connection = scope.Connection;
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await SavePageInTransactionAsync(connection, transaction, request, runId, start, end, candles,
            missingIntervals, null, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    internal static async Task SavePageInTransactionAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        ImportRequest request, Guid runId, DateTimeOffset start, DateTimeOffset end, IReadOnlyList<Candle> candles,
        int missingIntervals, SourceImportPage? sourcePage, CancellationToken cancellationToken)
    {
        await using var provider = new NpgsqlCommand("""
            INSERT INTO providers (code) VALUES ($1)
            ON CONFLICT (code) DO UPDATE SET code = EXCLUDED.code
            RETURNING id
            """, connection, transaction);
        provider.Parameters.AddWithValue(request.Provider);
        var providerId = (int)(await provider.ExecuteScalarAsync(cancellationToken))!;

        await using var run = new NpgsqlCommand("""
            INSERT INTO import_runs (id, provider_id, instrument, interval_seconds, requested_start, requested_end)
            VALUES ($1,$2,$3,$4,$5,$6)
            ON CONFLICT (id) DO UPDATE SET id = EXCLUDED.id
            WHERE import_runs.provider_id = EXCLUDED.provider_id
              AND import_runs.instrument = EXCLUDED.instrument
              AND import_runs.interval_seconds = EXCLUDED.interval_seconds
              AND import_runs.requested_start = EXCLUDED.requested_start
              AND import_runs.requested_end = EXCLUDED.requested_end
              AND (import_runs.source_id IS NULL OR $7)
            RETURNING id
            """, connection, transaction);
        run.Parameters.AddWithValue(runId);
        run.Parameters.AddWithValue(providerId);
        run.Parameters.AddWithValue(request.Instrument);
        run.Parameters.AddWithValue(request.IntervalSeconds);
        run.Parameters.AddWithValue(request.Start);
        run.Parameters.AddWithValue(request.End);
        run.Parameters.AddWithValue(sourcePage is not null);
        if (await run.ExecuteScalarAsync(cancellationToken) is null)
            throw new InvalidOperationException("An import run cannot change its market series or requested range.");

        if (sourcePage is not null)
            await SaveSourceCandlesAsync(connection, transaction, providerId, request, candles, cancellationToken);
        else
        {
            foreach (var candle in candles)
            {
                await using var command = new NpgsqlCommand("""
                    INSERT INTO candles(provider_id, instrument, interval_seconds, open_time, open, high, low, close, volume)
                    VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9)
                    ON CONFLICT (provider_id, instrument, interval_seconds, open_time) DO UPDATE
                    SET open = EXCLUDED.open, high = EXCLUDED.high, low = EXCLUDED.low,
                        close = EXCLUDED.close, volume = EXCLUDED.volume
                    WHERE NOT $10 OR (candles.open = EXCLUDED.open AND candles.high = EXCLUDED.high AND
                        candles.low = EXCLUDED.low AND candles.close = EXCLUDED.close AND candles.volume = EXCLUDED.volume)
                    RETURNING 1
                    """, connection, transaction);
                command.Parameters.AddWithValue(providerId);
                command.Parameters.AddWithValue(request.Instrument);
                command.Parameters.AddWithValue(request.IntervalSeconds);
                command.Parameters.AddWithValue(candle.OpenTime);
                command.Parameters.AddWithValue(candle.Open);
                command.Parameters.AddWithValue(candle.High);
                command.Parameters.AddWithValue(candle.Low);
                command.Parameters.AddWithValue(candle.Close);
                command.Parameters.AddWithValue(candle.Volume);
                command.Parameters.AddWithValue(sourcePage is not null);
                if (await command.ExecuteScalarAsync(cancellationToken) is null)
                    throw new InvalidDataException("Source import conflicts with a persisted candle. Explicit repair is required.");
            }
        }
        await using var page = new NpgsqlCommand("""
            INSERT INTO import_pages(run_id, start_time, end_time, candle_count, missing_intervals, source_row_start, source_row_end)
            VALUES ($1,$2,$3,$4,$5,$6,$7)
            """, connection, transaction);
        page.Parameters.AddWithValue(runId);
        page.Parameters.AddWithValue(start);
        page.Parameters.AddWithValue(end);
        page.Parameters.AddWithValue(candles.Count);
        page.Parameters.AddWithValue(missingIntervals);
        page.Parameters.AddWithValue(NpgsqlTypes.NpgsqlDbType.Bigint, (object?)sourcePage?.SourceRowStart ?? DBNull.Value);
        page.Parameters.AddWithValue(NpgsqlTypes.NpgsqlDbType.Bigint, (object?)sourcePage?.SourceRowEnd ?? DBNull.Value);
        await page.ExecuteNonQueryAsync(cancellationToken);
    }

    internal static async Task SaveSourceCandlesAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        int providerId, ImportRequest request, IReadOnlyList<Candle> candles, CancellationToken cancellationToken)
    {
        if (candles.Count == 0) return;
        await using (var staging = new NpgsqlCommand("""
            CREATE TEMP TABLE candle_import_batch (
                open_time timestamptz NOT NULL, open numeric NOT NULL, high numeric NOT NULL,
                low numeric NOT NULL, close numeric NOT NULL, volume numeric NOT NULL
            ) ON COMMIT DROP
            """, connection, transaction))
            await staging.ExecuteNonQueryAsync(cancellationToken);
        await using (var copy = await connection.BeginBinaryImportAsync("""
            COPY pg_temp.candle_import_batch (open_time, open, high, low, close, volume) FROM STDIN (FORMAT BINARY)
            """, cancellationToken))
        {
            foreach (var candle in candles)
            {
                await copy.StartRowAsync(cancellationToken);
                await copy.WriteAsync(candle.OpenTime, NpgsqlDbType.TimestampTz, cancellationToken);
                await copy.WriteAsync(candle.Open, NpgsqlDbType.Numeric, cancellationToken);
                await copy.WriteAsync(candle.High, NpgsqlDbType.Numeric, cancellationToken);
                await copy.WriteAsync(candle.Low, NpgsqlDbType.Numeric, cancellationToken);
                await copy.WriteAsync(candle.Close, NpgsqlDbType.Numeric, cancellationToken);
                await copy.WriteAsync(candle.Volume, NpgsqlDbType.Numeric, cancellationToken);
            }
            await copy.CompleteAsync(cancellationToken);
        }
        // Conflict checks are part of the upsert so a concurrent insert cannot race
        // a separate preflight SELECT. Any rejected row rolls back the entire page.
        await using var merge = new NpgsqlCommand("""
            INSERT INTO candles(provider_id, instrument, interval_seconds, open_time, open, high, low, close, volume)
            SELECT $1,$2,$3,open_time,open,high,low,close,volume FROM pg_temp.candle_import_batch ORDER BY open_time
            ON CONFLICT (provider_id, instrument, interval_seconds, open_time) DO UPDATE
            SET open = EXCLUDED.open
            WHERE candles.open = EXCLUDED.open AND candles.high = EXCLUDED.high AND
                candles.low = EXCLUDED.low AND candles.close = EXCLUDED.close AND candles.volume = EXCLUDED.volume
            """, connection, transaction);
        merge.Parameters.AddWithValue(providerId);
        merge.Parameters.AddWithValue(request.Instrument);
        merge.Parameters.AddWithValue(request.IntervalSeconds);
        if (await merge.ExecuteNonQueryAsync(cancellationToken) != candles.Count)
            throw new InvalidDataException("Source import conflicts with a persisted candle. Explicit repair is required.");
    }
}
