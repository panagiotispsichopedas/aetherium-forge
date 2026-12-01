using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace AetheriumForge.Core.Meshes;

/// <summary>
/// Opens the texture-to-mesh index of a project (the index is per project, so it is created on demand rather than registered).
/// </summary>
/// <param name="loggerFactory">Creates the index logger; <see langword="null"/> disables logging.</param>
public sealed class TextureMeshIndexFactory(ILoggerFactory? loggerFactory = null)
{
    /// <summary>Opens the index stored in a project's <c>forge.db</c>.</summary>
    /// <param name="databasePath">The project's <c>forge.db</c>.</param>
    /// <param name="dataFolder">The game's <c>Data</c> folder.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The index; dispose it when done.</returns>
    public Task<TextureMeshIndex> OpenAsync(string databasePath, string dataFolder, CancellationToken cancellationToken = default) =>
        TextureMeshIndex.OpenAsync(databasePath, dataFolder, loggerFactory?.CreateLogger<TextureMeshIndex>(), cancellationToken);
}

/// <summary>
/// Registers the M9 mesh preview services.
/// </summary>
public static class MeshPreviewServiceCollectionExtensions
{
    /// <summary>Registers <see cref="INifReader"/> as a singleton <see cref="NifReader"/> and a singleton <see cref="TextureMeshIndexFactory"/>.</summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection AddMeshPreview(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<INifReader, NifReader>();
        services.TryAddSingleton(sp => new TextureMeshIndexFactory(sp.GetService<ILoggerFactory>()));
        return services;
    }
}
