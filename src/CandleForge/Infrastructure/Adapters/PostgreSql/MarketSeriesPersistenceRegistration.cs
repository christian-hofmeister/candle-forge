using CandleForge.Application.Ports;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace CandleForge.Infrastructure.Adapters.PostgreSql;


/// <summary>
/// Provides extension methods for registering market series persistence services with the dependency injection container.
/// </summary>
public static class MarketSeriesPersistenceRegistration
{

    /// <summary>
    /// Registers the market series persistence services with the dependency injection container.
    /// </summary>
    /// <param name="services">The service collection to add the services to.</param>
    /// <returns>The updated service collection.</returns>
    public static IServiceCollection AddMarketSeriesPersistence(this IServiceCollection services)
    {
        services.AddDbContext<MarketSeriesDbContext>((provider, options) =>
            options.UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>()));
        services.AddScoped<PostgresMarketSeriesRegistry>();
        services.AddScoped<IMarketSeriesRegistry>(provider => provider.GetRequiredService<PostgresMarketSeriesRegistry>());
        services.AddScoped<IMarketSeriesOnboardingStore>(provider => provider.GetRequiredService<PostgresMarketSeriesRegistry>());
        return services;
    }
}
