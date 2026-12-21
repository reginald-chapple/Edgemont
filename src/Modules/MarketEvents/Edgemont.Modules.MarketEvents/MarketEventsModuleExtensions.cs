using Edgemont.Modules.MarketEvents.Application;
using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.Modules.MarketEvents.Domain;
using Edgemont.Modules.MarketEvents.Gateways;
using Edgemont.SharedKernel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Edgemont.Modules.MarketEvents;

/// <summary>
/// Dependency injection registration entry point for the Scoped Market Event Ingestion,
/// Venue Sync &amp; Archetype Matching module.
/// </summary>
public static class MarketEventsModuleExtensions
{
    /// <summary>
    /// Registers <see cref="IMarketEventsModule"/>, its persistence adapter, microstructure analyzer,
    /// and configured venue gateways with the Host Composition Root.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="postgresConnectionString">Optional PostgreSQL 19 connection string.</param>
    /// <param name="enableLiveVenues">
    /// When <c>true</c>, registers SSRF-hardened <see cref="KalshiVenueGateway"/> and <see cref="PolymarketVenueGateway"/>.
    /// When <c>false</c> (default for local/offline mode), registers deterministic <see cref="FakeVenueGateway"/> instances.
    /// </param>
    /// <returns>The updated <see cref="IServiceCollection"/>.</returns>
    public static IServiceCollection AddMarketEventsModule(
        this IServiceCollection services,
        string? postgresConnectionString = null,
        bool enableLiveVenues = false)
    {
        ArgumentNullException.ThrowIfNull(services);

        if (!string.IsNullOrWhiteSpace(postgresConnectionString))
        {
            services.TryAddSingleton(_ => NpgsqlDataSource.Create(postgresConnectionString));
            services.AddSingleton<Persistence.IMarketEventRepository, Persistence.PostgresMarketEventRepository>();
        }
        else
        {
            services.AddSingleton<Persistence.IMarketEventRepository, Persistence.InMemoryMarketEventRepository>();
        }

        services.AddSingleton<MicrostructureAnalyzer>();

        if (enableLiveVenues)
        {
            services.TryAddSingleton<VenueHttpClientHolder>();
            services.AddSingleton<IVenueGateway>(sp =>
                new KalshiVenueGateway(sp.GetRequiredService<VenueHttpClientHolder>().Client, sp.GetRequiredService<IClock>()));
            services.AddSingleton<IVenueGateway>(sp =>
                new PolymarketVenueGateway(sp.GetRequiredService<VenueHttpClientHolder>().Client, sp.GetRequiredService<IClock>()));
        }
        else
        {
            services.AddSingleton<IVenueGateway>(sp =>
                new FakeVenueGateway(MarketVenue.Kalshi, sp.GetRequiredService<IClock>()));
            services.AddSingleton<IVenueGateway>(sp =>
                new FakeVenueGateway(MarketVenue.Polymarket, sp.GetRequiredService<IClock>()));
        }

        services.AddSingleton<IMarketEventsModule, MarketEventsModuleService>();
        return services;
    }

    private sealed class VenueHttpClientHolder : IDisposable
    {
        public HttpClient Client { get; } = VenueHttpHardening.CreateHardenedHttpClient();

        public void Dispose() => Client.Dispose();
    }
}
