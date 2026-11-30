using AetheriumForge.Core.Gpu;
using AetheriumForge.Core.Models;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Serilog.Core;

namespace AetheriumForge.App.Services;

/// <summary>
/// The one place the app reads its advanced settings from (Models &amp; GPU → Settings): the forge runner, the pre-flight checks, the Models
/// page, the model store and the texconv lookup all go through it. Precedence: override, then the GPU auto profile, then the default
/// (<see cref="ForgeSettingsResolver"/>).
/// </summary>
public interface IForgeSettingsService
{
    /// <summary>Raised (on any thread: subscribers post to the UI thread) after <see cref="Current"/> changed (loaded or saved).</summary>
    event EventHandler? Changed;

    /// <summary>Gets the stored settings. A run takes one snapshot of them when it starts.</summary>
    ForgeSettings Current { get; }

    /// <summary>Gets the effective models folder (full path).</summary>
    string ModelsFolder { get; }

    /// <summary>Reads the settings from <c>app.db</c> and applies the live ones (log level, model store folder).</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>A task that completes when <see cref="Current"/> holds the stored settings.</returns>
    Task LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>Stores the settings and applies the live ones. They take effect for the next run, never for a run in progress.</summary>
    /// <param name="settings">The settings.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when the settings are stored.</returns>
    /// <exception cref="SqliteException">The database could not be written.</exception>
    /// <exception cref="IOException">The models folder could not be created.</exception>
    Task SaveAsync(ForgeSettings settings, CancellationToken cancellationToken = default);

    /// <summary>Finds texconv: the configured executable, or the bundled one when none is configured.</summary>
    /// <param name="problem">Why it was not found, or <see langword="null"/>.</param>
    /// <returns>The full path, or <see langword="null"/> when texconv was not found.</returns>
    string? FindTexconv(out string? problem);

    /// <summary>Gets the bundled texconv (the first existing lookup candidate), or <see langword="null"/> when it is not there.</summary>
    /// <returns>The full path, or <see langword="null"/>.</returns>
    string? FindBundledTexconv();

    /// <summary>Picks the adapter a run, the pre-flight checks and calibration use: the preferred one when present, else automatic.</summary>
    /// <param name="adapters">The current adapters.</param>
    /// <returns>The adapter, or <see langword="null"/>.</returns>
    GpuAdapterInfo? SelectAdapter(IReadOnlyList<GpuAdapterInfo> adapters);
}

/// <summary>Validates the paths of the Settings page.</summary>
public static class ForgeSettingsValidation
{
    /// <summary>Checks a texconv path.</summary>
    /// <param name="path">The path the user entered.</param>
    /// <param name="fileExists">File existence probe.</param>
    /// <returns>The problem, or <see langword="null"/> when the path is usable.</returns>
    public static string? ValidateTexconvPath(string? path, Func<string, bool> fileExists)
    {
        ArgumentNullException.ThrowIfNull(fileExists);

        if (string.IsNullOrWhiteSpace(path))
        {
            return "Enter the path of texconv.exe, or reset to the bundled one.";
        }

        if (!Path.IsPathFullyQualified(path.Trim()))
        {
            return "Enter a full path, for example C:\\Tools\\texconv.exe.";
        }

        if (!string.Equals(Path.GetFileName(path.Trim()), ForgeRunPlanning.TexconvFileName, StringComparison.OrdinalIgnoreCase))
        {
            return $"The file must be {ForgeRunPlanning.TexconvFileName}.";
        }

        return fileExists(path.Trim()) ? null : $"{path.Trim()} does not exist.";
    }

    /// <summary>Checks a models folder.</summary>
    /// <param name="path">The folder the user entered.</param>
    /// <param name="fileExists">File existence probe (a file with that name is not a folder).</param>
    /// <returns>The problem, or <see langword="null"/> when the folder is usable (it is created when missing).</returns>
    public static string? ValidateModelsFolder(string? path, Func<string, bool> fileExists)
    {
        ArgumentNullException.ThrowIfNull(fileExists);

        if (string.IsNullOrWhiteSpace(path))
        {
            return "Enter a folder, or reset to the default.";
        }

        if (!Path.IsPathFullyQualified(path.Trim()))
        {
            return "Enter a full path, for example D:\\AetheriumForge\\models.";
        }

        return fileExists(path.Trim()) ? $"{path.Trim()} is a file, not a folder." : null;
    }

    /// <summary>Checks that a number is within a range.</summary>
    /// <param name="value">The value, or <see langword="null"/> when the field is empty.</param>
    /// <param name="min">The smallest allowed value.</param>
    /// <param name="max">The largest allowed value.</param>
    /// <param name="label">The field name for the message.</param>
    /// <returns>The problem, or <see langword="null"/>.</returns>
    public static string? ValidateRange(decimal? value, int min, int max, string label) =>
        value is not { } v || v != decimal.Truncate(v) || v < min || v > max ? $"{label} must be a whole number from {min} to {max}." : null;
}

/// <summary>
/// <see cref="IForgeSettingsService"/> on the app settings database. Applies the log level live through a Serilog
/// <see cref="LoggingLevelSwitch"/> and points the model store (<see cref="ModelSourceOptions.ModelsFolder"/>) at the configured folder.
/// </summary>
public sealed partial class ForgeSettingsService : IForgeSettingsService
{
    private readonly IAppSettingsDatabase _database;
    private readonly ModelSourceOptions? _modelSource;
    private readonly LoggingLevelSwitch? _levelSwitch;
    private readonly Func<IReadOnlyList<GpuAdapterInfo>, GpuAdapterInfo?> _automaticAdapter;
    private readonly Func<string, bool> _fileExists;
    private readonly Action<string> _createDirectory;
    private readonly string _baseDirectory;
    private readonly ILogger _logger;
    private ForgeSettings _current = ForgeSettings.Default;

    /// <summary>Initializes a new instance of the <see cref="ForgeSettingsService"/> class.</summary>
    /// <param name="database">The app settings database.</param>
    /// <param name="automaticAdapter">The automatic adapter choice (<see cref="GpuProfiler.SelectAdapter(IReadOnlyList{GpuAdapterInfo})"/>).</param>
    /// <param name="modelSource">The model store options whose folder follows the setting, or <see langword="null"/>.</param>
    /// <param name="levelSwitch">The Serilog level switch, or <see langword="null"/>.</param>
    /// <param name="fileExists">File existence probe; defaults to <see cref="File.Exists(string)"/>.</param>
    /// <param name="createDirectory">Creates a folder; defaults to <see cref="Directory.CreateDirectory(string)"/>.</param>
    /// <param name="baseDirectory">The executable's folder (bundled texconv); defaults to <see cref="AppContext.BaseDirectory"/>.</param>
    /// <param name="logger">Logger.</param>
    public ForgeSettingsService(
        IAppSettingsDatabase database,
        Func<IReadOnlyList<GpuAdapterInfo>, GpuAdapterInfo?> automaticAdapter,
        ModelSourceOptions? modelSource = null,
        LoggingLevelSwitch? levelSwitch = null,
        Func<string, bool>? fileExists = null,
        Action<string>? createDirectory = null,
        string? baseDirectory = null,
        ILogger<ForgeSettingsService>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(automaticAdapter);

        _database = database;
        _automaticAdapter = automaticAdapter;
        _modelSource = modelSource;
        _levelSwitch = levelSwitch;
        _fileExists = fileExists ?? File.Exists;
        _createDirectory = createDirectory ?? (path => Directory.CreateDirectory(path));
        _baseDirectory = baseDirectory ?? AppContext.BaseDirectory;
        _logger = logger ?? (ILogger)NullLogger.Instance;
    }

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public ForgeSettings Current => Volatile.Read(ref _current);

    /// <inheritdoc />
    public string ModelsFolder => ForgeSettingsResolver.ModelsFolder(Current);

    /// <inheritdoc />
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        ForgeSettings loaded;
        try
        {
            var values = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var key in ForgeSettingKeys.All)
            {
                values[key] = await _database.GetAsync(key, cancellationToken).ConfigureAwait(false);
            }

            loaded = ForgeSettingsSerializer.FromValues(values);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            LogReadFailed(_logger, ex, _database.DatabasePath);
            loaded = ForgeSettings.Default;
        }

        Apply(loaded);
    }

    /// <inheritdoc />
    public async Task SaveAsync(ForgeSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (settings.ModelsFolder is { } folder)
        {
            _createDirectory(folder);
        }

        await _database.SetAsync(ForgeSettingsSerializer.ToValues(settings), cancellationToken).ConfigureAwait(false);
        LogSaved(_logger, settings);
        Apply(settings);
    }

    /// <inheritdoc />
    public string? FindTexconv(out string? problem)
    {
        if (Current.TexconvPath is { } configured)
        {
            if (_fileExists(configured))
            {
                problem = null;
                return Path.GetFullPath(configured);
            }

            problem = $"The texconv set in Models & GPU → Settings was not found: {configured}. Pick it again or reset to the bundled texconv.";
            return null;
        }

        try
        {
            problem = null;
            return ForgeRunPlanning.FindTexconv(_baseDirectory, _fileExists);
        }
        catch (FileNotFoundException ex)
        {
            problem = ex.Message;
            return null;
        }
    }

    /// <inheritdoc />
    public string? FindBundledTexconv() => ForgeRunPlanning.TexconvCandidates(_baseDirectory, _fileExists).FirstOrDefault(_fileExists);

    /// <inheritdoc />
    public GpuAdapterInfo? SelectAdapter(IReadOnlyList<GpuAdapterInfo> adapters) => ForgeSettingsResolver.SelectAdapter(Current, adapters, _automaticAdapter);

    private void Apply(ForgeSettings settings)
    {
        Volatile.Write(ref _current, settings);
        if (_levelSwitch is not null)
        {
            _levelSwitch.MinimumLevel = settings.LogLevel ?? ForgeSettingLimits.DefaultLogLevel;
        }

        if (_modelSource is not null)
        {
            // ModelLibrary and ModelDownloader are created per use from these options, so the next listing or download uses the new folder.
            _modelSource.ModelsFolder = ForgeSettingsResolver.ModelsFolder(settings);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    [LoggerMessage(EventId = 460, Level = LogLevel.Warning, Message = "Reading the settings from {Path} failed; using defaults")]
    private static partial void LogReadFailed(ILogger logger, Exception exception, string path);

    [LoggerMessage(EventId = 461, Level = LogLevel.Information, Message = "Settings saved: {Settings}")]
    private static partial void LogSaved(ILogger logger, ForgeSettings settings);
}

/// <summary>Loads <see cref="IForgeSettingsService"/> at startup, before the pages read the models folder or texconv.</summary>
/// <param name="settings">The settings service.</param>
public sealed class ForgeSettingsStartup(IForgeSettingsService settings) : IHostedService
{
    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken) => settings.LoadAsync(cancellationToken);

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
