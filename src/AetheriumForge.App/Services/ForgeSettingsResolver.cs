using System.Globalization;
using AetheriumForge.Core.Gpu;
using AetheriumForge.Core.Imaging;
using AetheriumForge.Core.Pipeline;

namespace AetheriumForge.App.Services;

/// <summary>Where an effective setting came from.</summary>
public enum SettingSource
{
    /// <summary>The user's manual override.</summary>
    Override,

    /// <summary>The GPU auto profile (calibration).</summary>
    AutoProfile,

    /// <summary>The built-in default.</summary>
    Default,
}

/// <summary>An effective setting and where it came from.</summary>
/// <typeparam name="T">The value type.</typeparam>
/// <param name="Value">The value.</param>
/// <param name="Source">Where it came from.</param>
public readonly record struct ResolvedSetting<T>(T Value, SettingSource Source);

/// <summary>
/// The precedence rules of <see cref="ForgeSettings"/>: a manual override wins, then the GPU auto profile, then the built-in default.
/// Pure functions, shared by the forge runner, the pre-flight checks, the Models page and the Settings page.
/// </summary>
public static class ForgeSettingsResolver
{
    /// <summary>Gets the stable key of an adapter: vendor id, device id and name (the LUID changes on every reboot).</summary>
    /// <param name="adapter">The adapter.</param>
    /// <returns>The key, for example <c>10DE:1B80:NVIDIA GeForce GTX 1080</c>.</returns>
    public static string AdapterKey(GpuAdapterInfo adapter)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        return string.Create(CultureInfo.InvariantCulture, $"{adapter.VendorId:X4}:{adapter.DeviceId:X4}:{adapter.Name}");
    }

    /// <summary>
    /// Picks the adapter a run uses: the preferred adapter when it is present (and not a software adapter), else the automatic choice.
    /// </summary>
    /// <param name="settings">The settings.</param>
    /// <param name="adapters">The current adapters.</param>
    /// <param name="automatic">The automatic choice (<see cref="GpuProfiler.SelectAdapter(IReadOnlyList{GpuAdapterInfo})"/>).</param>
    /// <returns>The adapter, or <see langword="null"/> when there is none.</returns>
    public static GpuAdapterInfo? SelectAdapter(ForgeSettings settings, IReadOnlyList<GpuAdapterInfo> adapters, Func<IReadOnlyList<GpuAdapterInfo>, GpuAdapterInfo?> automatic)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(adapters);
        ArgumentNullException.ThrowIfNull(automatic);

        return FindPreferred(settings, adapters) ?? automatic(adapters);
    }

    /// <summary>Finds the preferred adapter among the current ones.</summary>
    /// <param name="settings">The settings.</param>
    /// <param name="adapters">The current adapters.</param>
    /// <returns>The preferred adapter, or <see langword="null"/> when none is set or it is not present.</returns>
    public static GpuAdapterInfo? FindPreferred(ForgeSettings settings, IReadOnlyList<GpuAdapterInfo> adapters)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(adapters);

        return settings.AdapterKey is { } key
            ? adapters.Where(a => !a.IsSoftware && string.Equals(AdapterKey(a), key, StringComparison.Ordinal)).OrderBy(a => a.DirectMLDeviceId).FirstOrDefault()
            : null;
    }

    /// <summary>Resolves the precision a model family runs with: override, then the profile's, then FP32.</summary>
    /// <param name="settings">The settings.</param>
    /// <param name="profile">The family's GPU profile, or <see langword="null"/>.</param>
    /// <returns>The precision.</returns>
    public static ResolvedSetting<string> ResolvePrecision(ForgeSettings settings, GpuProfile? profile)
    {
        ArgumentNullException.ThrowIfNull(settings);

        return settings.PrecisionOverride is { } precision ? new(precision, SettingSource.Override)
            : profile is not null ? new(profile.Precision, SettingSource.AutoProfile)
            : new(ModelCatalog.DefaultPrecision, SettingSource.Default);
    }

    /// <summary>
    /// Resolves the tile size: override, then the profile's (only when the variant that runs has the profile's precision, because the
    /// profile measured that precision), then <see cref="ForgeSettingLimits.DefaultTileSize"/>.
    /// </summary>
    /// <param name="settings">The settings.</param>
    /// <param name="profile">The family's GPU profile, or <see langword="null"/>.</param>
    /// <param name="runningPrecision">The precision of the variant that runs, or <see langword="null"/> when unknown (assumes the profile's).</param>
    /// <returns>The tile size.</returns>
    public static ResolvedSetting<int> ResolveTileSize(ForgeSettings settings, GpuProfile? profile, string? runningPrecision = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        return settings.TileSizeOverride is { } tile ? new(tile, SettingSource.Override)
            : profile is not null && (runningPrecision is null || string.Equals(runningPrecision, profile.Precision, StringComparison.OrdinalIgnoreCase))
                ? new(profile.TileSize, SettingSource.AutoProfile)
                : new(ForgeSettingLimits.DefaultTileSize, SettingSource.Default);
    }

    /// <summary>Gets the effective tile overlap.</summary>
    /// <param name="settings">The settings.</param>
    /// <returns>The overlap in source pixels.</returns>
    public static int TileOverlap(ForgeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.TileOverlap ?? ForgeSettingLimits.DefaultTileOverlap;
    }

    /// <summary>Applies the worker counts to pipeline options; a value that is not set keeps the options' default.</summary>
    /// <param name="settings">The settings.</param>
    /// <param name="options">The options.</param>
    /// <returns>The options with the configured worker counts.</returns>
    public static PipelineOptions ApplyWorkers(ForgeSettings settings, PipelineOptions options)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(options);

        return options with
        {
            DecodeWorkers = settings.DecodeWorkers ?? options.DecodeWorkers,
            PostProcessWorkers = settings.PostProcessWorkers ?? options.PostProcessWorkers,
            EncodeWorkers = settings.EncodeWorkers ?? options.EncodeWorkers,
        };
    }

    /// <summary>Gets the effective models folder.</summary>
    /// <param name="settings">The settings.</param>
    /// <returns>The full path.</returns>
    public static string ModelsFolder(ForgeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return Path.GetFullPath(settings.ModelsFolder ?? ModelCatalog.DefaultModelsFolder);
    }

    /// <summary>Describes a source for the UI.</summary>
    /// <param name="source">The source.</param>
    /// <returns>For example "auto profile".</returns>
    public static string Describe(SettingSource source) => source switch
    {
        SettingSource.Override => "override",
        SettingSource.AutoProfile => "auto profile",
        _ => "default",
    };
}
