using System.Globalization;
using AetheriumForge.Core.Gpu;
using Serilog.Events;

namespace AetheriumForge.App.Services;

/// <summary>
/// The advanced app settings of Models &amp; GPU → Settings (IMPLEMENTATION_GUIDE §14 "Settings", §9 "GPU auto profile"). Stored in
/// <c>app.db</c>; a <see langword="null"/> value means "not set": the GPU auto profile or the built-in default applies.
/// </summary>
/// <remarks>Every run reads one snapshot of these values when it starts, so a change never affects a run in progress.</remarks>
public sealed record ForgeSettings
{
    /// <summary>Gets the defaults: nothing set.</summary>
    public static ForgeSettings Default { get; } = new();

    /// <summary>Gets the preferred GPU adapter (<see cref="ForgeSettingsResolver.AdapterKey"/>), or <see langword="null"/> for automatic.</summary>
    public string? AdapterKey { get; init; }

    /// <summary>Gets the precision override (<c>fp32</c> or <c>fp16</c>), or <see langword="null"/> to use the auto profile.</summary>
    public string? PrecisionOverride { get; init; }

    /// <summary>Gets the tile size override in source pixels, or <see langword="null"/> to use the auto profile.</summary>
    public int? TileSizeOverride { get; init; }

    /// <summary>Gets the tile overlap in source pixels, or <see langword="null"/> for <see cref="ForgeSettingLimits.DefaultTileOverlap"/>.</summary>
    public int? TileOverlap { get; init; }

    /// <summary>Gets the decode workers, or <see langword="null"/> for the pipeline default.</summary>
    public int? DecodeWorkers { get; init; }

    /// <summary>Gets the post-process workers, or <see langword="null"/> for the pipeline default.</summary>
    public int? PostProcessWorkers { get; init; }

    /// <summary>Gets the encode workers (texconv processes), or <see langword="null"/> for the pipeline default.</summary>
    public int? EncodeWorkers { get; init; }

    /// <summary>Gets the texconv executable, or <see langword="null"/> for the bundled one.</summary>
    public string? TexconvPath { get; init; }

    /// <summary>Gets the models folder, or <see langword="null"/> for the default (<c>%LOCALAPPDATA%\AetheriumForge\models</c>).</summary>
    public string? ModelsFolder { get; init; }

    /// <summary>Gets the minimum log level, or <see langword="null"/> for <see cref="ForgeSettingLimits.DefaultLogLevel"/>.</summary>
    public LogEventLevel? LogLevel { get; init; }
}

/// <summary>The <c>app.db</c> keys of <see cref="ForgeSettings"/>.</summary>
public static class ForgeSettingKeys
{
    /// <summary>The preferred adapter.</summary>
    public const string Adapter = "gpu.adapter";

    /// <summary>The precision override.</summary>
    public const string PrecisionOverride = "gpu.precisionOverride";

    /// <summary>The tile size override.</summary>
    public const string TileSizeOverride = "gpu.tileSizeOverride";

    /// <summary>The tile overlap.</summary>
    public const string TileOverlap = "processing.tileOverlap";

    /// <summary>The decode workers.</summary>
    public const string DecodeWorkers = "processing.decodeWorkers";

    /// <summary>The post-process workers.</summary>
    public const string PostProcessWorkers = "processing.postProcessWorkers";

    /// <summary>The encode workers.</summary>
    public const string EncodeWorkers = "processing.encodeWorkers";

    /// <summary>The texconv executable.</summary>
    public const string TexconvPath = "tools.texconvPath";

    /// <summary>The models folder.</summary>
    public const string ModelsFolder = "tools.modelsFolder";

    /// <summary>The log level.</summary>
    public const string LogLevel = "logging.level";

    /// <summary>Gets every key, in storage order.</summary>
    public static IReadOnlyList<string> All { get; } =
        [Adapter, PrecisionOverride, TileSizeOverride, TileOverlap, DecodeWorkers, PostProcessWorkers, EncodeWorkers, TexconvPath, ModelsFolder, LogLevel];
}

/// <summary>The safe ranges and defaults of <see cref="ForgeSettings"/>.</summary>
public static class ForgeSettingLimits
{
    /// <summary>The smallest tile size override.</summary>
    public const int MinTileSize = 64;

    /// <summary>The largest tile size override.</summary>
    public const int MaxTileSize = 2048;

    /// <summary>The tile size without a profile or override (IMPLEMENTATION_GUIDE §9).</summary>
    public const int DefaultTileSize = ForgeRunPlanning.DefaultTileSize;

    /// <summary>The smallest tile overlap.</summary>
    public const int MinTileOverlap = 8;

    /// <summary>The largest tile overlap.</summary>
    public const int MaxTileOverlap = 64;

    /// <summary>The default tile overlap (IMPLEMENTATION_GUIDE §9).</summary>
    public const int DefaultTileOverlap = 24;

    /// <summary>The fewest workers of a stage.</summary>
    public const int MinWorkers = 1;

    /// <summary>The most encode workers (each one is a texconv process that also uses the GPU for BC7).</summary>
    public const int MaxEncodeWorkers = 8;

    /// <summary>The default encode workers (IMPLEMENTATION_GUIDE §11).</summary>
    public const int DefaultEncodeWorkers = 2;

    /// <summary>The default log level.</summary>
    public const LogEventLevel DefaultLogLevel = LogEventLevel.Information;

    /// <summary>Gets the most decode or post-process workers: one per logical processor.</summary>
    public static int MaxCpuWorkers => Math.Max(1, Environment.ProcessorCount);

    /// <summary>Gets the default decode and post-process workers (IMPLEMENTATION_GUIDE §11: a quarter of the logical processors).</summary>
    public static int DefaultCpuWorkers => Math.Max(1, Environment.ProcessorCount / 4);

    /// <summary>Gets the log levels the Settings page offers.</summary>
    public static IReadOnlyList<LogEventLevel> LogLevels { get; } = [LogEventLevel.Verbose, LogEventLevel.Debug, LogEventLevel.Information, LogEventLevel.Warning, LogEventLevel.Error];

    /// <summary>Gets the precisions an override may pick.</summary>
    public static IReadOnlyList<string> Precisions { get; } = [GpuProfiler.Fp32, GpuProfiler.Fp16];
}

/// <summary>Reads and writes <see cref="ForgeSettings"/> as <c>app.db</c> values; anything unreadable or out of range is "not set".</summary>
public static class ForgeSettingsSerializer
{
    /// <summary>Converts the settings to stored values; a value that is not set becomes <see langword="null"/> (the key is deleted).</summary>
    /// <param name="settings">The settings.</param>
    /// <returns>The values for <see cref="IAppSettingsDatabase.SetAsync"/>.</returns>
    public static IReadOnlyDictionary<string, string?> ToValues(ForgeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        return new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [ForgeSettingKeys.Adapter] = Blank(settings.AdapterKey),
            [ForgeSettingKeys.PrecisionOverride] = Blank(settings.PrecisionOverride),
            [ForgeSettingKeys.TileSizeOverride] = Number(settings.TileSizeOverride),
            [ForgeSettingKeys.TileOverlap] = Number(settings.TileOverlap),
            [ForgeSettingKeys.DecodeWorkers] = Number(settings.DecodeWorkers),
            [ForgeSettingKeys.PostProcessWorkers] = Number(settings.PostProcessWorkers),
            [ForgeSettingKeys.EncodeWorkers] = Number(settings.EncodeWorkers),
            [ForgeSettingKeys.TexconvPath] = Blank(settings.TexconvPath),
            [ForgeSettingKeys.ModelsFolder] = Blank(settings.ModelsFolder),
            [ForgeSettingKeys.LogLevel] = settings.LogLevel?.ToString(),
        };
    }

    /// <summary>Builds settings from stored values. Unknown, unparsable or out-of-range values are ignored (not set).</summary>
    /// <param name="values">The stored values by key; a missing key is not set.</param>
    /// <returns>The settings.</returns>
    public static ForgeSettings FromValues(IReadOnlyDictionary<string, string?> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        string? Get(string key) => values.TryGetValue(key, out var value) ? Blank(value) : null;
        int? Ranged(string key, int min, int max) =>
            int.TryParse(Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= min && n <= max ? n : null;

        // CPU worker limits depend on this machine: a value stored on a bigger one is clamped, not dropped.
        int? CpuWorkers(string key) =>
            int.TryParse(Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= ForgeSettingLimits.MinWorkers ? Math.Min(n, ForgeSettingLimits.MaxCpuWorkers) : null;

        var precision = Get(ForgeSettingKeys.PrecisionOverride)?.ToLowerInvariant();
        var level = Get(ForgeSettingKeys.LogLevel);
        return new ForgeSettings
        {
            AdapterKey = Get(ForgeSettingKeys.Adapter),
            PrecisionOverride = precision is not null && ForgeSettingLimits.Precisions.Contains(precision, StringComparer.Ordinal) ? precision : null,
            TileSizeOverride = Ranged(ForgeSettingKeys.TileSizeOverride, ForgeSettingLimits.MinTileSize, ForgeSettingLimits.MaxTileSize),
            TileOverlap = Ranged(ForgeSettingKeys.TileOverlap, ForgeSettingLimits.MinTileOverlap, ForgeSettingLimits.MaxTileOverlap),
            DecodeWorkers = CpuWorkers(ForgeSettingKeys.DecodeWorkers),
            PostProcessWorkers = CpuWorkers(ForgeSettingKeys.PostProcessWorkers),
            EncodeWorkers = Ranged(ForgeSettingKeys.EncodeWorkers, ForgeSettingLimits.MinWorkers, ForgeSettingLimits.MaxEncodeWorkers),
            TexconvPath = Get(ForgeSettingKeys.TexconvPath),
            ModelsFolder = Get(ForgeSettingKeys.ModelsFolder),
            LogLevel = Enum.TryParse<LogEventLevel>(level, ignoreCase: true, out var parsed) && ForgeSettingLimits.LogLevels.Contains(parsed) ? parsed : null,
        };
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? Number(int? value) => value?.ToString(CultureInfo.InvariantCulture);
}
