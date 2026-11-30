using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AetheriumForge.App.Services;

/// <summary>
/// <see cref="IAppSettingsStore"/> in the app settings database: the recent projects (<see cref="AppSettingKeys.RecentProjects"/>) and the
/// last project (<see cref="AppSettingKeys.LastProject"/>). Replaces the old <c>app-settings.json</c>, which the database imports once.
/// An unreadable database loads as the defaults and is logged, so it never stops the app.
/// </summary>
public sealed partial class DatabaseAppSettingsStore : IAppSettingsStore
{
    private readonly IAppSettingsDatabase _database;
    private readonly ILogger _logger;

    /// <summary>Initializes a new instance of the <see cref="DatabaseAppSettingsStore"/> class.</summary>
    /// <param name="database">The app settings database.</param>
    /// <param name="logger">Receives read failures.</param>
    public DatabaseAppSettingsStore(IAppSettingsDatabase database, ILogger<DatabaseAppSettingsStore>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        _database = database;
        _logger = logger ?? (ILogger)NullLogger.Instance;
    }

    /// <inheritdoc />
    public string FilePath => _database.DatabasePath;

    /// <inheritdoc />
    public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        string? stored;
        string? last;
        try
        {
            stored = await _database.GetAsync(AppSettingKeys.RecentProjects, cancellationToken).ConfigureAwait(false);
            last = await _database.GetAsync(AppSettingKeys.LastProject, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            LogReadFailed(_logger, ex, _database.DatabasePath);
            return new AppSettings();
        }

        if (!AppSettingsDatabase.TryDeserializeList(stored, out var recent))
        {
            // Not fatal: the list starts empty and is rewritten when a project is opened; the last project is still reopened.
            LogRecentDamaged(_logger, _database.DatabasePath, stored?.Length ?? 0);
        }

        return new AppSettings
        {
            RecentProjects = [.. recent.Where(AppSettingsStore.IsValidFolder).Distinct(StringComparer.OrdinalIgnoreCase).Take(AppSettingsStore.MaxRecentProjects)],
            LastProject = last is not null && AppSettingsStore.IsValidFolder(last) ? last : null,
        };
    }

    /// <inheritdoc />
    public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

        return _database.SetAsync(
            new Dictionary<string, string?>
            {
                [AppSettingKeys.RecentProjects] = AppSettingsDatabase.SerializeList(settings.RecentProjects),
                [AppSettingKeys.LastProject] = settings.LastProject ?? (settings.RecentProjects.Count > 0 ? settings.RecentProjects[0] : null),
            },
            cancellationToken);
    }

    [LoggerMessage(EventId = 434, Level = LogLevel.Warning, Message = "Reading the recent projects from {Path} failed; using the defaults")]
    private static partial void LogReadFailed(ILogger logger, Exception exception, string path);

    [LoggerMessage(EventId = 435, Level = LogLevel.Warning, Message = "The recent projects value in {Path} is damaged ({Length} characters, not a JSON list of folders); starting with an empty list")]
    private static partial void LogRecentDamaged(ILogger logger, string path, int length);
}

/// <summary>
/// <see cref="IModelsPageSettings"/> in the app settings database (<see cref="AppSettingKeys.FirstRunPromptDismissed"/>). An unreadable
/// database means "not dismissed", so a damaged database can only bring the prompt back, never hide it.
/// </summary>
public sealed partial class DatabaseModelsPageSettings : IModelsPageSettings
{
    private readonly IAppSettingsDatabase _database;
    private readonly ILogger _logger;

    /// <summary>Initializes a new instance of the <see cref="DatabaseModelsPageSettings"/> class.</summary>
    /// <param name="database">The app settings database.</param>
    /// <param name="logger">Receives read and write failures.</param>
    public DatabaseModelsPageSettings(IAppSettingsDatabase database, ILogger<DatabaseModelsPageSettings>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        _database = database;
        _logger = logger ?? (ILogger)NullLogger.Instance;
    }

    /// <inheritdoc />
    public async Task<bool> IsFirstRunPromptDismissedAsync(CancellationToken cancellationToken)
    {
        try
        {
            return string.Equals(await _database.GetAsync(AppSettingKeys.FirstRunPromptDismissed, cancellationToken).ConfigureAwait(false), "true", StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            LogReadFailed(_logger, ex, _database.DatabasePath);
            return false;
        }
    }

    /// <inheritdoc />
    public async Task SetFirstRunPromptDismissedAsync(bool dismissed, CancellationToken cancellationToken)
    {
        try
        {
            await _database.SetAsync(new Dictionary<string, string?> { [AppSettingKeys.FirstRunPromptDismissed] = dismissed ? "true" : "false" }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            // Not fatal: the prompt comes back at the next start.
            LogWriteFailed(_logger, ex, _database.DatabasePath);
        }
    }

    [LoggerMessage(EventId = 432, Level = LogLevel.Warning, Message = "Reading the first-run setting from {Path} failed; using the default")]
    private static partial void LogReadFailed(ILogger logger, Exception exception, string path);

    [LoggerMessage(EventId = 433, Level = LogLevel.Warning, Message = "Writing the first-run setting to {Path} failed")]
    private static partial void LogWriteFailed(ILogger logger, Exception exception, string path);
}
