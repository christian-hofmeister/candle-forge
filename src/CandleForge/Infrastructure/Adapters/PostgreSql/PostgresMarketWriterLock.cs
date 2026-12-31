using System.Buffers.Binary;
using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CandleForge.Application.Configuration;
using CandleForge.Application.Contracts;
using CandleForge.Application.Exceptions;
using CandleForge.Application.Ports;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace CandleForge.Infrastructure.Adapters.PostgreSql;

public sealed class PostgresMarketWriterLock(NpgsqlDataSource source, TimeProvider timeProvider,
    IOptions<MarketWriterLockOptions> settings, IOptions<ArchivePersistenceOptions> persistence,
    ILogger<PostgresMarketWriterLock> logger) : IMarketWriterLock
{
    public async Task<IMarketWriterLease> AcquireAsync(ImportRequest market, CancellationToken cancellationToken)
    {
        if (new NpgsqlConnectionStringBuilder(source.ConnectionString).Multiplexing)
            throw new InvalidOperationException("Writer locks require a non-multiplexed PostgreSQL session.");
        var options = settings.Value;
        if (!options.IsValid()) throw new ArgumentException("Invalid market writer lock settings.");
        using var timeout = new CancellationTokenSource(options.AcquireTimeout, timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, cancellationToken);
        NpgsqlConnection? connection = null;
        try
        {
            connection = await source.OpenConnectionAsync(linked.Token);
            // A stable, domain-separated key is shared across processes and ranges.
            // A hash collision can only serialize unrelated series, never bypass a lock.
            var identity = string.Join('\0', "candle-forge.writer.v1", market.Provider, market.Instrument,
                market.IntervalSeconds.ToString(CultureInfo.InvariantCulture));
            var key = BinaryPrimitives.ReadInt64BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
            while (true)
            {
                await using var command = new NpgsqlCommand("SELECT pg_try_advisory_lock($1)", connection);
                command.Parameters.AddWithValue(key);
                if ((bool)(await command.ExecuteScalarAsync(linked.Token))!)
                {
                    linked.Token.ThrowIfCancellationRequested();
                    var lease = new Lease(connection, key, market, timeProvider, persistence, logger);
                    connection = null;
                    return lease;
                }
                await Task.Delay(options.PollInterval, timeProvider, linked.Token);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new WriterLockTimeoutException($"Timed out acquiring writer lock for {market.Provider} {market.Instrument} {market.IntervalSeconds}s.");
        }
        finally
        {
            if (connection is not null)
            {
                // Acquisition cancellation can have an uncertain server outcome. Evict
                // this physical session instead of returning a possibly locked session.
                NpgsqlConnection.ClearPool(connection);
                await connection.DisposeAsync();
            }
        }
    }

    private sealed class Lease : IMarketWriterLease
    {
        private readonly NpgsqlConnection connection;
        private readonly long key;
        private readonly ImportRequest market;
        private readonly ILogger logger;
        private readonly CancellationTokenSource lost = new();
        private int disposed;
        public ICandleStore Candles { get; }
        public IImportRecoveryStore Recovery { get; }
        public ISyncProgressStore Sync { get; }
        public IRepairStore Repair { get; }
        public CancellationToken OwnershipLost => lost.Token;

        public Lease(NpgsqlConnection connection, long key, ImportRequest market, TimeProvider time,
            IOptions<ArchivePersistenceOptions> persistence, ILogger logger)
        {
            (this.connection, this.key, this.market, this.logger) = (connection, key, market, logger);
            connection.StateChange += StateChanged;
            var access = new PostgresConnectionAccess(connection, market, () => disposed == 0 && !lost.IsCancellationRequested);
            Candles = new PostgresCandleStore(access);
            Recovery = new PostgresImportRecoveryStore(access, time, persistence);
            Sync = new PostgresSyncProgressStore(access, logger);
            Repair = new PostgresRepairStore(access);
        }

        private void StateChanged(object? sender, StateChangeEventArgs args)
        {
            if (args.CurrentState is ConnectionState.Broken or ConnectionState.Closed) lost.Cancel();
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            connection.StateChange -= StateChanged;
            try
            {
                if (connection.State == ConnectionState.Open)
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    await using var unlock = new NpgsqlCommand("SELECT pg_advisory_unlock($1)", connection);
                    unlock.Parameters.AddWithValue(key);
                    if (!(bool)(await unlock.ExecuteScalarAsync(timeout.Token))!) NpgsqlConnection.ClearPool(connection);
                }
                else NpgsqlConnection.ClearPool(connection);
            }
            catch (Exception exception) when (exception is NpgsqlException or OperationCanceledException or InvalidOperationException)
            {
                NpgsqlConnection.ClearPool(connection);
                logger.LogWarning("Closed writer session after release failure for {Provider} {Instrument} {IntervalSeconds}; {ErrorType}",
                    market.Provider, market.Instrument, market.IntervalSeconds, exception.GetType().Name);
            }
            finally { await connection.DisposeAsync(); lost.Dispose(); }
        }
    }
}
