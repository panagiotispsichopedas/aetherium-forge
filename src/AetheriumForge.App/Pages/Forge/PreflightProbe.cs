using AetheriumForge.App.Services;
using AetheriumForge.Core.Gpu;
using AetheriumForge.Core.Imaging;

namespace AetheriumForge.App.Pages.Forge;

/// <summary>
/// The real <see cref="IPreflightProbe"/>: the same model catalog, texconv lookup, adapter choice and GPU profile store the forge runner uses,
/// and <see cref="DriveInfo"/> for free space.
/// </summary>
/// <param name="adapters">The GPU adapters.</param>
/// <param name="profiles">The GPU profile store.</param>
/// <param name="modelsFolder">The models folder; defaults to <see cref="ModelCatalog.DefaultModelsFolder"/>.</param>
public sealed class PreflightProbe(IGpuAdapterProvider adapters, GpuProfileStore profiles, string? modelsFolder = null) : IPreflightProbe
{
    private readonly string _modelsFolder = Path.GetFullPath(modelsFolder ?? ModelCatalog.DefaultModelsFolder);

    /// <inheritdoc />
    public IReadOnlyList<ModelInfo> DiscoverModels() => ModelCatalog.Discover(_modelsFolder);

    /// <inheritdoc />
    public string? FindTexconv(out string? problem)
    {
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

        var adapter = new GpuProfiler(adapters).SelectAdapter();
        if (adapter is null)
        {
            return new GpuCalibrationStatus(null, [.. families]);
        }

        var missing = new List<string>();
        foreach (var family in families)
        {
            if (await profiles.FindAsync(adapter, family, cancellationToken).ConfigureAwait(false) is null)
            {
                missing.Add(family);
            }
        }

        return new GpuCalibrationStatus(adapter.Name, missing);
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
