using Edgemont.Modules.Planning.Application;
using Edgemont.Modules.Planning.Contracts;
using Edgemont.Modules.Planning.Domain;
using Edgemont.Modules.Planning.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Edgemont.Modules.Planning;

/// <summary>
/// Dependency injection registration entry point for the Macro Strategy Goal Planner module.
/// </summary>
public static class PlanningModuleExtensions
{
    /// <summary>
    /// Registers <see cref="IPlanningModule"/>, <see cref="GoalPlanSolverBridge"/>, and its persistence adapter
    /// with the Host Composition Root.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="postgresConnectionString">Optional PostgreSQL 19 connection string.</param>
    /// <returns>The updated <see cref="IServiceCollection"/>.</returns>
    public static IServiceCollection AddPlanningModule(
        this IServiceCollection services,
        string? postgresConnectionString = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        if (!string.IsNullOrWhiteSpace(postgresConnectionString))
        {
            services.TryAddSingleton(_ => NpgsqlDataSource.Create(postgresConnectionString));
            services.AddSingleton<IPlanRepository, PostgresPlanRepository>();
        }
        else
        {
            services.AddSingleton<IPlanRepository, InMemoryPlanRepository>();
        }

        services.AddSingleton<GoalPlanSolverBridge>();
        services.AddSingleton<IPlanningModule, PlanningModuleService>();
        return services;
    }
}
