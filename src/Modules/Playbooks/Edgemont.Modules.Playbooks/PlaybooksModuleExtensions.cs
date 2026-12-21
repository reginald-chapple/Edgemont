using Edgemont.Modules.Playbooks.Application;
using Edgemont.Modules.Playbooks.Contracts;
using Edgemont.Modules.Playbooks.Domain;
using Edgemont.Modules.Playbooks.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Edgemont.Modules.Playbooks;

/// <summary>
/// Dependency injection registration entry point for the Guided Event Playbooks module.
/// </summary>
public static class PlaybooksModuleExtensions
{
    /// <summary>
    /// Registers <see cref="IPlaybooksModule"/>, <see cref="PlaybookCalculationEngine"/>,
    /// <see cref="EnvelopeOptionSizer"/>, and its persistence adapter with the Host Composition Root.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="postgresConnectionString">Optional PostgreSQL 19 connection string.</param>
    /// <returns>The updated <see cref="IServiceCollection"/>.</returns>
    public static IServiceCollection AddPlaybooksModule(
        this IServiceCollection services,
        string? postgresConnectionString = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        if (!string.IsNullOrWhiteSpace(postgresConnectionString))
        {
            services.TryAddSingleton(_ => NpgsqlDataSource.Create(postgresConnectionString));
            services.AddSingleton<IPlaybookForecastRepository, PostgresPlaybookForecastRepository>();
        }
        else
        {
            services.AddSingleton<IPlaybookForecastRepository, InMemoryPlaybookForecastRepository>();
        }

        services.AddSingleton<PlaybookCalculationEngine>();
        services.AddSingleton<EnvelopeOptionSizer>();
        services.AddSingleton<IPlaybooksModule, PlaybooksModuleService>();
        return services;
    }
}
