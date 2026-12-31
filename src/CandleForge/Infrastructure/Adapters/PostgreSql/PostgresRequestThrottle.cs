using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CandleForge.Application.Configuration;
using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace CandleForge.Infrastructure.Adapters.PostgreSql;

public sealed class PostgresRequestThrottle(NpgsqlDataSource source, TimeProvider time,
    IOptions<ThrottleOptions> settings, ILogger<PostgresRequestThrottle> logger) : IRequestThrottle
{
    public async ValueTask<IRequestPermit> AcquireAsync(string policy, int cost, CancellationToken cancellationToken)
    {
        if (!settings.Value.IsValid() || !settings.Value.Policies.TryGetValue(policy, out var options) || cost <= 0 ||
            options.Windows.Values.Any(w => cost > w.Capacity)) throw new ArgumentException("Invalid throttle policy or request cost.");
        if (new NpgsqlConnectionStringBuilder(source.ConnectionString).Multiplexing)
            throw new InvalidOperationException("Shared throttle concurrency requires non-multiplexed sessions.");
        var scope = Hash($"candle-forge.throttle.v1\0{options.Provider}\0{options.Service}\0{options.Scope}");
        var fingerprint = Hash(JsonSerializer.Serialize(options));
        using var timeout = new CancellationTokenSource(options.MaxWait, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, cancellationToken);
        var token = linked.Token;
        NpgsqlConnection? connection = null;
        var started = time.GetTimestamp();
        try
        {
            connection = await source.OpenConnectionAsync(token);
            while (true)
            {
                var now = time.GetUtcNow();
                var wait = TimeSpan.FromMilliseconds(25);
                // Try locks never wait inside a transaction. Session locks cover the full
                // HTTP response lifetime; crashed workers release them through PostgreSQL.
                long? slot = null;
                for (int i = 0; i < options.MaxConcurrency; i++)
                {
                    var key = Key($"{scope}:slot:{i}");
                    await using var take = new NpgsqlCommand("SELECT pg_try_advisory_lock($1)", connection);
                    take.Parameters.AddWithValue(key);
                    if ((bool)(await take.ExecuteScalarAsync(token))!) { slot = key; break; }
                }
                if (slot is not null)
                {
                    bool admitted = false;
                    try
                    {
                        await using var transaction = await connection.BeginTransactionAsync(token);
                        await using var mutex = new NpgsqlCommand("SELECT pg_try_advisory_xact_lock($1)", connection, transaction);
                        mutex.Parameters.AddWithValue(Key(scope + ":state"));
                        if ((bool)(await mutex.ExecuteScalarAsync(token))!)
                        {
                            await using var create = new NpgsqlCommand("""
                                INSERT INTO throttle_scopes(scope,policy_sha256) VALUES($1,$2) ON CONFLICT DO NOTHING
                                """, connection, transaction);
                            create.Parameters.AddWithValue(scope);
                            create.Parameters.AddWithValue(fingerprint);
                            await create.ExecuteNonQueryAsync(token);
                            await using var state = new NpgsqlCommand("SELECT policy_sha256,next_at,cooldown_until FROM throttle_scopes WHERE scope=$1", connection, transaction);
                            state.Parameters.AddWithValue(scope);
                            bool rebind;
                            await using (var reader = await state.ExecuteReaderAsync(token))
                            {
                                await reader.ReadAsync(token);
                                rebind = reader.GetString(0).Length == 0;
                                if (!rebind && reader.GetString(0) != fingerprint) throw new InvalidOperationException("Shared throttle policy differs between workers. Stop workers and follow the documented policy update procedure.");
                                wait = Max(TimeSpan.Zero, Max(reader.GetFieldValue<DateTimeOffset>(1) - now, reader.GetFieldValue<DateTimeOffset>(2) - now));
                            }
                            if (rebind)
                            {
                                await using var bind = new NpgsqlCommand("UPDATE throttle_scopes SET policy_sha256=$2 WHERE scope=$1", connection, transaction);
                                bind.Parameters.AddWithValue(scope);
                                bind.Parameters.AddWithValue(fingerprint);
                                await bind.ExecuteNonQueryAsync(token);
                            }
                            foreach (var window in options.Windows.Values)
                            {
                                var start = WindowStart(now, window.Seconds);
                                await using var budget = new NpgsqlCommand("""
                                    INSERT INTO throttle_windows(scope,seconds,window_start,used) VALUES($1,$2,$3,0)
                                    ON CONFLICT(scope,seconds) DO UPDATE SET
                                        used=CASE WHEN throttle_windows.window_start < EXCLUDED.window_start THEN 0 ELSE throttle_windows.used END,
                                        window_start=greatest(throttle_windows.window_start,EXCLUDED.window_start)
                                    RETURNING window_start,used
                                    """, connection, transaction);
                                budget.Parameters.AddWithValue(scope);
                                budget.Parameters.AddWithValue(window.Seconds);
                                budget.Parameters.AddWithValue(start);
                                await using var reader = await budget.ExecuteReaderAsync(token);
                                await reader.ReadAsync(token);
                                if (reader.GetInt64(1) + cost > window.Capacity)
                                    wait = Max(wait, reader.GetFieldValue<DateTimeOffset>(0).AddSeconds(window.Seconds) - now);
                            }
                            if (wait <= TimeSpan.Zero)
                            {
                                await using var reserve = new NpgsqlCommand("""
                                    WITH reservation AS (UPDATE throttle_scopes SET next_at=$2 WHERE scope=$1 RETURNING scope)
                                    UPDATE throttle_windows SET used=used+$3 WHERE scope IN (SELECT scope FROM reservation)
                                    """, connection, transaction);
                                reserve.Parameters.AddWithValue(scope);
                                reserve.Parameters.AddWithValue(now + options.MinimumInterval);
                                reserve.Parameters.AddWithValue(cost);
                                await reserve.ExecuteNonQueryAsync(token);
                                admitted = true;
                            }
                            await transaction.CommitAsync(token);
                        }
                    }
                    finally
                    {
                        if (!admitted) await UnlockAsync(connection, slot.Value);
                    }
                    if (admitted)
                    {
                        var permit = new Permit(connection, slot.Value, scope, time);
                        connection = null;
                        return permit;
                    }
                }
                if (wait > options.MaxWait - time.GetElapsedTime(started))
                    throw new TimeoutException("Provider throttle wait exceeds the configured admission limit; retry later.");
                logger.LogDebug("Throttle {Policy} scope {ScopeHash} request cost {RequestCost} delayed {Delay}", policy, scope[..12], cost, wait);
                await Task.Delay(Max(wait, TimeSpan.FromMilliseconds(1)), time, token);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new TimeoutException("Provider throttle admission timed out; retry later."); }
        finally
        {
            // Cancellation can leave a session-lock acquisition outcome uncertain.
            if (connection is not null) { NpgsqlConnection.ClearPool(connection); await connection.DisposeAsync(); }
        }
    }

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;
    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static long Key(string value) => BinaryPrimitives.ReadInt64BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static DateTimeOffset WindowStart(DateTimeOffset now, int seconds) => DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds() / seconds * seconds);
    private static async Task UnlockAsync(NpgsqlConnection connection, long key)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var unlock = new NpgsqlCommand("SELECT pg_advisory_unlock($1)", connection);
        unlock.Parameters.AddWithValue(key);
        if (!(bool)(await unlock.ExecuteScalarAsync(timeout.Token).ConfigureAwait(false))!) throw new InvalidOperationException("Throttle permit ownership was lost.");
    }

    private sealed class Permit(NpgsqlConnection connection, long key, string scope, TimeProvider time) : IRequestPermit
    {
        private int disposed;
        public async Task ReportAsync(ThrottleFeedback feedback, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(disposed != 0, this);
            var now = time.GetUtcNow();
            // This short transaction only publishes feedback; no HTTP/throttle wait occurs here.
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using var mutex = new NpgsqlCommand("SELECT pg_advisory_xact_lock($1)", connection, transaction);
            mutex.Parameters.AddWithValue(Key(scope + ":state"));
            await mutex.ExecuteNonQueryAsync(cancellationToken);
            if (feedback.Cooldown is { } cooldown && cooldown > TimeSpan.Zero)
            {
                await using var update = new NpgsqlCommand("UPDATE throttle_scopes SET cooldown_until=greatest(cooldown_until,$2) WHERE scope=$1", connection, transaction);
                update.Parameters.AddWithValue(scope);
                update.Parameters.AddWithValue(now + cooldown);
                await update.ExecuteNonQueryAsync(cancellationToken);
            }
            foreach (var (seconds, used) in feedback.UsedWeights)
            {
                if (seconds <= 0 || used < 0) throw new ArgumentException("Invalid normalized throttle feedback.");
                await using var update = new NpgsqlCommand("""
                    UPDATE throttle_windows SET used=greatest(CASE WHEN window_start < $4 THEN 0 ELSE used END,$3),
                        window_start=greatest(window_start,$4)
                    WHERE scope=$1 AND seconds=$2
                    """, connection, transaction);
                update.Parameters.AddWithValue(scope);
                update.Parameters.AddWithValue(seconds);
                update.Parameters.AddWithValue(used);
                update.Parameters.AddWithValue(WindowStart(now, seconds));
                await update.ExecuteNonQueryAsync(cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            try { await UnlockAsync(connection, key).ConfigureAwait(false); }
            catch { NpgsqlConnection.ClearPool(connection); throw; }
            finally { await connection.DisposeAsync().ConfigureAwait(false); }
        }
    }
}
