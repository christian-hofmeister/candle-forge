using System.Data;
using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;
using CandleForge.Domain;
using Npgsql;

namespace CandleForge.Infrastructure.Adapters.PostgreSql;

public sealed class PostgresTradeReportReader(NpgsqlDataSource dataSource) : ITradeReportReader
{
    public async Task<TradeReportData> ReadAsync(Guid runId, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        await using (var status = new NpgsqlCommand("SELECT status FROM simulation_runs WHERE id = $1", connection, transaction))
        {
            status.Parameters.AddWithValue(runId);
            var value = await status.ExecuteScalarAsync(cancellationToken);
            if (value is null) throw new InvalidOperationException("Simulation run not found.");
            if (!Equals(value, "Completed")) throw new InvalidOperationException("Trade reports require a Completed simulation run.");
        }
        TradeReportData data;
        await using (var command = new NpgsqlCommand("""
            SELECT r.instrument, p.code, v.code, v.version, r.start_time, r.end_time, r.initial_capital,
                   s.final_equity, s.final_quantity, s.total_fees, s.max_drawdown_percent, r.fee_rate, r.slippage_rate,
                   (SELECT close FROM simulation_candles WHERE run_id = r.id ORDER BY open_time DESC LIMIT 1),
                   c.parameters, r.execution_model, r.interval_seconds
            FROM simulation_runs r
            JOIN providers p ON p.id = r.provider_id
            JOIN strategy_configurations c ON c.id = r.configuration_id
            JOIN strategy_versions v ON v.id = c.strategy_version_id
            JOIN simulation_results s ON s.run_id = r.id
            WHERE r.id = $1
            """, connection, transaction))
        {
            command.Parameters.AddWithValue(runId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) throw new InvalidDataException("Completed run has no results.");
            var supportedStrategy = reader.GetString(2) == "breakout" && reader.GetString(3) is "1" or "2" or "3"
                || reader.GetString(2) == "mean-reversion" && reader.GetString(3) is "1" or "2";
            if (!supportedStrategy ||
                reader.GetString(15) != "NextOpen-FeeInclusiveBudget-MarkToMarket-StrictGaps")
                throw new InvalidOperationException("The report supports breakout v1/v2/v3 and mean-reversion v1/v2 with next-open execution.");
            data = new(runId, reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.GetFieldValue<DateTimeOffset>(4), reader.GetFieldValue<DateTimeOffset>(5),
                reader.GetDecimal(6), reader.GetDecimal(7), reader.GetDecimal(8), reader.GetDecimal(9), reader.GetDecimal(10),
                reader.GetDecimal(11), reader.GetDecimal(12), reader.GetDecimal(13), null, null, [])
                { IntervalSeconds = reader.GetInt32(16) };
            using var json = System.Text.Json.JsonDocument.Parse(reader.GetString(14));
            var lookback = json.RootElement.GetProperty("lookback_bars").GetInt32();
            if (lookback < 1 || lookback == int.MaxValue) throw new InvalidDataException("Invalid recorded lookback.");
        }
        // Use the ordered snapshot and the recorded configuration, not live import data.
        await using (var benchmark = new NpgsqlCommand("""
            SELECT open_time, open FROM simulation_candles WHERE run_id = $1 ORDER BY open_time
            OFFSET (SELECT (c.parameters->>'lookback_bars')::integer + 1 FROM simulation_runs r
                    JOIN strategy_configurations c ON c.id = r.configuration_id WHERE r.id = $1) LIMIT 1
            """, connection, transaction))
        {
            benchmark.Parameters.AddWithValue(runId);
            await using var reader = await benchmark.ExecuteReaderAsync(cancellationToken);
            data = await reader.ReadAsync(cancellationToken)
                ? data with { BenchmarkEntryTime = reader.GetFieldValue<DateTimeOffset>(0), BenchmarkOpen = reader.GetDecimal(1) }
                : data with { BenchmarkEntryTime = null };
        }
        var fills = new List<TradeFill>();
        await using (var command = new NpgsqlCommand("""
            SELECT f.time, f.decision_sequence, f.side, f.price, f.quantity, f.fee, d.reason
            FROM simulation_fills f
            JOIN simulation_decisions d ON (d.run_id, d.sequence) = (f.run_id, f.decision_sequence)
            WHERE f.run_id = $1 ORDER BY f.time, f.decision_sequence
            """, connection, transaction))
        {
            command.Parameters.AddWithValue(runId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                fills.Add(new(reader.GetFieldValue<DateTimeOffset>(0), reader.GetInt32(1), reader.GetString(2), reader.GetDecimal(3),
                    reader.GetDecimal(4), reader.GetDecimal(5), reader.GetString(6)));
        }
        var candles = new List<Candle>();
        await using (var command = new NpgsqlCommand("""
            SELECT open_time, open, high, low, close, volume FROM simulation_candles
            WHERE run_id = $1 ORDER BY open_time
            """, connection, transaction))
        {
            command.Parameters.AddWithValue(runId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                candles.Add(new(reader.GetFieldValue<DateTimeOffset>(0), reader.GetDecimal(1), reader.GetDecimal(2),
                    reader.GetDecimal(3), reader.GetDecimal(4), reader.GetDecimal(5)));
        }
        await transaction.CommitAsync(cancellationToken);
        return data with { Fills = fills, Candles = candles };
    }
}
