using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace AetheriumForge.Core.Packaging;

/// <summary>
/// Registers the package builder (IMPLEMENTATION_GUIDE §13).
/// </summary>
public static class PackagingServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IPackageBuilder"/> as a singleton <see cref="PackageBuilder"/>. The builder resolves
    /// <see cref="IBsaArchiveWriter"/> and <see cref="IPluginWriter"/> when it is first requested; those writers are registered separately.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection AddPackageBuilder(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<IPackageBuilder>(sp => new PackageBuilder(
            sp.GetRequiredService<IBsaArchiveWriter>(),
            sp.GetRequiredService<IPluginWriter>(),
            sp.GetService<TimeProvider>(),
            freeSpace: null,
            sp.GetService<ILogger<PackageBuilder>>()));
        return services;
    }
}
