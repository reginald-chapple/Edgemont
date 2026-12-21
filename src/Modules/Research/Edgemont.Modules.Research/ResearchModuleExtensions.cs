using Edgemont.Modules.Research.Application;
using Edgemont.Modules.Research.Contracts;
using Edgemont.Modules.Research.Gateways;
using Edgemont.Modules.Research.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Edgemont.Modules.Research;

/// <summary>
/// Dependency injection registration entry point for the Grounded Playbook Research module.
/// </summary>
public static class ResearchModuleExtensions
{
    /// <summary>
    /// Registers <see cref="IResearchModule"/>, hardened search and public-data gateways,
    /// and its persistence adapter with the Host Composition Root.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="postgresConnectionString">Optional PostgreSQL 19 connection string.</param>
    /// <param name="searxngBaseUrl">Optional configured local search endpoint URL (strictly validated; disabled when null/empty).</param>
    /// <returns>The updated <see cref="IServiceCollection"/>.</returns>
    public static IServiceCollection AddResearchModule(
        this IServiceCollection services,
        string? postgresConnectionString = null,
        string? searxngBaseUrl = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        if (!string.IsNullOrWhiteSpace(postgresConnectionString))
        {
            services.TryAddSingleton(_ => NpgsqlDataSource.Create(postgresConnectionString));
            services.AddSingleton<IResearchRepository, PostgresResearchRepository>();
        }
        else
        {
            services.AddSingleton<IResearchRepository, InMemoryResearchRepository>();
        }

        services.AddSingleton<ISearchGateway>(_ =>
        {
            SocketsHttpHandler handler = new()
            {
                AllowAutoRedirect = false,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            };
            HttpClient client = new(handler, disposeHandler: true)
            {
                Timeout = TimeSpan.FromSeconds(5),
            };
            return new SearxngSearchGateway(client, searxngBaseUrl);
        });

        services.AddSingleton<ILiveFeedGateway, StructuredPublicDataGateway>();
        services.AddSingleton<IResearchModule, ResearchModuleService>();
        return services;
    }
}
