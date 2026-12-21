using Edgemont.Modules.Ledger.Application;
using Edgemont.Modules.Ledger.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Edgemont.Modules.Ledger;

/// <summary>
/// Dependency injection registration entry point for the Double-Entry Trading Ledger module.
/// </summary>
public static class LedgerModuleExtensions
{
    /// <summary>
    /// Registers <see cref="ILedgerModule"/> and its MVC controllers with the Host Composition Root.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <returns>The updated <see cref="IServiceCollection"/>.</returns>
    public static IServiceCollection AddLedgerModule(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<ILedgerModule, LedgerModuleService>();
        return services;
    }
}
