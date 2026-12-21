using Edgemont.Modules.Ledger.Application;
using Edgemont.Modules.Ledger.Contracts;
using Edgemont.Modules.Ledger.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Edgemont.Modules.Ledger;

/// <summary>
/// Dependency injection registration entry point for the Double-Entry Trading Ledger module.
/// </summary>
public static class LedgerModuleExtensions
{
    /// <summary>
    /// Registers <see cref="ILedgerModule"/> and its persistence adapter with the Host Composition Root.
    /// When <paramref name="postgresConnectionString"/> is provided, registers <see cref="PostgresLedgerRepository"/>
    /// backed by a pooled <see cref="NpgsqlDataSource"/>; otherwise registers <see cref="InMemoryLedgerRepository"/>
    /// for zero-config local runs and deterministic HTTP tests.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="postgresConnectionString">Optional PostgreSQL 19 connection string.</param>
    /// <returns>The updated <see cref="IServiceCollection"/>.</returns>
    public static IServiceCollection AddLedgerModule(
        this IServiceCollection services,
        string? postgresConnectionString = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        if (!string.IsNullOrWhiteSpace(postgresConnectionString))
        {
            services.AddSingleton(_ => NpgsqlDataSource.Create(postgresConnectionString));
            services.AddSingleton<ILedgerRepository, PostgresLedgerRepository>();
        }
        else
        {
            services.AddSingleton<ILedgerRepository, InMemoryLedgerRepository>();
        }

        services.AddSingleton<ILedgerModule, LedgerModuleService>();
        return services;
    }
}
