using AetheriumForge.App.Services;
using AetheriumForge.Core.Imaging;
using AetheriumForge.Core.Pipeline;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AetheriumForge.App.Pages.Compare;

/// <summary>
/// The production <see cref="IPreviewBackend"/>: the open project's archives (<see cref="ArchiveTextureSource"/>), texconv next to the
/// executable (<c>tools\texconv.exe</c>) and the installed models through one lazily created <see cref="UpscalerFactory"/>.
/// </summary>
public sealed class ProjectPreviewBackend : IPreviewBackend, IDisposable
{
    private readonly IProjectSession? _session;
    private readonly ILoggerFactory _loggerFactory;
    private readonly string _fixedModelsFolder;
    private readonly IForgeSettingsService? _settings;
    private readonly Core.Gpu.IGpuAdapterProvider? _adapters;
    private readonly Lock _gate = new();
    private ArchiveTextureSource? _source;
    private string? _sourceDataFolder;
    private Texconv? _codec;
    private string? _codecPath;
    private UpscalerFactory? _upscalers;
    private string _upscalerModels = string.Empty;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="ProjectPreviewBackend"/> class.
    /// </summary>
    /// <param name="session">The project session, or <see langword="null"/> when none is registered yet.</param>
    /// <param name="loggerFactory">Logger factory; <see langword="null"/> disables logging.</param>
    /// <param name="modelsFolder">The models folder when <paramref name="settings"/> is <see langword="null"/>; defaults to <see cref="ModelCatalog.DefaultModelsFolder"/>.</param>
    /// <param name="settings">The app settings (models folder, texconv, preferred adapter, tile override and overlap), or <see langword="null"/> for the defaults.</param>
    /// <param name="adapters">The GPU adapters, to run the preview on the preferred adapter; <see langword="null"/> uses DirectML device 0.</param>
    public ProjectPreviewBackend(IProjectSession? session, ILoggerFactory? loggerFactory = null, string? modelsFolder = null, IForgeSettingsService? settings = null, Core.Gpu.IGpuAdapterProvider? adapters = null)
    {
        _session = session;
        _loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
        _fixedModelsFolder = modelsFolder ?? ModelCatalog.DefaultModelsFolder;
        _settings = settings;
        _adapters = adapters;
    }

    /// <summary>Gets the bundled texconv path, used when no settings are given.</summary>
    public static string TexconvPath { get; } = Path.Combine(AppContext.BaseDirectory, "tools", "texconv.exe");

    private string ModelsFolder => _settings?.ModelsFolder ?? _fixedModelsFolder;

    /// <inheritdoc />
    public ITextureSource? Source
    {
        get
        {
            var project = _session?.Current;
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (project is null)
                {
                    _source?.Dispose();
                    _source = null;
                    _sourceDataFolder = null;
                    return null;
                }

                if (_source is null || !string.Equals(_sourceDataFolder, project.DataFolder, StringComparison.OrdinalIgnoreCase))
                {
                    _source?.Dispose();
                    _source = new ArchiveTextureSource(project.DataFolder);
                    _sourceDataFolder = project.DataFolder;
                }

                return _source;
            }
        }
    }

    /// <inheritdoc />
    public ITextureCodec? Codec
    {
        get
        {
            lock (_gate)
            {
                // The texconv of Models & GPU → Settings, or the bundled one; a changed path gets a new codec.
                var path = _settings is not null ? _settings.FindTexconv(out _) : File.Exists(TexconvPath) ? TexconvPath : null;
                if (path is null)
                {
                    return null;
                }

                if (_codec is null || !string.Equals(_codecPath, path, StringComparison.OrdinalIgnoreCase))
                {
                    _codec = new Texconv(new TexconvOptions { ExecutablePath = path }, _loggerFactory.CreateLogger<Texconv>());
                    _codecPath = path;
                }

                return _codec;
            }
        }
    }

    /// <inheritdoc />
    public string? WorkFolder => DiskCacheFolder is { } folder ? Path.Combine(folder, "tmp") : null;

    /// <inheritdoc />
    public string? DiskCacheFolder => _session?.Current is { } project ? Path.Combine(project.Root, "work", "preview") : null;

    /// <inheritdoc />
    public IReadOnlyList<ModelInfo> Models => ModelCatalog.Discover(ModelsFolder, _loggerFactory.CreateLogger(typeof(ModelCatalog)));

    /// <inheritdoc />
    public IUpscaler GetUpscaler(string model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var models = Models;
        // The GPU settings of Models & GPU → Settings (device, tile override, overlap) as the forge uses them; a change starts a new factory.
        var settings = _settings?.Current ?? ForgeSettings.Default;
        var device = _adapters is not null && _settings is not null ? _settings.SelectAdapter(_adapters.GetAdapters())?.DirectMLDeviceId ?? 0 : 0;
        var tiling = new TilingOptions { TileSize = settings.TileSizeOverride ?? ForgeSettingLimits.DefaultTileSize, Overlap = ForgeSettingsResolver.TileOverlap(settings) };
        var names = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{ModelsFolder}|{device}|{tiling.TileSize}|{tiling.Overlap}|") + string.Join('|', models.Select(info => info.Name));
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            // A model downloaded or removed since the factory was made: start a new factory with the current catalogue.
            if (_upscalers is null || _upscalerModels != names)
            {
                _upscalers?.Dispose();
                _upscalers = new UpscalerFactory(models, new OnnxRunnerOptions { DeviceId = device }, tiling, _loggerFactory);
                _upscalerModels = names;
            }

            return _upscalers.Get(model);
        }
    }

    /// <inheritdoc />
    public bool HoldsGpuSessions
    {
        get
        {
            lock (_gate)
            {
                return _upscalers is not null;
            }
        }
    }

    /// <inheritdoc />
    public void ReleaseGpu()
    {
        lock (_gate)
        {
            _upscalers?.Dispose();
            _upscalers = null;
            _upscalerModels = string.Empty;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _source?.Dispose();
            _upscalers?.Dispose();
        }
    }
}
