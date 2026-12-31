using CandleForge.Application.Contracts;
using Npgsql;

namespace CandleForge.Infrastructure.Adapters.PostgreSql;

internal static class PostgresArchiveAnomalySummary
{
    public static async Task<ArchiveAnomalySummary> ReadAsync(NpgsqlConnection connection,
        NpgsqlTransaction? transaction, ImportRequest market, CancellationToken token)
    {
        await using var command = new NpgsqlCommand("""
            WITH series AS (SELECT id FROM providers WHERE code=$1),
            affected AS (
                SELECT a.open_time, CASE
                    WHEN c.open_time IS NOT NULL AND c.low > 0 AND c.high >= c.low
                        AND c.open BETWEEN c.low AND c.high AND c.close BETWEEN c.low AND c.high AND c.volume >= 0
                        AND c.open::text NOT IN ('NaN','Infinity','-Infinity') AND c.high::text NOT IN ('NaN','Infinity','-Infinity')
                        AND c.low::text NOT IN ('NaN','Infinity','-Infinity') AND c.close::text NOT IN ('NaN','Infinity','-Infinity')
                        AND c.volume::text NOT IN ('NaN','Infinity','-Infinity')
                    THEN CASE WHEN a.status='Repaired' OR EXISTS (
                        SELECT 1 FROM repair_changes rc JOIN repair_runs rr ON rr.id=rc.run_id
                        WHERE rr.provider_id=a.provider_id AND rr.instrument=a.instrument AND rr.interval_seconds=a.interval_seconds
                        AND rc.open_time=a.open_time) THEN 'Repaired' ELSE 'Covered' END
                    WHEN EXISTS (SELECT 1 FROM market_coverage mc WHERE mc.provider_id=a.provider_id
                        AND mc.instrument=a.instrument AND mc.interval_seconds=a.interval_seconds
                        AND (a.open_time < mc.listed_at OR a.open_time >= mc.delisted_at OR
                            (a.open_time < mc.documented_until AND EXISTS (SELECT 1 FROM market_coverage_exceptions e
                                WHERE e.provider_id=a.provider_id AND e.instrument=a.instrument AND e.interval_seconds=a.interval_seconds
                                AND a.open_time >= e.start_time AND a.open_time < e.end_time)))) THEN 'Excluded'
                    ELSE 'Unresolved' END AS state
                FROM archive_anomaly_intervals a
                LEFT JOIN candles c ON c.provider_id=a.provider_id AND c.instrument=a.instrument
                    AND c.interval_seconds=a.interval_seconds AND c.open_time=a.open_time
                WHERE a.provider_id=(SELECT id FROM series) AND a.instrument=$2 AND a.interval_seconds=$3
                    AND a.open_time >= $4 AND a.open_time < $5
            )
            SELECT (SELECT count(*) FROM archive_rejections ar JOIN import_runs r ON r.id=ar.run_id
                WHERE r.provider_id=(SELECT id FROM series) AND r.instrument=$2 AND r.interval_seconds=$3
                    AND ar.affected_start < $5 AND ar.affected_end > $4),
                count(*), count(*) FILTER (WHERE state='Repaired'), count(*) FILTER (WHERE state='Covered'),
                count(*) FILTER (WHERE state='Excluded'), count(*) FILTER (WHERE state='Unresolved'),
                ARRAY(SELECT open_time FROM affected WHERE state='Unresolved' ORDER BY open_time LIMIT 1000)
            FROM affected
            """, connection, transaction);
        command.Parameters.AddWithValue(market.Provider);
        command.Parameters.AddWithValue(market.Instrument);
        command.Parameters.AddWithValue(market.IntervalSeconds);
        command.Parameters.AddWithValue(market.Start);
        command.Parameters.AddWithValue(market.End);
        await using var reader = await command.ExecuteReaderAsync(token);
        await reader.ReadAsync(token);
        return new(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3),
            reader.GetInt64(4), reader.GetInt64(5), reader.GetFieldValue<DateTimeOffset[]>(6));
    }
}
