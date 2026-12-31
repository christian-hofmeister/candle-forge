using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;
using CandleForge.Domain;
using Npgsql;
using NpgsqlTypes;

namespace CandleForge.Infrastructure.Adapters.PostgreSql;

public sealed class PostgresSimulationStore(NpgsqlDataSource dataSource) : ISimulationStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    public async Task<SimulationSnapshot> StartAsync(SimulationRequest request, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        var strategy = request.CreateStrategy();
        await ExecuteAsync(connection, transaction, """
            INSERT INTO strategy_versions(code, version, description)
            VALUES ($1,$2,$3)
            ON CONFLICT (code, version) DO NOTHING
            """, cancellationToken, strategy.Code, strategy.Version, (strategy.Code, strategy.Version) switch
            {
                ("mean-reversion", "1") => "Close-to-close lookback drop entry; shared net close-time exits; no scale-in",
                ("mean-reversion", "2") => "Mean reversion with a bar-count cooldown after an executed stop-loss exit; next-open execution",
                ("breakout", "1") => "Close above previous lookback high; exit after holding bars; long-only",
                ("breakout", "2") => "Breakout with net close-time profit/loss targets and maximum holding bars; next-open execution",
                _ => "Breakout with at most one loss-triggered scale-in; shared exits; holding limit from initial entry"
            });
        var parameters = JsonSerializer.Serialize(request.Parameters, request.Parameters.GetType(), JsonOptions);
        var configurationId = (Guid)(await ScalarAsync(connection, transaction, """
            INSERT INTO strategy_configurations(id, strategy_version_id, parameters)
            VALUES ($1, (SELECT id FROM strategy_versions WHERE code = $3 AND version = $4), $2)
            ON CONFLICT (strategy_version_id, parameters) DO UPDATE SET parameters = EXCLUDED.parameters
            RETURNING id
            """, cancellationToken, Guid.NewGuid(), Json(parameters), strategy.Code, strategy.Version))!;
        var runId = Guid.NewGuid();
        var market = request.Market;
        var providerId = await ScalarAsync(connection, transaction, "SELECT id FROM providers WHERE code = $1", cancellationToken, market.Provider)
            ?? throw new InvalidDataException("No imported provider exists. Import market data first.");
        var buildHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(typeof(SimulationEngine).Assembly.Location, cancellationToken)));
        await ExecuteAsync(connection, transaction, """
            INSERT INTO simulation_runs(id, configuration_id, provider_id, instrument, interval_seconds, start_time, end_time,
                initial_capital, fee_rate, slippage_rate, execution_model, engine_version, build_hash, data_hash, status, created_at)
            VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,'NextOpen-FeeInclusiveBudget-MarkToMarket-StrictGaps',$11,$12,'pending','Running',$13)
            """, cancellationToken, runId, configurationId, providerId, market.Instrument, market.IntervalSeconds,
            market.Start, market.End, request.InitialCapital, request.FeeRate, request.SlippageRate, SimulationEngine.Version, buildHash, now);
        await ExecuteAsync(connection, transaction, """
            INSERT INTO simulation_candles(run_id, open_time, open, high, low, close, volume)
            SELECT $1, open_time, open, high, low, close, volume FROM candles
            WHERE provider_id = $2 AND instrument = $3 AND interval_seconds = $4 AND open_time >= $5 AND open_time < $6
            """, cancellationToken, runId, providerId, market.Instrument, market.IntervalSeconds, market.Start, market.End);
        var candles = new List<Candle>();
        await using (var command = new NpgsqlCommand("SELECT open_time, open, high, low, close, volume FROM simulation_candles WHERE run_id = $1 ORDER BY open_time", connection, transaction))
        {
            command.Parameters.AddWithValue(runId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                candles.Add(new(reader.GetFieldValue<DateTimeOffset>(0), reader.GetDecimal(1), reader.GetDecimal(2), reader.GetDecimal(3), reader.GetDecimal(4), reader.GetDecimal(5)));
        }
        var dataHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(candles, JsonOptions))));
        await ExecuteAsync(connection, transaction, "UPDATE simulation_runs SET data_hash = $2 WHERE id = $1", cancellationToken, runId, dataHash);
        await transaction.CommitAsync(cancellationToken);
        return new(runId, candles);
    }

    public async Task CompleteAsync(Guid runId, SimulationResult result, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        // Lock the state before persisting anything; repeated finalization cannot overwrite a completed run.
        var status = await ScalarAsync(connection, transaction, "SELECT status FROM simulation_runs WHERE id = $1 FOR UPDATE", cancellationToken, runId);
        if (!Equals(status, "Running")) throw new InvalidOperationException("Only a Running simulation can be completed.");
        await ExecuteAsync(connection, transaction, """
            INSERT INTO simulation_decisions
            SELECT $1, x.* FROM jsonb_to_recordset($2) AS x(sequence integer, time timestamptz, action text, reason text,
                budget numeric, quantity numeric, threshold numeric, signal_close numeric, cash numeric, position_quantity numeric)
            """, cancellationToken, runId, Json(JsonSerializer.Serialize(result.Decisions, JsonOptions)));
        await ExecuteAsync(connection, transaction, """
            INSERT INTO simulation_orders
            SELECT $1, x.* FROM jsonb_to_recordset($2) AS x(decision_sequence integer, side text, budget numeric,
                quantity numeric, status text, reason text)
            """, cancellationToken, runId, Json(JsonSerializer.Serialize(result.Orders, JsonOptions)));
        await ExecuteAsync(connection, transaction, """
            INSERT INTO simulation_fills
            SELECT $1, x.* FROM jsonb_to_recordset($2) AS x(decision_sequence integer, time timestamptz, side text,
                price numeric, quantity numeric, fee numeric)
            """, cancellationToken, runId, Json(JsonSerializer.Serialize(result.Fills, JsonOptions)));
        await ExecuteAsync(connection, transaction, """
            INSERT INTO simulation_equity
            SELECT $1, x.* FROM jsonb_to_recordset($2) AS x(time timestamptz, cash numeric, quantity numeric, close numeric, equity numeric)
            """, cancellationToken, runId, Json(JsonSerializer.Serialize(result.Equity, JsonOptions)));
        await ExecuteAsync(connection, transaction, """
            INSERT INTO simulation_results VALUES ($1,$2,$3,$4,$5,$6,$7,$8,'1')
            """, cancellationToken, runId, result.FinalCash, result.FinalQuantity, result.FinalEquity, result.ReturnPercent,
            result.MaxDrawdownPercent, result.TotalFees, result.Fills.Count);
        await ExecuteAsync(connection, transaction, "UPDATE simulation_runs SET status = 'Completed', finished_at = $2 WHERE id = $1", cancellationToken, runId, now);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task FailAsync(Guid runId, string status, string errorCode, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (status is not ("Failed" or "Cancelled")) throw new ArgumentException("Invalid failure status.");
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await ExecuteAsync(connection, null, "UPDATE simulation_runs SET status = $2, error_code = $3, finished_at = $4 WHERE id = $1 AND status = 'Running'",
            cancellationToken, runId, status, errorCode, now);
    }

    private static NpgsqlParameter Json(string value) => new() { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = value };

    private static NpgsqlCommand Command(NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql, object[] values)
    {
        var command = new NpgsqlCommand(sql, connection, transaction);
        foreach (var value in values)
            if (value is NpgsqlParameter parameter) command.Parameters.Add(parameter);
            else command.Parameters.AddWithValue(value);
        return command;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql,
        CancellationToken cancellationToken, params object[] values)
    {
        await using var command = Command(connection, transaction, sql, values);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<object?> ScalarAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql,
        CancellationToken cancellationToken, params object[] values)
    {
        await using var command = Command(connection, transaction, sql, values);
        return await command.ExecuteScalarAsync(cancellationToken);
    }
}
