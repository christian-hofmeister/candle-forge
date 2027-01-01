using System.Text.Json;
using CandleForge.Application.Contracts;
using Npgsql;
using NpgsqlTypes;

namespace CandleForge.Infrastructure.Adapters.PostgreSql;

// Persist candle facts independently of the trading calendar. Every report applies
// the current snapshot's coverage, exceptions and provenance to these facts.
internal sealed class PostgresVerificationMonthReader(
    NpgsqlDataSource dataSource, NpgsqlConnection connection, NpgsqlTransaction transaction,
    ImportRequest market, int providerId, bool reuse)
{
    private const int MaximumPayloadBytes = 64 * 1024;
    private const int MaximumRows = 50_000;
    private List<VerificationRow> buffer = [];
    private int bufferIndex;
    private DateTimeOffset nextStart = market.Start;
    private int scanned, reused, invalidated;

    internal sealed record FactRun(DateTimeOffset Start, int Count, long Copies, bool ValuesValid);

    private NpgsqlCommand Command(string sql, NpgsqlConnection? target = null)
    {
        var command = new NpgsqlCommand(sql, target ?? connection, target is null ? transaction : null);
        command.Parameters.AddWithValue(providerId);
        command.Parameters.AddWithValue(market.Instrument);
        command.Parameters.AddWithValue(market.IntervalSeconds);
        return command;
    }

    public async Task<IReadOnlyList<VerificationRow>> ReadPageAsync(DateTimeOffset start, int limit, CancellationToken token)
    {
        var page = new List<VerificationRow>(limit);
        while (page.Count < limit)
        {
            while (bufferIndex < buffer.Count && page.Count < limit)
            {
                var row = buffer[bufferIndex++];
                if (row.OpenTime >= start) page.Add(row);
            }
            if (page.Count == limit || nextStart >= market.End) break;
            var month = new DateTimeOffset(nextStart.Year, nextStart.Month, 1, 0, 0, 0, TimeSpan.Zero);
            var end = month.Year == 9999 && month.Month == 12 ? market.End : month.AddMonths(1);
            if (end > market.End) end = market.End;
            (buffer, nextStart) = await ReadMonthAsync(month, nextStart, end, token);
            bufferIndex = 0;
        }
        return page;
    }

    private async Task<(List<VerificationRow> Rows, DateTimeOffset NextStart)> ReadMonthAsync(DateTimeOffset month, DateTimeOffset start,
        DateTimeOffset end, CancellationToken token)
    {
        long? revision = null;
        string? facts = null;
        DateTimeOffset? existingStart = null, existingEnd = null;
        await using (var metadata = Command("""
            SELECT revision,verified_start,verified_end,facts::text FROM market_verification_months
            WHERE provider_id=$1 AND instrument=$2 AND interval_seconds=$3 AND month_start=$4
            """))
        {
            metadata.Parameters.AddWithValue(month);
            await using var rows = await metadata.ExecuteReaderAsync(token);
            if (await rows.ReadAsync(token))
            {
                revision = rows.GetInt64(0);
                existingStart = rows.IsDBNull(1) ? null : rows.GetFieldValue<DateTimeOffset>(1);
                existingEnd = rows.IsDBNull(2) ? null : rows.GetFieldValue<DateTimeOffset>(2);
                facts = rows.IsDBNull(3) ? null : rows.GetString(3);
            }
        }
        if (reuse && facts is not null && existingStart <= start && existingEnd >= end)
        {
            reused++;
            return (Expand(JsonSerializer.Deserialize<List<FactRun>>(facts)!, start, end), end);
        }
        if (revision.HasValue && facts is null && existingStart.HasValue) invalidated++;
        scanned++;
        // A direct series key and bounded range allow an ordered scan of the
        // existing primary key. Avoid repeatedly planning a joined LIMIT query.
        var result = new List<VerificationRow>();
        await using (var command = Command("""
            SELECT open_time, count(*), bool_and(
                open::text NOT IN ('NaN','Infinity','-Infinity') AND high::text NOT IN ('NaN','Infinity','-Infinity')
                AND low::text NOT IN ('NaN','Infinity','-Infinity') AND close::text NOT IN ('NaN','Infinity','-Infinity')
                AND volume::text NOT IN ('NaN','Infinity','-Infinity') AND low > 0 AND high >= low
                AND open BETWEEN low AND high AND close BETWEEN low AND high AND volume >= 0)
            FROM candles WHERE provider_id=$1 AND instrument=$2 AND interval_seconds=$3
                AND open_time >= $4 AND open_time < $5
            GROUP BY open_time ORDER BY open_time LIMIT $6
            """))
        {
            command.Parameters.AddWithValue(start);
            command.Parameters.AddWithValue(end);
            command.Parameters.AddWithValue(MaximumRows + 1);
            await using var rows = await command.ExecuteReaderAsync(token);
            while (await rows.ReadAsync(token))
                result.Add(new(rows.GetFieldValue<DateTimeOffset>(0), rows.GetInt64(1), rows.GetBoolean(2)));
        }

        // Ordinary one-minute months have at most 44,640 identities. If corrupt
        // or duplicate-boundary data exceeds the limit, resume by exact timestamp.
        if (result.Count > MaximumRows)
        {
            result.RemoveAt(result.Count - 1);
            return (result, result[^1].OpenTime.AddTicks(10));
        }

        // Do not replace a broader, still-valid cache with a narrow manual check.
        if (facts is null || existingStart >= start && existingEnd <= end)
        {
            var payload = JsonSerializer.Serialize(Compress(result));
            if (System.Text.Encoding.UTF8.GetByteCount(payload) <= MaximumPayloadBytes)
                await SaveAsync(month, start, end, revision, payload, token);
        }
        return (result, end);
    }

    private List<FactRun> Compress(List<VerificationRow> rows)
    {
        var runs = new List<FactRun>();
        foreach (var row in rows)
        {
            if (runs.Count > 0)
            {
                var previous = runs[^1];
                if (previous.Copies == row.Copies && previous.ValuesValid == row.ValuesValid &&
                    previous.Start.AddSeconds((long)previous.Count * market.IntervalSeconds) == row.OpenTime)
                {
                    runs[^1] = previous with { Count = previous.Count + 1 };
                    continue;
                }
            }
            runs.Add(new(row.OpenTime, 1, row.Copies, row.ValuesValid));
        }
        return runs;
    }

    private List<VerificationRow> Expand(List<FactRun> runs, DateTimeOffset start, DateTimeOffset end)
    {
        var rows = new List<VerificationRow>();
        foreach (var run in runs)
        {
            for (var index = 0; index < run.Count; index++)
            {
                var time = run.Start.AddSeconds((long)index * market.IntervalSeconds);
                if (time >= start && time < end) rows.Add(new(time, run.Copies, run.ValuesValid));
            }
        }
        return rows;
    }

    private async Task SaveAsync(DateTimeOffset month, DateTimeOffset start, DateTimeOffset end,
        long? revision, string payload, CancellationToken token)
    {
        // Publish via a short independent transaction with a revision check. A
        // concurrent candle mutation either invalidates this result or wins the CAS.
        // The long repeatable-read snapshot never holds writer locks on cache rows.
        await using var writer = await dataSource.OpenConnectionAsync(token);
        await using var command = Command(revision.HasValue ? """
            UPDATE market_verification_months SET verified_start=$5,verified_end=$6,
                verified_at=clock_timestamp(),facts=$7
            WHERE provider_id=$1 AND instrument=$2 AND interval_seconds=$3 AND month_start=$4 AND revision=$8
                AND (facts IS NULL OR (verified_start >= $5 AND verified_end <= $6))
            """ : """
            INSERT INTO market_verification_months(provider_id,instrument,interval_seconds,month_start,verified_start,verified_end,verified_at,facts)
            VALUES($1,$2,$3,$4,$5,$6,clock_timestamp(),$7) ON CONFLICT DO NOTHING
            """, writer);
        command.Parameters.AddWithValue(month);
        command.Parameters.AddWithValue(start);
        command.Parameters.AddWithValue(end);
        command.Parameters.AddWithValue(NpgsqlDbType.Jsonb, payload);
        if (revision.HasValue) command.Parameters.AddWithValue(revision.Value);
        await command.ExecuteNonQueryAsync(token);
    }

    public async Task<VerificationExecution> CompleteAsync(DateTimeOffset verifiedAt, CancellationToken token)
    {
        var mode = reused == 0 ? "Full" : "Incremental";
        await using var writer = await dataSource.OpenConnectionAsync(token);
        await using (var command = Command("""
            INSERT INTO market_verification_progress(provider_id,instrument,interval_seconds,mode,scope_start,scope_end,verified_at)
            VALUES($1,$2,$3,$4,$5,$6,$7)
            ON CONFLICT(provider_id,instrument,interval_seconds,mode) DO UPDATE
            SET scope_start=EXCLUDED.scope_start,scope_end=EXCLUDED.scope_end,verified_at=EXCLUDED.verified_at
            WHERE market_verification_progress.verified_at <= EXCLUDED.verified_at
            """, writer))
        {
            command.Parameters.AddWithValue(mode);
            command.Parameters.AddWithValue(market.Start);
            command.Parameters.AddWithValue(market.End);
            command.Parameters.AddWithValue(verifiedAt);
            await command.ExecuteNonQueryAsync(token);
        }
        await using var history = Command("""
            SELECT mode,verified_at,scope_start,scope_end FROM market_verification_progress
            WHERE provider_id=$1 AND instrument=$2 AND interval_seconds=$3
            """, writer);
        VerificationRunScope? full = null, incremental = null;
        await using var rows = await history.ExecuteReaderAsync(token);
        while (await rows.ReadAsync(token))
        {
            var scope = new VerificationRunScope(rows.GetFieldValue<DateTimeOffset>(1),
                rows.GetFieldValue<DateTimeOffset>(2), rows.GetFieldValue<DateTimeOffset>(3));
            if (rows.GetString(0) == "Full") full = scope;
            else incremental = scope;
        }
        return new(mode, scanned, reused, invalidated, full, incremental);
    }
}
