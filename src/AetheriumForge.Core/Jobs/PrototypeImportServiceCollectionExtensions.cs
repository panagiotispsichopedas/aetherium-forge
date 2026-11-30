using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace AetheriumForge.Core.Jobs;

/// <summary>
/// Registers the prototype importer (IMPLEMENTATION_GUIDE §12, "Import").
/// </summary>
public static class PrototypeImportServiceCollectionExtensions
{
    /// <summary>Registers <see cref="IPrototypeImporter"/> as a singleton <see cref="PrototypeImporter"/>.</summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection AddPrototypeImporter(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<IPrototypeImporter>(sp => new PrototypeImporter(
            sp.GetService<TimeProvider>(),
            sp.GetService<ILogger<PrototypeImporter>>()));
        return services;
    }
}
