using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;
using Npgsql;

namespace CandleForge.Infrastructure.Adapters.PostgreSql;

/// <summary>
/// 
/// </summary>
/// <param name="dataSource"></param>
public sealed class PostgresSyncAttemptStore(NpgsqlDataSource dataSource) : ISyncAttemptStore
{
    public async Task StartAsync(Guid id, string instrument, DateTimeOffset startedAt, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            INSERT INTO sync_attempts(id, provider, instrument, started_at, outcome)
            VALUES ($1, $2, $3, $4, 'Running')
            """);
        command.Parameters.AddWithValue(id);
        command.Parameters.AddWithValue(MarketProviders.BinanceSpot);
        command.Parameters.AddWithValue(instrument);
        command.Parameters.AddWithValue(startedAt);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task FinishAsync(Guid id, string outcome, DateTimeOffset finishedAt, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            UPDATE sync_attempts SET outcome = $2, finished_at = $3 WHERE id = $1 AND outcome = 'Running'
            """);
        command.Parameters.AddWithValue(id);
        command.Parameters.AddWithValue(outcome);
        command.Parameters.AddWithValue(finishedAt);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException("Sync attempt is no longer running.");
    }
}
