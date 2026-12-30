using System.Data;
using CandleForge.Application.Contracts;
using CandleForge.Application.Exceptions;
using Npgsql;

namespace CandleForge.Infrastructure.Adapters.PostgreSql;

internal sealed class PostgresConnectionAccess
{
    private readonly NpgsqlDataSource? source;
    private readonly NpgsqlConnection? leased;
    private readonly ImportRequest? market;
    private readonly Func<bool>? owned;

    public PostgresConnectionAccess(NpgsqlDataSource source) => this.source = source;
    public PostgresConnectionAccess(NpgsqlConnection leased, ImportRequest market, Func<bool> owned) =>
        (this.leased, this.market, this.owned) = (leased, market, owned);

    public void ValidateMarket(ImportRequest request)
    {
        if (market is not null && (request.Provider != market.Provider || request.Instrument != market.Instrument || request.IntervalSeconds != market.IntervalSeconds))
            throw new InvalidOperationException("Writer lease belongs to a different market series.");
    }

    public async ValueTask<Scope> OpenAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (leased is null) return new(await source!.OpenConnectionAsync(cancellationToken), true);
        if (owned!() && leased.State == ConnectionState.Open) return new(leased, false);
        throw new WriterLockLostException("The writer session is no longer owned; reacquire the series lock before retrying.");
    }

    internal sealed class Scope(NpgsqlConnection connection, bool ownsConnection) : IAsyncDisposable
    {
        public NpgsqlConnection Connection { get; } = connection;
        public ValueTask DisposeAsync() => ownsConnection ? Connection.DisposeAsync() : ValueTask.CompletedTask;
    }
}
