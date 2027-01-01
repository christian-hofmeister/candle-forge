using System.Data;
using CandleForge.Application.Configuration;
using CandleForge.Application.Contracts;
using CandleForge.Application.Exceptions;
using CandleForge.Application.Ports;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace CandleForge.Infrastructure.Adapters.PostgreSql;

/// <summary>Owns the operation session; metadata contexts borrow it briefly and never own its connection.</summary>
internal sealed class PostgresMarketMaintenanceLease : IMarketMaintenanceLease
{
    private readonly NpgsqlConnection connection;
    private readonly long key;
    private readonly TimeProvider clock;
    private readonly MarketMaintenanceOptions options;
    private readonly ILogger logger;
    private readonly MaintenanceOperation operation;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly CancellationTokenSource lost = new();
    private readonly CancellationTokenSource stopping = new();
    private readonly Task heartbeat;
    private int disposed;

    public IMarketMaintenanceStore Store { get; }
    public CancellationToken OwnershipLost => lost.Token;

    /// <summary>
    /// Initializes a new instance of the <see cref="PostgresMarketMaintenanceLease"/> class.
    /// </summary>
    /// <param name="connection">The PostgreSQL connection to use for the lease.</param>
    /// <param name="key">The unique key identifying the lease.</param>
    /// <param name="operation">The maintenance operation associated with the lease.</param>
    /// <param name="clock">The time provider for managing lease timing.</param>
    /// <param name="options">The maintenance options.</param>
    /// <param name="logger">The logger for logging lease events.</param>
    public PostgresMarketMaintenanceLease(
        NpgsqlConnection connection, 
        long key, 
        MaintenanceOperation operation,
        TimeProvider clock, 
        MarketMaintenanceOptions options, 
        ILogger logger)
    {
        this.connection = connection;
        this.key = key;
        this.operation = operation;
        this.clock = clock;
        this.options = options;
        this.logger = logger;
        connection.StateChange += StateChanged;
        Store = new PostgresMarketMaintenanceStore(this, operation);
        heartbeat = MonitorAsync();
    }

    /// <summary>
    /// Executes the given action within the context of the market series database, ensuring lease ownership.
    /// </summary>
    /// <typeparam name="T">The type of the result returned by the action.</typeparam>
    /// <param name="action">The action to execute within the database context.</param>
    /// <param name="cancellationToken">The cancellation token to observe.</param>
    /// <returns>The result of the action.</returns>
    internal async Task<T> WithContextAsync<T>(Func<MarketSeriesDbContext, CancellationToken, Task<T>> action,
        CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lost.Token);
        await gate.WaitAsync(linked.Token);
        try
        {
            EnsureOwnership();
            // Fencing metadata with the actual lock session makes a lost connection incapable of later
            // recovering, claiming or finishing rows under an obsolete operation lease.
            var contextOptions = new DbContextOptionsBuilder<MarketSeriesDbContext>().UseNpgsql(connection).Options;
            await using var context = new MarketSeriesDbContext(contextOptions);
            return await action(context, linked.Token);
        }
        finally { gate.Release(); }
    }

    /// <summary>
    /// Monitors the lease to ensure it remains valid and the connection is alive.
    /// </summary>
    /// <returns>A task representing the asynchronous monitoring operation.</returns>
    private async Task MonitorAsync()
    {
        try
        {
            while (true)
            {
                await Task.Delay(options.HeartbeatInterval, clock, stopping.Token);
                await gate.WaitAsync(stopping.Token);
                try
                {
                    EnsureOwnership();
                    using var timeout = new CancellationTokenSource(options.CleanupTimeout, clock);
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, stopping.Token);
                    await using var command = new NpgsqlCommand("SELECT 1", connection);
                    await command.ExecuteScalarAsync(linked.Token);
                }
                finally { gate.Release(); }
            }
        }
        catch (Exception) when (stopping.IsCancellationRequested || Volatile.Read(ref disposed) != 0) { }
        catch (Exception exception)
        {
            lost.Cancel();
            logger.LogWarning("Maintenance operation {Operation} lost its lock session ({ErrorType}).", operation, exception.GetType().Name);
        }
    }

    private void EnsureOwnership()
    {
        if (Volatile.Read(ref disposed) != 0 || lost.IsCancellationRequested || connection.State != ConnectionState.Open)
            throw new MaintenanceLeaseLostException();
    }

    private void StateChanged(object? sender, StateChangeEventArgs args)
    {
        if (args.CurrentState is ConnectionState.Broken or ConnectionState.Closed) lost.Cancel();
    }

    /// <summary>
    /// Disposes the lease asynchronously, releasing any held resources and the advisory lock.
    /// </summary>
    /// <returns>A task representing the asynchronous disposal operation.</returns>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        await stopping.CancelAsync();
        await heartbeat;
        await gate.WaitAsync();
        connection.StateChange -= StateChanged;
        try
        {
            if (lost.IsCancellationRequested || connection.State != ConnectionState.Open) NpgsqlConnection.ClearPool(connection);
            else
            {
                using var timeout = new CancellationTokenSource(options.CleanupTimeout, clock);
                await using var command = new NpgsqlCommand("SELECT pg_advisory_unlock($1)", connection);
                command.Parameters.AddWithValue(key);
                if (!(bool)(await command.ExecuteScalarAsync(timeout.Token))!) NpgsqlConnection.ClearPool(connection);
            }
        }
        catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException or OperationCanceledException)
        {
            NpgsqlConnection.ClearPool(connection);
            logger.LogWarning("Closed maintenance operation {Operation} session after release failure ({ErrorType}).", operation, exception.GetType().Name);
        }
        finally
        {
            await connection.DisposeAsync();
            gate.Release();
            gate.Dispose();
            stopping.Dispose();
            lost.Dispose();
        }
    }
}
