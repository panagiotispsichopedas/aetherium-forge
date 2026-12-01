using AetheriumForge.App.Services;
using AetheriumForge.Core.Gpu;
using AetheriumForge.Core.Imaging;

namespace AetheriumForge.App.Pages.Forge;

/// <summary>
/// The real <see cref="IPreflightProbe"/>: the same model catalog, texconv lookup, adapter choice and GPU profile store the forge runner uses,
/// and <see cref="DriveInfo"/> for free space. With an <see cref="IForgeSettingsService"/> it checks the configured models folder, texconv and
/// preferred adapter (Models &amp; GPU → Settings), exactly as the next run will use them.
/// </summary>
/// <param name="adapters">The GPU adapters.</param>
/// <param name="profiles">The GPU profile store.</param>
/// <param name="settings">The app settings, or <see langword="null"/> for the defaults.</param>
/// <param name="modelsFolder">The models folder when <paramref name="settings"/> is <see langword="null"/>; defaults to <see cref="ModelCatalog.DefaultModelsFolder"/>.</param>
public sealed class PreflightProbe(IGpuAdapterProvider adapters, GpuProfileStore profiles, IForgeSettingsService? settings = null, string? modelsFolder = null) : IPreflightProbe
{
    private readonly string _fixedModelsFolder = Path.GetFullPath(modelsFolder ?? ModelCatalog.DefaultModelsFolder);

    /// <summary>Gets the models folder the checks read.</summary>
    public string ModelsFolder => settings?.ModelsFolder ?? _fixedModelsFolder;

    /// <inheritdoc />
    public IReadOnlyList<ModelInfo> DiscoverModels() => ModelCatalog.Discover(ModelsFolder);

    /// <inheritdoc />
    public string? FindTexconv(out string? problem)
    {
        if (settings is not null)
        {
            return settings.FindTexconv(out problem);
        }

        try
        {
            problem = null;
            return ForgeRunPlanning.FindTexconv(AppContext.BaseDirectory, File.Exists);
        }
        catch (FileNotFoundException ex)
        {
            problem = ex.Message;
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<GpuCalibrationStatus> GetCalibrationAsync(IReadOnlyCollection<string> families, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(families);

        var list = adapters.GetAdapters();
        var profiler = new GpuProfiler(adapters);
        var adapter = settings?.SelectAdapter(list) ?? profiler.SelectAdapter(list);
        if (adapter is null)
        {
            return new GpuCalibrationStatus(null, [.. families]);
        }

        var missing = new List<string>();
        var concerns = new List<GpuProfileConcern>();
        foreach (var family in families)
        {
            if (await profiles.FindAsync(adapter, family, cancellationToken).ConfigureAwait(false) is not { } profile)
            {
                missing.Add(family);
            }
            else if (GpuProfileQuality.Concern(profile, adapter.DedicatedVideoMemory) is { } reason)
            {
                concerns.Add(new GpuProfileConcern(family, reason));
            }
        }

        return new GpuCalibrationStatus(adapter.Name, missing, concerns);
    }

    /// <inheritdoc />
    public long? GetAvailableFreeSpace(string folder)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(folder));
            return string.IsNullOrEmpty(root) ? null : new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
