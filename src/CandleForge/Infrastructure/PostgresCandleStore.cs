using CandleForge.Application;
using CandleForge.Domain;
using Npgsql;

namespace CandleForge.Infrastructure;

public sealed class PostgresCandleStore(NpgsqlDataSource dataSource) : ICandleStore
{
    public async Task SavePageAsync(ImportRequest request, Guid runId, DateTimeOffset start, DateTimeOffset end,
        IReadOnlyList<Candle> candles, int missingIntervals, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        foreach (var candle in candles)
        {
            await using var command = new NpgsqlCommand("""
                INSERT INTO candles(provider, instrument, interval_seconds, open_time, open, high, low, close, volume)
                VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9)
                ON CONFLICT (provider, instrument, interval_seconds, open_time) DO UPDATE
                SET open = EXCLUDED.open, high = EXCLUDED.high, low = EXCLUDED.low,
                    close = EXCLUDED.close, volume = EXCLUDED.volume
                """, connection, transaction);
            command.Parameters.AddWithValue(ImportRequest.Provider);
            command.Parameters.AddWithValue(request.Instrument);
            command.Parameters.AddWithValue(request.IntervalSeconds);
            command.Parameters.AddWithValue(candle.OpenTime);
            command.Parameters.AddWithValue(candle.Open);
            command.Parameters.AddWithValue(candle.High);
            command.Parameters.AddWithValue(candle.Low);
            command.Parameters.AddWithValue(candle.Close);
            command.Parameters.AddWithValue(candle.Volume);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        await using var page = new NpgsqlCommand("""
            INSERT INTO import_pages(run_id, provider, instrument, interval_seconds, start_time, end_time, candle_count, missing_intervals)
            VALUES ($1,$2,$3,$4,$5,$6,$7,$8)
            """, connection, transaction);
        page.Parameters.AddWithValue(runId);
        page.Parameters.AddWithValue(ImportRequest.Provider);
        page.Parameters.AddWithValue(request.Instrument);
        page.Parameters.AddWithValue(request.IntervalSeconds);
        page.Parameters.AddWithValue(start);
        page.Parameters.AddWithValue(end);
        page.Parameters.AddWithValue(candles.Count);
        page.Parameters.AddWithValue(missingIntervals);
        await page.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}

