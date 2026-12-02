using AetheriumForge.Core.Gpu;
using AetheriumForge.Core.Imaging;
using AetheriumForge.Core.Pipeline;
using AetheriumForge.Core.Rules;
using Microsoft.Extensions.Logging;

namespace AetheriumForge.App.Services;

/// <summary>
/// The real <see cref="IForgeRunBackend"/>: the model catalog, texconv lookup, the GPU profile store, and the per-run services wired like the
/// CLI's composition root (ArchiveTextureSource, Texconv with the process tracker, one UpscalerFactory per device and tile, TextureProcessor,
/// a seeded EtaEstimator and ForgePipeline).
/// </summary>
/// <param name="profiles">The GPU profile store.</param>
/// <param name="processes">Tracks texconv processes so the app can kill them on shutdown.</param>
/// <param name="loggerFactory">Logger factory.</param>
/// <param name="settings">The app settings (models folder, texconv); <see langword="null"/> uses the defaults.</param>
/// <param name="modelsFolder">The models folder when <paramref name="settings"/> is <see langword="null"/>; defaults to <see cref="ModelCatalog.DefaultModelsFolder"/>.</param>
internal sealed partial class ForgeRunBackend(GpuProfileStore profiles, ChildProcessTracker processes, ILoggerFactory loggerFactory, IForgeSettingsService? settings = null, string? modelsFolder = null) : IForgeRunBackend
{
    private readonly ILogger _logger = loggerFactory.CreateLogger<ForgeRunBackend>();
    private readonly Lock _saveGate = new();
    private Task _saves = Task.CompletedTask;

    /// <summary>Gets the chain of pending GPU-profile saves; it completes when every queued save has finished (tests and shutdown).</summary>
    internal Task PendingSaves
    {
        get
        {
            lock (_saveGate)
            {
                return _saves;
            }
        }
    }

    private readonly string _fixedModelsFolder = Path.GetFullPath(modelsFolder ?? ModelCatalog.DefaultModelsFolder);

    /// <inheritdoc />
    public string ModelsFolder => settings?.ModelsFolder ?? _fixedModelsFolder;

    /// <inheritdoc />
    public IReadOnlyList<ModelInfo> DiscoverModels() => ModelCatalog.Discover(ModelsFolder, loggerFactory.CreateLogger(nameof(ModelCatalog)));

    /// <inheritdoc />
    public string FindTexconv()
    {
        if (settings is null)
        {
            return ForgeRunPlanning.FindTexconv(AppContext.BaseDirectory, File.Exists);
        }

        return settings.FindTexconv(out var problem) ?? throw new FileNotFoundException(problem, ForgeRunPlanning.TexconvFileName);
    }

    /// <inheritdoc />
    public Task<GpuProfile?> FindProfileAsync(GpuAdapterInfo adapter, string family, CancellationToken cancellationToken) =>
        profiles.FindAsync(adapter, family, cancellationToken);

    /// <inheritdoc />
    public IForgeRunResources CreateRun(ForgeRunPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var resources = new Resources();
        try
        {
            var source = new ArchiveTextureSource(plan.Project.DataFolder);
            resources.Add(source);
            var codec = new Texconv(
                new TexconvOptions { ExecutablePath = plan.TexconvPath, GpuAdapter = plan.TexconvDevice, ProcessTracker = processes },
                loggerFactory.CreateLogger<Texconv>());

            // One factory per (device, tile): GPU sessions are created lazily on first use and released when the run ends.
            var factories = new Dictionary<(int Device, int Tile), UpscalerFactory>();
            UpscalerFactory FactoryFor(int device, int tile)
            {
                if (!factories.TryGetValue((device, tile), out var factory))
                {
                    factory = new UpscalerFactory(plan.InstalledModels, new OnnxRunnerOptions { DeviceId = device }, new TilingOptions { TileSize = tile, Overlap = plan.TileOverlap }, loggerFactory);
                    factory.TileSizeReduced += (_, reduction) => PersistReducedTile(plan, reduction);
                    factories.Add((device, tile), factory);
                    resources.Add(factory);
                }

                return factory;
            }

            var lookup = new Dictionary<string, (UpscalerFactory Factory, string Variant)>(StringComparer.OrdinalIgnoreCase);
            foreach (var model in plan.Models.Values)
            {
                lookup[model.Model] = (FactoryFor(model.DeviceId, model.TileSize), model.Variant);
            }

            var fallback = FactoryFor(plan.DefaultDeviceId, ForgeRunPlanning.DefaultTileSize);
            var processor = new TextureProcessor(
                source,
                codec,
                model => lookup.TryGetValue(model, out var entry) ? entry.Factory.Get(entry.Variant) : fallback.Get(model),
                plan.Options.OutputRoot,
                plan.Options.WorkRoot,
                loggerFactory.CreateLogger<TextureProcessor>());

            var eta = new EtaEstimator();
            foreach (var model in plan.Models.Values)
            {
                if (model.SecondsPerMegapixel is { } seed && seed > 0)
                {
                    eta.Seed(model.Model, seed);
                }
            }

            var rules = plan.Project.Rules;
            resources.Pipeline = new ForgePipeline(plan.Store, processor, eta, plan.Options, loggerFactory.CreateLogger<ForgePipeline>())
            {
                NormalStrengthForGroup = group => NormalStrengthFor(rules, group),
            };
            return resources;
        }
        catch
        {
            resources.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Returns the profiles to update after a GPU hang halved <paramref name="reduction"/>'s tile (IMPLEMENTATION_GUIDE §9a): the profile of
    /// every planned model that runs that variant, with the smaller tile, its throughput scaled to the new tile and
    /// <see cref="GpuProfile.ReducedAfterHang"/> set. A profile already at or below the new tile is left alone.
    /// </summary>
    /// <param name="plan">The run plan.</param>
    /// <param name="reduction">The tile change.</param>
    /// <returns>The updated profiles, one per model family.</returns>
    internal static IReadOnlyList<GpuProfile> ReducedProfiles(ForgeRunPlan plan, TileSizeReduction reduction) =>
        [.. plan.Models.Values
            .Where(model => model.Profile is { } profile
                && string.Equals(model.Variant, reduction.ModelName, StringComparison.OrdinalIgnoreCase)
                && string.Equals(GpuProfiler.GetModelFamily(model.Variant), profile.Model, StringComparison.OrdinalIgnoreCase)
                && profile.TileSize > reduction.NewTileSize)
            .Select(model => model.Profile!)
            .DistinctBy(profile => profile.Model, StringComparer.OrdinalIgnoreCase)
            .Select(profile => profile with
            {
                TileSize = reduction.NewTileSize,
                SecondsPerTile = profile.SecondsPerTile is { } seconds ? seconds * Math.Pow((double)reduction.NewTileSize / profile.TileSize, 2) : null,
                ReducedAfterHang = true,
            })];

    /// <summary>Gets the normal strength of a rule group by name; 1.0 when the group no longer exists.</summary>
    /// <param name="rules">The project's rules.</param>
    /// <param name="group">The group name stored on the job.</param>
    /// <returns>The strength.</returns>
    internal static double NormalStrengthFor(ForgeRules rules, string group) =>
        rules.Groups.FirstOrDefault(g => string.Equals(g.Name, group, StringComparison.OrdinalIgnoreCase))?.NormalStrength ?? 1.0;

    private void PersistReducedTile(ForgeRunPlan plan, TileSizeReduction reduction)
    {
        foreach (var profile in ReducedProfiles(plan, reduction))
        {
            LogTileReducedAfterHang(_logger, reduction.Error, profile.AdapterName, profile.DirectMLDeviceId, reduction.ModelName, reduction.OldTileSize, reduction.NewTileSize);
            EnqueueSave(profile);
        }
    }

    /// <summary>
    /// Queues a profile save behind the earlier ones, so saves from the upscaling thread never run concurrently and never block it; a
    /// failed save is logged and the chain continues.
    /// </summary>
    internal void EnqueueSave(GpuProfile profile)
    {
        lock (_saveGate)
        {
            _saves = _saves.ContinueWith(_ => SaveAsync(profile), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
        }
    }

    private async Task SaveAsync(GpuProfile profile)
    {
        try
        {
            await profiles.SaveAsync(profile, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Any failure (I/O, a held mutex, a disposed store at shutdown) only loses the smaller tile; the next hang saves it again.
            LogProfileSaveFailed(_logger, exception, profile.Model, profile.AdapterName);
        }
    }

    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Warning,
        Message = "GPU hang on {Adapter} (device {DeviceId}) with {Model}: tile {OldTile} → {NewTile}, saved to the GPU profile")]
    private static partial void LogTileReducedAfterHang(ILogger logger, Exception exception, string adapter, int deviceId, string model, int oldTile, int newTile);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Could not save the reduced tile of {Model} on {Adapter} to the GPU profile")]
    private static partial void LogProfileSaveFailed(ILogger logger, Exception exception, string model, string adapter);

    private sealed class Resources : IForgeRunResources
    {
        private readonly List<IDisposable> _owned = [];

        public IForgePipeline Pipeline { get; set; } = null!;

        public void Add(IDisposable disposable) => _owned.Add(disposable);

        public void Dispose()
        {
            for (var i = _owned.Count - 1; i >= 0; i--)
            {
                _owned[i].Dispose();
            }

            _owned.Clear();
        }
    }
}
