using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using CandleForge.Application.Contracts;
using CandleForge.Application.UseCases;
using CandleForge.Infrastructure.Adapters.PostgreSql;
using Npgsql;

internal static class VerificationBenchmark
{
    private sealed class BenchmarkClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
    private const string Validity = """
        bool_and(open::text NOT IN ('NaN','Infinity','-Infinity') AND high::text NOT IN ('NaN','Infinity','-Infinity')
            AND low::text NOT IN ('NaN','Infinity','-Infinity') AND close::text NOT IN ('NaN','Infinity','-Infinity')
            AND volume::text NOT IN ('NaN','Infinity','-Infinity') AND low > 0 AND high >= low
            AND open BETWEEN low AND high AND close BETWEEN low AND high AND volume >= 0)
        """;

    public static async Task RunAsync(NpgsqlDataSource data, ImportRequest market, int count, int samples, object? postgres)
    {
        await using (var seed = data.CreateCommand("""
            INSERT INTO providers(code) VALUES('binance-spot');
            INSERT INTO market_coverage(provider_id,instrument,interval_seconds,listed_at,documented_until,evidence)
            SELECT id,'BTCUSDT',60,@start,@end,'synthetic benchmark' FROM providers;
            INSERT INTO candles(provider_id,instrument,interval_seconds,open_time,open,high,low,close,volume)
            SELECT id,'BTCUSDT',60,@start + n * interval '1 minute',10,11,9,10,0 FROM providers
            CROSS JOIN generate_series(0,@count-1) n WHERE n % 15000 <> 1;
            INSERT INTO archive_anomaly_intervals(provider_id,instrument,interval_seconds,open_time,status)
            SELECT provider_id,instrument,interval_seconds,open_time,'Repaired' FROM candles ORDER BY open_time LIMIT 21551;
            ANALYZE candles;
            ANALYZE archive_anomaly_intervals;
            """))
        {
            seed.CommandTimeout = 600;
            seed.Parameters.AddWithValue("start", market.Start);
            seed.Parameters.AddWithValue("end", market.End);
            seed.Parameters.AddWithValue("count", count);
            await seed.ExecuteNonQueryAsync();
        }
        var oldSql = $"""
            SELECT open_time,count(*),{Validity} FROM candles c JOIN providers p ON p.id=c.provider_id
            WHERE p.code='binance-spot' AND c.instrument='BTCUSDT' AND c.interval_seconds=60
              AND open_time >= $1 AND open_time < $2 GROUP BY open_time ORDER BY open_time LIMIT 2000
            """;
        var monthSql = $"""
            SELECT open_time,count(*),{Validity} FROM candles
            WHERE provider_id=1 AND instrument='BTCUSDT' AND interval_seconds=60
              AND open_time >= $1 AND open_time < $2 GROUP BY open_time ORDER BY open_time LIMIT 50001
            """;
        var legacyTimes = new List<double>();
        for (var index = 0; index < samples; index++)
        {
            var start = market.Start.AddMinutes((long)index * Math.Max(0, count - 2000) / Math.Max(1, samples - 1));
            var watch = Stopwatch.StartNew();
            await using var command = data.CreateCommand(oldSql);
            command.CommandTimeout = 180;
            command.Parameters.AddWithValue(start);
            command.Parameters.AddWithValue(market.End);
            await using var rows = await command.ExecuteReaderAsync();
            while (await rows.ReadAsync()) { }
            legacyTimes.Add(watch.Elapsed.TotalSeconds);
        }
        var oldPlan = await PlanAsync(data, oldSql, market.Start, market.End);
        var monthPlan = await PlanAsync(data, monthSql, market.Start,
            market.Start.AddMonths(1) < market.End ? market.Start.AddMonths(1) : market.End);

        var status = new BuildMarketStatus(new PostgresVerificationReader(data), new BenchmarkClock(market.End));
        async Task<object> ReportAsync(string label)
        {
            using var process = Process.GetCurrentProcess();
            var cpu = process.TotalProcessorTime;
            var watch = Stopwatch.StartNew();
            var report = await status.ExecuteAsync(market.Provider, market.Instrument, market.IntervalSeconds,
                market.Start, market.End, default);
            watch.Stop();
            process.Refresh();
            return new { Label = label, Seconds = watch.Elapsed.TotalSeconds,
                CpuSeconds = (process.TotalProcessorTime - cpu).TotalSeconds,
                PeakWorkingSetMiB = process.PeakWorkingSet64 / (1024d * 1024),
                report.Verification.Actual, report.Verification.Missing, report.Verification.Execution };
        }
        var full = await ReportAsync("Cold");
        var warm = await ReportAsync("Warm");
        await using (var update = data.CreateCommand("UPDATE candles SET volume=1 WHERE open_time=$1"))
        {
            update.Parameters.AddWithValue(market.Start);
            await update.ExecuteNonQueryAsync();
        }
        var changed = await ReportAsync("OneChangedMonth");
        await using var sizes = data.CreateCommand("""
            SELECT pg_total_relation_size('candles'),pg_indexes_size('candles'),
                pg_total_relation_size('market_verification_months')+pg_total_relation_size('market_verification_progress')
            """);
        await using var sizeRows = await sizes.ExecuteReaderAsync();
        await sizeRows.ReadAsync();
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            RequestedIntervals = count, LegacyPageSamplesSeconds = legacyTimes, LegacyPlan = oldPlan, MonthPlan = monthPlan,
            Full = full, Warm = warm, Changed = changed, CandlesBytes = sizeRows.GetInt64(0),
            CandleIndexBytes = sizeRows.GetInt64(1), VerificationStorageBytes = sizeRows.GetInt64(2),
            Postgres = postgres, Runtime = RuntimeInformation.FrameworkDescription,
            LogicalProcessors = Environment.ProcessorCount, OS = RuntimeInformation.OSDescription
        }));
    }

    private static async Task<List<string>> PlanAsync(NpgsqlDataSource data, string sql, DateTimeOffset start, DateTimeOffset end)
    {
        await using var command = data.CreateCommand("EXPLAIN (ANALYZE, BUFFERS) " + sql);
        command.CommandTimeout = 180;
        command.Parameters.AddWithValue(start);
        command.Parameters.AddWithValue(end);
        var plan = new List<string>();
        await using var rows = await command.ExecuteReaderAsync();
        while (await rows.ReadAsync()) plan.Add(rows.GetString(0));
        return plan;
    }
}
