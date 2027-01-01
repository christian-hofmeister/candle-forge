using CandleForge.Application.Contracts;
using CandleForge.Application.Exceptions;
using CandleForge.Application.Ports;
using CandleForge.Infrastructure.Adapters.PostgreSql;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace CandleForge.Tests;

/// <summary>
/// Contains tests for the PostgreSQL implementation of the market series registry.
/// </summary>
public sealed partial class PostgresTests
{
    /// <summary>
    /// The baseline start time used for registry tests.
    /// </summary>
    private static readonly DateTimeOffset RegistryStart = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [PostgresFact]
    public async Task SeriesRegistryUsesScopedEfCoreAndDatabaseOwnedAuditAndRevision()
    {
        await WithBulkDatabase(async source =>
        {
            await using var services = RegistryServices(source);
            await using var firstScope = services.CreateAsyncScope();
            await using var secondScope = services.CreateAsyncScope();
            var first = firstScope.ServiceProvider.GetRequiredService<IMarketSeriesRegistry>();
            var second = secondScope.ServiceProvider.GetRequiredService<IMarketSeriesRegistry>();
            var firstContext = firstScope.ServiceProvider.GetRequiredService<MarketSeriesDbContext>();
            Assert.Same(firstContext, firstScope.ServiceProvider.GetRequiredService<MarketSeriesDbContext>());
            Assert.NotSame(firstContext, secondScope.ServiceProvider.GetRequiredService<MarketSeriesDbContext>());
            Assert.NotSame(first, second);
            Assert.True(firstContext.Database.GetDbConnection().ConnectionString == source.ConnectionString, "EF Core must use the configured data source.");
            Assert.Empty(await first.ListAsync(default));

            var identity = new MarketSeriesIdentity("BTCUSDT");
            var before = await AuditClock(source);
            var pending = await first.RegisterAsync(identity, RegistryStart, default);
            Assert.False(pending.IsReady);
            Assert.False(pending.Enabled);
            Assert.Equal(new MarketSeriesOperations(), pending.Operations);
            Assert.Equal(0, pending.Revision);
            Assert.InRange(pending.CreatedAt, before, await AuditClock(source));
            Assert.Equal(pending.CreatedAt, pending.UpdatedAt);
            Assert.Equal(pending, await second.RegisterAsync(identity, RegistryStart, default));
            await Assert.ThrowsAsync<InvalidOperationException>(() => second.RegisterAsync(identity, RegistryStart.AddDays(1), default));
            await Assert.ThrowsAsync<InvalidOperationException>(() => first.UpdateAsync(pending with { Enabled = true }, default));
            Assert.Equal(pending, await first.UpdateAsync(pending, default));
            Assert.Empty(firstContext.ChangeTracker.Entries());

            var readiness = new MarketSeriesReadiness(RegistryStart.AddDays(2), RegistryStart.AddDays(1), 318, 65, "Known unavailable historical intervals.");
            var active = await first.UpdateAsync(pending with { Enabled = true, Readiness = readiness,
                Operations = new(Repair: false) }, default);
            Assert.True(active.IsReady);
            Assert.True(active.Enabled);
            Assert.False(active.Operations.Repair);
            Assert.Equal(readiness, active.Readiness);
            Assert.Equal(1, active.Revision);
            Assert.Equal(pending.CreatedAt, active.CreatedAt);
            Assert.True(active.UpdatedAt > pending.UpdatedAt);
            await Assert.ThrowsAsync<MarketSeriesConcurrencyException>(() => second.UpdateAsync(pending with { Operations = new(Status: false) }, default));
            Assert.Equal(active, await second.FindAsync(identity, default));
            Assert.Equal(active, await second.UpdateAsync(active, default));

            // Database-level administrative changes also advance the revision.
            await using (var edit = source.CreateCommand("UPDATE market_data_series SET enabled=false WHERE instrument='BTCUSDT'"))
                Assert.Equal(1, await edit.ExecuteNonQueryAsync());
            var disabled = Assert.IsType<MarketDataSeries>(await first.FindAsync(identity, default));
            Assert.False(disabled.Enabled);
            Assert.True(disabled.IsReady);
            Assert.Equal(2, disabled.Revision);
            await using (var spoof = source.CreateCommand("UPDATE market_data_series SET revision=999, created_at='2099-01-01Z', updated_at='2099-01-01Z'"))
                Assert.Equal(1, await spoof.ExecuteNonQueryAsync());
            Assert.Equal(disabled, await first.FindAsync(identity, default));
        });
    }

    [PostgresFact]
    public async Task ConcurrentSeriesRegistrationIsIdempotentAndDoesNotTrackCandles()
    {
        await WithBulkDatabase(async source =>
        {
            await using var services = RegistryServices(source);
            await using var one = services.CreateAsyncScope();
            await using var two = services.CreateAsyncScope();
            var first = one.ServiceProvider.GetRequiredService<IMarketSeriesRegistry>();
            var second = two.ServiceProvider.GetRequiredService<IMarketSeriesRegistry>();
            var btc = new MarketSeriesIdentity("BTCUSDT");
            await first.RegisterAsync(btc, RegistryStart, default);
            var eth = new MarketSeriesIdentity("ETHUSDT");
            var registered = await Task.WhenAll(first.RegisterAsync(eth, RegistryStart, default),
                second.RegisterAsync(eth, RegistryStart, default));
            Assert.Equal(registered[0], registered[1]);
            Assert.Equal(new[] { btc, eth }, (await first.ListAsync(default)).Select(row => row.Identity));
            Assert.Equal(2L, await Scalar(source, "SELECT count(*) FROM market_data_series"));
            Assert.Equal(1L, await Scalar(source, "SELECT count(*) FROM providers WHERE code='binance-spot'"));
            Assert.Equal(0L, await Scalar(source, "SELECT count(*) FROM market_series_maintenance"));
            var context = one.ServiceProvider.GetRequiredService<MarketSeriesDbContext>();
            Assert.Empty(context.ChangeTracker.Entries());
            Assert.Equal(new[] { "market_data_series", "market_series_maintenance", "providers" },
                context.Model.GetEntityTypes().Select(entity => entity.GetTableName()).Order());
            var maintenance = context.Model.GetEntityTypes().Single(entity => entity.GetTableName() == "market_series_maintenance");
            Assert.Equal(4, maintenance.FindPrimaryKey()!.Properties.Count);
            Assert.True(maintenance.FindProperty("AttemptId")!.IsConcurrencyToken);
        });
    }

    [PostgresFact]
    public async Task RegistrySchemaRejectsUnsupportedProvidersInvalidActivationAndInvalidMaintenanceOutcomes()
    {
        await WithBulkDatabase(async source =>
        {
            await using (var seed = source.CreateCommand("INSERT INTO providers(code) VALUES ('binance-spot'), ('coinbase-advanced')"))
                await seed.ExecuteNonQueryAsync();
            const string insert = "INSERT INTO market_data_series(provider_id,instrument,interval_seconds,requested_start) ";
            await AssertRegistrySqlError(source, insert + "SELECT id,'BTCUSDT',60,'2025-01-01Z' FROM providers WHERE code='coinbase-advanced'", PostgresErrorCodes.ForeignKeyViolation);
            await AssertRegistrySqlError(source, insert + "SELECT id,'BTCUSDT',300,'2025-01-01Z' FROM providers WHERE code='binance-spot'", PostgresErrorCodes.CheckViolation);
            await AssertRegistrySqlError(source, insert + "SELECT id,'BTC-USDT',60,'2025-01-01Z' FROM providers WHERE code='binance-spot'", PostgresErrorCodes.CheckViolation);
            await AssertRegistrySqlError(source, insert + "SELECT id,'BTCUSDT',60,'2025-01-01 00:00:01Z' FROM providers WHERE code='binance-spot'", PostgresErrorCodes.CheckViolation);
            var validInsert = insert + "SELECT id,'BTCUSDT',60,'2025-01-01Z' FROM providers WHERE code='binance-spot'";
            await using (var valid = source.CreateCommand(validInsert)) await valid.ExecuteNonQueryAsync();
            await AssertRegistrySqlError(source, validInsert, PostgresErrorCodes.UniqueViolation);
            await AssertRegistrySqlError(source, "UPDATE market_data_series SET enabled=true", PostgresErrorCodes.CheckViolation);
            await AssertRegistrySqlError(source, "UPDATE market_data_series SET onboarding_state='Ready'", PostgresErrorCodes.CheckViolation);
            await AssertRegistrySqlError(source, "UPDATE providers SET code='renamed' WHERE code='binance-spot'", PostgresErrorCodes.ForeignKeyViolation);
            await AssertRegistrySqlError(source, """
                UPDATE market_data_series SET onboarding_state='Ready', enabled=true,
                    onboarding_verified_at='2025-01-03Z', onboarding_verified_until='2025-01-02Z',
                    onboarding_missing_intervals=1, onboarding_unresolved_anomaly_intervals=0
                """, PostgresErrorCodes.CheckViolation);
            await using (var ready = source.CreateCommand("""
                UPDATE market_data_series SET onboarding_state='Ready', enabled=true,
                    onboarding_verified_at='2025-01-03Z', onboarding_verified_until='2025-01-02Z',
                    onboarding_missing_intervals=1, onboarding_unresolved_anomaly_intervals=0, onboarding_note='Known gap'
                """)) await ready.ExecuteNonQueryAsync();
            await AssertRegistrySqlError(source, "UPDATE market_data_series SET requested_start='2025-01-01 01:00Z'", PostgresErrorCodes.CheckViolation);
            const string maintenance = """
                INSERT INTO market_series_maintenance(provider_id,instrument,interval_seconds,operation,attempt_id,started_at,outcome)
                SELECT provider_id,instrument,interval_seconds,'Sync','11111111-1111-1111-1111-111111111111','2025-01-03Z','Running' FROM market_data_series
                """;
            await using (var running = source.CreateCommand(maintenance)) await running.ExecuteNonQueryAsync();
            await AssertRegistrySqlError(source, "UPDATE market_series_maintenance SET outcome='Succeeded'", PostgresErrorCodes.CheckViolation);
            await AssertRegistrySqlError(source, "UPDATE market_series_maintenance SET operation='Unsupported'", PostgresErrorCodes.CheckViolation);
            await using (var finish = source.CreateCommand("""
                UPDATE market_series_maintenance SET outcome='NoWork', finished_at='2025-01-03 00:01Z',
                   last_successful_at='2025-01-03 00:01Z', child_exit_code=2, result_summary='{"pages":0}'
                """)) await finish.ExecuteNonQueryAsync();
            Assert.Equal(1L, await Scalar(source, "SELECT count(*) FROM market_series_maintenance WHERE outcome='NoWork'"));
        });
    }

    [PostgresFact]
    public async Task V13UpgradeRetainsExistingMarketDataAndDoesNotRegisterSeriesAutomatically()
    {
        var schema = "test_" + Guid.NewGuid().ToString("N");
        var connectionString = Environment.GetEnvironmentVariable("CANDLE_FORGE_TEST_DATABASE")!;
        await using var admin = NpgsqlDataSource.Create(connectionString);
        try
        {
            await MigrateAsync(schema, "12");
            await using var source = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = schema }.ConnectionString);
            var market = new ImportRequest("BTCUSDT", 60, RegistryStart, RegistryStart.AddMinutes(1), MarketProviders.BinanceSpot);
            await new PostgresCandleStore(source).SavePageAsync(market, Guid.NewGuid(), market.Start, market.End,
                [new(market.Start, 10, 10, 10, 10, 1)], 0, default);
            await using (var seed = source.CreateCommand("""
                INSERT INTO sync_progress(provider_id,instrument,interval_seconds,start_time,cursor_time,revision,updated_at)
                SELECT id,'BTCUSDT',60,'2025-01-01Z','2025-01-01 00:01Z',7,clock_timestamp() FROM providers WHERE code='binance-spot';
                INSERT INTO market_coverage(provider_id,instrument,interval_seconds,listed_at,documented_until,evidence)
                SELECT id,'BTCUSDT',60,'2025-01-01Z','2025-01-01 00:01Z','Fixture' FROM providers WHERE code='binance-spot';
                """)) await seed.ExecuteNonQueryAsync();
            var snapshotSql = """
                SELECT jsonb_build_object('candles',(SELECT jsonb_agg(to_jsonb(c)) FROM candles c),
                    'runs',(SELECT jsonb_agg(to_jsonb(r)) FROM import_runs r),
                    'cursor',(SELECT jsonb_agg(to_jsonb(s)) FROM sync_progress s),
                    'coverage',(SELECT jsonb_agg(to_jsonb(m)) FROM market_coverage m),
                    'coverage_audit',(SELECT jsonb_agg(to_jsonb(a) ORDER BY a.id) FROM market_coverage_changes a))::text
                """;
            var before = await Scalar(source, snapshotSql);
            await MigrateAsync(schema);
            await MigrateAsync(schema);
            Assert.Equal(before, await Scalar(source, snapshotSql));
            Assert.Equal(0L, await Scalar(source, "SELECT count(*) FROM market_data_series"));
            Assert.Equal(0L, await Scalar(source, "SELECT count(*) FROM market_series_maintenance"));
            await using var services = RegistryServices(source);
            await using var scope = services.CreateAsyncScope();
            var registry = scope.ServiceProvider.GetRequiredService<IMarketSeriesRegistry>();
            var registered = await registry.RegisterAsync(new("BTCUSDT"), RegistryStart, default);
            Assert.False(registered.Enabled);
            Assert.Equal(before, await Scalar(source, snapshotSql));
        }
        finally
        {
            await using var drop = admin.CreateCommand($"DROP SCHEMA IF EXISTS {schema} CASCADE");
            await drop.ExecuteNonQueryAsync();
        }
    }

    private static ServiceProvider RegistryServices(NpgsqlDataSource source) => new ServiceCollection()
        .AddSingleton(source).AddMarketSeriesPersistence().BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

    private static async Task AssertRegistrySqlError(NpgsqlDataSource source, string sql, string expectedState)
    {
        await using var command = source.CreateCommand(sql);
        var exception = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
        Assert.Equal(expectedState, exception.SqlState);
    }
}
