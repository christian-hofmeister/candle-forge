using System.Text.Json;
using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;
using CandleForge.Domain;
using Npgsql;

namespace CandleForge.Infrastructure.Adapters.PostgreSql;

internal sealed class PostgresRepairStore(PostgresConnectionAccess access) : IRepairStore
{
    private sealed record Stored(string Values, bool Valid);

    public async Task<RepairCounts> ApplyAsync(ImportRequest market, Guid runId, RestCandlePage response,
        bool replaceInvalid, IReadOnlySet<DateTimeOffset> excluded, CancellationToken cancellationToken)
    {
        if (market.IntervalSeconds != 60 || market.Provider != MarketProviders.BinanceSpot ||
            (market.End - market.Start).TotalMinutes > 1000)
            throw new ArgumentException("Invalid repair range.");
        response.Validate(market, new SyncProgress(market.Start, market.Start, 0));
        access.ValidateMarket(market);
        await using var scope = await access.OpenAsync(cancellationToken);
        var connection = scope.Connection;
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var provider = new NpgsqlCommand("INSERT INTO providers(code) VALUES ($1) ON CONFLICT(code) DO UPDATE SET code=EXCLUDED.code RETURNING id", connection, transaction);
        provider.Parameters.AddWithValue(market.Provider);
        var providerId = await provider.ExecuteScalarAsync(cancellationToken) is int id
            ? id : throw new InvalidOperationException("Could not register the provider.");

        var existing = new Dictionary<DateTimeOffset, Stored>();
        await using (var read = new NpgsqlCommand("""
            SELECT open_time, jsonb_build_object('open',open,'high',high,'low',low,'close',close,'volume',volume)::text,
                open::text NOT IN ('NaN','Infinity','-Infinity') AND high::text NOT IN ('NaN','Infinity','-Infinity')
                AND low::text NOT IN ('NaN','Infinity','-Infinity') AND close::text NOT IN ('NaN','Infinity','-Infinity')
                AND volume::text NOT IN ('NaN','Infinity','-Infinity') AND low > 0 AND high >= low
                AND open BETWEEN low AND high AND close BETWEEN low AND high AND volume >= 0
            FROM candles WHERE provider_id=$1 AND instrument=$2 AND interval_seconds=60
                AND open_time >= $3 AND open_time < $4 AND mod(extract(epoch FROM open_time), 60) = 0 ORDER BY open_time FOR UPDATE
            """, connection, transaction))
        {
            read.Parameters.AddWithValue(providerId);
            read.Parameters.AddWithValue(market.Instrument);
            read.Parameters.AddWithValue(market.Start);
            read.Parameters.AddWithValue(market.End);
            await using var rows = await read.ExecuteReaderAsync(cancellationToken);
            while (await rows.ReadAsync(cancellationToken))
                existing.Add(rows.GetFieldValue<DateTimeOffset>(0), new(rows.GetString(1), rows.GetBoolean(2)));
        }

        await using (var run = new NpgsqlCommand("""
            INSERT INTO repair_runs(id,provider_id,instrument,interval_seconds,start_time,end_time,replace_invalid,
                origin,observed_at,response_sha256) VALUES ($1,$2,$3,60,$4,$5,$6,$7,$8,$9)
            """, connection, transaction))
        {
            run.Parameters.AddWithValue(runId);
            run.Parameters.AddWithValue(providerId);
            run.Parameters.AddWithValue(market.Instrument);
            run.Parameters.AddWithValue(market.Start);
            run.Parameters.AddWithValue(market.End);
            run.Parameters.AddWithValue(replaceInvalid);
            run.Parameters.AddWithValue(response.Origin.AbsoluteUri);
            run.Parameters.AddWithValue(response.ObservedAt);
            run.Parameters.AddWithValue(response.ResponseSha256);
            await run.ExecuteNonQueryAsync(cancellationToken);
        }

        var supplied = response.Candles.ToDictionary(c => c.OpenTime);
        long inserted = 0, replaced = 0, unchanged = 0, conflicts = 0, unavailable = 0, skipped = 0;
        for (var time = market.Start; time < market.End; time = time.AddMinutes(1))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (excluded.Contains(time)) { skipped++; continue; }
            existing.TryGetValue(time, out var old);
            if (!supplied.TryGetValue(time, out var candle))
            {
                if (old is { Valid: true }) unchanged++;
                else unavailable++;
                continue;
            }
            if (old is { Valid: true })
            {
                if (Matches(old.Values, candle)) unchanged++;
                else conflicts++;
                continue;
            }
            if (old is not null && !replaceInvalid) { conflicts++; continue; }

            var after = JsonSerializer.Serialize(new { open = candle.Open, high = candle.High, low = candle.Low,
                close = candle.Close, volume = candle.Volume });
            await using (var write = new NpgsqlCommand(old is null ? """
                INSERT INTO candles(provider_id,instrument,interval_seconds,open_time,open,high,low,close,volume)
                VALUES ($1,$2,60,$3,$4,$5,$6,$7,$8)
                """ : """
                UPDATE candles SET open=$4,high=$5,low=$6,close=$7,volume=$8
                WHERE provider_id=$1 AND instrument=$2 AND interval_seconds=60 AND open_time=$3
                """, connection, transaction))
            {
                write.Parameters.AddWithValue(providerId);
                write.Parameters.AddWithValue(market.Instrument);
                write.Parameters.AddWithValue(time);
                write.Parameters.AddWithValue(candle.Open);
                write.Parameters.AddWithValue(candle.High);
                write.Parameters.AddWithValue(candle.Low);
                write.Parameters.AddWithValue(candle.Close);
                write.Parameters.AddWithValue(candle.Volume);
                if (await write.ExecuteNonQueryAsync(cancellationToken) != 1)
                    throw new InvalidOperationException("Repair write did not affect exactly one candle.");
            }
            await using (var audit = new NpgsqlCommand("""
                INSERT INTO repair_changes(run_id,open_time,action,before_values,after_values)
                VALUES ($1,$2,$3,$4::jsonb,$5::jsonb)
                """, connection, transaction))
            {
                audit.Parameters.AddWithValue(runId);
                audit.Parameters.AddWithValue(time);
                audit.Parameters.AddWithValue(old is null ? "Inserted" : "ReplacedInvalid");
                audit.Parameters.AddWithValue(NpgsqlTypes.NpgsqlDbType.Text, (object?)old?.Values ?? DBNull.Value);
                audit.Parameters.AddWithValue(after);
                await audit.ExecuteNonQueryAsync(cancellationToken);
            }
            if (old is null) inserted++;
            else replaced++;
        }
        await transaction.CommitAsync(cancellationToken);
        return new(inserted, replaced, unchanged, conflicts, unavailable, skipped);
    }

    private static bool Matches(string values, Candle candle)
    {
        using var document = JsonDocument.Parse(values);
        var root = document.RootElement;
        return root.GetProperty("open").TryGetDecimal(out var open) && open == candle.Open &&
            root.GetProperty("high").TryGetDecimal(out var high) && high == candle.High &&
            root.GetProperty("low").TryGetDecimal(out var low) && low == candle.Low &&
            root.GetProperty("close").TryGetDecimal(out var close) && close == candle.Close &&
            root.GetProperty("volume").TryGetDecimal(out var volume) && volume == candle.Volume;
    }
}

