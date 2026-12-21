using Edgemont.Modules.Strategies.Application;
using Edgemont.Modules.Strategies.Contracts;
using Edgemont.Modules.Strategies.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Edgemont.Modules.Strategies;

/// <summary>
/// Dependency injection registration entry point for the Multi-Category Strategy Hub module.
/// </summary>
public static class StrategiesModuleExtensions
{
    /// <summary>
    /// Registers <see cref="IStrategiesModule"/> and its persistence adapter with the Host Composition Root.
    /// Uses <see cref="PostgresStrategyRepository"/> when <paramref name="postgresConnectionString"/> is configured,
    /// otherwise defaults to <see cref="InMemoryStrategyRepository"/>.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="postgresConnectionString">Optional PostgreSQL 19 connection string.</param>
    /// <returns>The updated <see cref="IServiceCollection"/>.</returns>
    public static IServiceCollection AddStrategiesModule(
        this IServiceCollection services,
        string? postgresConnectionString = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        if (!string.IsNullOrWhiteSpace(postgresConnectionString))
        {
            services.TryAddSingleton(_ => NpgsqlDataSource.Create(postgresConnectionString));
            services.AddSingleton<IStrategyRepository, PostgresStrategyRepository>();
        }
        else
        {
            services.AddSingleton<IStrategyRepository, InMemoryStrategyRepository>();
        }

        services.AddSingleton<IStrategiesModule, StrategiesModuleService>();
        return services;
    }
}
