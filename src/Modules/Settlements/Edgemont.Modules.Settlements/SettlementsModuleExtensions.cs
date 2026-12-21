using Edgemont.Modules.Settlements.Application;
using Edgemont.Modules.Settlements.Contracts;
using Edgemont.Modules.Settlements.Domain;
using Edgemont.Modules.Settlements.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Edgemont.Modules.Settlements;

/// <summary>
/// Dependency injection registration entry point for the Early Sales, Event-Deadline Settlements,
/// and Forecast Track Record module.
/// </summary>
public static class SettlementsModuleExtensions
{
    /// <summary>
    /// Registers <see cref="ISettlementsModule"/>, <see cref="ForecastAccuracyScorer"/>,
    /// and its persistence adapter with the Host Composition Root.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="postgresConnectionString">Optional PostgreSQL 19 connection string.</param>
    /// <returns>The updated <see cref="IServiceCollection"/>.</returns>
    public static IServiceCollection AddSettlementsModule(
        this IServiceCollection services,
        string? postgresConnectionString = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        if (!string.IsNullOrWhiteSpace(postgresConnectionString))
        {
            services.TryAddSingleton(_ => NpgsqlDataSource.Create(postgresConnectionString));
            services.AddSingleton<ISettlementRepository, PostgresSettlementRepository>();
        }
        else
        {
            services.AddSingleton<ISettlementRepository, InMemorySettlementRepository>();
        }

        services.AddSingleton<ForecastAccuracyScorer>();
        services.AddSingleton<ISettlementsModule, SettlementsModuleService>();
        return services;
    }
}
