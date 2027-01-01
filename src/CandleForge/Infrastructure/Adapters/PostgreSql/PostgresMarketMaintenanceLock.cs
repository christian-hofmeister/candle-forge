using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using CandleForge.Application.Configuration;
using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace CandleForge.Infrastructure.Adapters.PostgreSql;


/// <summary>
/// Represents a PostgreSQL-based market maintenance operation lock.
/// </summary>
/// <remarks>
/// Implements the IMarketMaintenanceOperationLock interface using PostgreSQL advisory locks.
/// </remarks>
public sealed class PostgresMarketMaintenanceLock(
    NpgsqlDataSource source, 
    TimeProvider clock,
    IOptions<MarketMaintenanceOptions> configuration, 
    ILogger<PostgresMarketMaintenanceLock> logger) 
        : IMarketMaintenanceOperationLock
{
    public async Task<IMarketMaintenanceLease?> TryAcquireAsync(MaintenanceOperation operation, CancellationToken cancellationToken)
    {
        var options = configuration.Value;
        if (!options.IsValid()) throw new ArgumentException("Invalid market maintenance settings.");
        _ = options.BudgetFor(operation);
        var key = BinaryPrimitives.ReadInt64BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes($"candle-forge.maintenance.v1\0{operation}")));
        using var timeout = new CancellationTokenSource(options.OperationLockTimeout, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, cancellationToken);
        NpgsqlConnection? connection = null;
        var lockMayBeHeld = false;
        var observedBusy = false;
        try
        {
            connection = await source.OpenConnectionAsync(linked.Token);
            while (true)
            {
                await using var command = new NpgsqlCommand("SELECT pg_try_advisory_lock($1)", connection);
                command.Parameters.AddWithValue(key);
                lockMayBeHeld = true;
                if ((bool)(await command.ExecuteScalarAsync(linked.Token))!)
                {
                    linked.Token.ThrowIfCancellationRequested();
                    var lease = new PostgresMarketMaintenanceLease(connection, key, operation, clock, options, logger);
                    connection = null;
                    return lease;
                }
                lockMayBeHeld = false;
                observedBusy = true;
                await Task.Delay(options.OperationLockPollInterval, clock, linked.Token);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && observedBusy)
        { return null; }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        { throw new TimeoutException("Maintenance operation lease acquisition timed out while communicating with PostgreSQL.", exception); }
        finally
        {
            if (connection is not null)
            {
                // An uncertain, cancelled acquisition must never return a potentially locked session to the pool.
                if (lockMayBeHeld) NpgsqlConnection.ClearPool(connection);
                await connection.DisposeAsync();
            }
        }
    }
}
