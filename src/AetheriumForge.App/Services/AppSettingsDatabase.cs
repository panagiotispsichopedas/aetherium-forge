using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AetheriumForge.App.Services;

/// <summary>
/// The app-level settings: a key/value table that does not belong to any project (IMPLEMENTATION_GUIDE §14 "Theme").
/// </summary>
public interface IAppSettingsDatabase
{
    /// <summary>Gets the database file (for messages and logs).</summary>
    string DatabasePath { get; }

    /// <summary>Reads one setting.</summary>
    /// <param name="key">The key (see <see cref="AppSettingKeys"/>).</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The value, or <see langword="null"/> when it is not set.</returns>
    Task<string?> GetAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Writes several settings in one transaction; a <see langword="null"/> value deletes the key.</summary>
    /// <param name="values">The keys and values.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when the values are stored.</returns>
    Task SetAsync(IReadOnlyDictionary<string, string?> values, CancellationToken cancellationToken = default);
}

/// <summary>The keys of the app settings table.</summary>
public static class AppSettingKeys
{
    /// <summary>The recently opened project folders, most recent first (a JSON array of strings).</summary>
    public const string RecentProjects = "recentProjects";

    /// <summary>The last opened project folder.</summary>
    public const string LastProject = "lastProject";

    /// <summary>Whether the first-run model prompt was answered with "Later" (<c>true</c> / <c>false</c>).</summary>
    public const string FirstRunPromptDismissed = "models.firstRunPromptDismissed";

    /// <summary>Whether the first-run walkthrough (Project → Style → Forge) was dismissed (<c>true</c> / <c>false</c>).</summary>
    public const string WalkthroughDismissed = "walkthrough.dismissed";

    /// <summary>The theme override: <c>System</c>, <c>Light</c> or <c>Dark</c>.</summary>
    public const string Theme = "theme";

    /// <summary>Set (to the import time) once the old JSON settings files were imported; the import never runs again.</summary>
    public const string LegacyImported = "legacy.jsonImported";
}

/// <summary>
/// The old JSON settings files that <see cref="AppSettingsDatabase"/> imports once.
/// </summary>
/// <param name="AppSettingsJson">The old <c>app-settings.json</c> (recent projects), or <see langword="null"/>.</param>
/// <param name="ModelsPageJson">The old <c>models-page.json</c> (first-run dismissal), or <see langword="null"/>.</param>
public sealed record LegacySettingsFiles(string? AppSettingsJson, string? ModelsPageJson)
{
    /// <summary>The suffix an imported file is renamed with.</summary>
    public const string ImportedSuffix = ".imported";

    /// <summary>Gets the default files in an app data folder.</summary>
    /// <param name="appDataFolder">The app data folder.</param>
    /// <returns>The files.</returns>
    public static LegacySettingsFiles In(string appDataFolder) =>
        new(Path.Combine(appDataFolder, AppSettingsStore.FileName), Path.Combine(appDataFolder, "models-page.json"));
}

/// <summary>
/// <see cref="IAppSettingsDatabase"/> in SQLite: <c>%LOCALAPPDATA%\AetheriumForge\app.db</c>, table
/// <c>setting(key TEXT PRIMARY KEY, value TEXT)</c>. Like <c>JobStore</c> it uses WAL and a busy timeout, so the app and other tools can
/// read and write it at the same time. The schema and the one-time import of the old JSON files run on first use.
/// </summary>
public sealed partial class AppSettingsDatabase : IAppSettingsDatabase, IDisposable
{
    /// <summary>The database file name.</summary>
    public const string FileName = "app.db";

    /// <summary>How long a connection waits for another writer's lock, in milliseconds.</summary>
    public const int BusyTimeoutMilliseconds = 5000;

    private const string SchemaSql = "CREATE TABLE IF NOT EXISTS setting (key TEXT PRIMARY KEY, value TEXT);";

    private const string UpsertSql = "INSERT INTO setting (key, value) VALUES ($key, $value) ON CONFLICT(key) DO UPDATE SET value = excluded.value;";

    private const string InsertIfMissingSql = "INSERT INTO setting (key, value) VALUES ($key, $value) ON CONFLICT(key) DO NOTHING;";

    private readonly string _connectionString;
    private readonly LegacySettingsFiles? _legacy;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _initGate = new(1, 1);
    private volatile bool _initialized;
    private bool _legacyReadFailedTransiently;
    private bool _disposed;

    /// <summary>Initializes a new instance of the <see cref="AppSettingsDatabase"/> class. Nothing is opened until first use.</summary>
    /// <param name="databasePath">The database file.</param>
    /// <param name="legacy">The old JSON files to import once, or <see langword="null"/> for none.</param>
    /// <param name="timeProvider">Clock for the import marker; <see langword="null"/> uses the system clock.</param>
    /// <param name="logger">Logger, or <see langword="null"/>.</param>
    public AppSettingsDatabase(string databasePath, LegacySettingsFiles? legacy = null, TimeProvider? timeProvider = null, ILogger<AppSettingsDatabase>? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        DatabasePath = Path.GetFullPath(databasePath);
        _legacy = legacy;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger ?? (ILogger)NullLogger.Instance;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = true,
        }.ToString();
    }

    /// <inheritdoc />
    public string DatabasePath { get; }

    /// <summary>Creates the schema and imports the old JSON files (once per database). Safe to call many times and from many threads.</summary>
    /// <param name="cancellationToken">Cancels the initialisation.</param>
    /// <returns>A task that completes when the database is ready.</returns>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (_initialized)
        {
            return;
        }

        await _initGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_initialized)
            {
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
            var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using (connection.ConfigureAwait(false))
            {
                await ExecuteAsync(connection, null, "PRAGMA journal_mode=WAL;", cancellationToken).ConfigureAwait(false);
                await ExecuteAsync(connection, null, SchemaSql, cancellationToken).ConfigureAwait(false);
                if (_legacy is not null)
                {
                    await ImportLegacyAsync(connection, _legacy, cancellationToken).ConfigureAwait(false);
                }
            }

            _initialized = true;
        }
        finally
        {
            _initGate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        await InitializeAsync(cancellationToken).ConfigureAwait(false);
        var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = connection.CreateCommand();
            await using (command.ConfigureAwait(false))
            {
                command.CommandText = "SELECT value FROM setting WHERE key = $key;";
                command.Parameters.AddWithValue("$key", key);
                return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
            }
        }
    }

    /// <inheritdoc />
    public async Task SetAsync(IReadOnlyDictionary<string, string?> values, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(values);

        await InitializeAsync(cancellationToken).ConfigureAwait(false);
        var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                foreach (var (key, value) in values)
                {
                    ArgumentException.ThrowIfNullOrWhiteSpace(key, nameof(values));
                    if (value is null)
                    {
                        await ExecuteAsync(connection, transaction, "DELETE FROM setting WHERE key = $key;", cancellationToken, ("$key", key)).ConfigureAwait(false);
                    }
                    else
                    {
                        await ExecuteAsync(connection, transaction, UpsertSql, cancellationToken, ("$key", key), ("$value", value)).ConfigureAwait(false);
                    }
                }

                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Reads the busy timeout of a connection (tests).</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The <c>busy_timeout</c> pragma, in milliseconds.</returns>
    internal async Task<long> GetBusyTimeoutAsync(CancellationToken cancellationToken = default) => await ScalarAsync("PRAGMA busy_timeout;", cancellationToken).ConfigureAwait(false);

    /// <summary>Reads the journal mode (tests).</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The <c>journal_mode</c> pragma.</returns>
    internal async Task<string> GetJournalModeAsync(CancellationToken cancellationToken = default)
    {
        await InitializeAsync(cancellationToken).ConfigureAwait(false);
        var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = connection.CreateCommand();
            await using (command.ConfigureAwait(false))
            {
                command.CommandText = "PRAGMA journal_mode;";
                return Convert.ToString(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) ?? string.Empty;
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        using (var connection = new SqliteConnection(_connectionString))
        {
            SqliteConnection.ClearPool(connection);
        }

        _initGate.Dispose();
    }

    /// <summary>Reads the recent projects of an old <c>app-settings.json</c>.</summary>
    /// <param name="path">The file.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The valid folders, or <see langword="null"/> when the file is missing.</returns>
    internal static async Task<IReadOnlyList<string>?> ReadLegacyRecentAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        var stream = File.OpenRead(path);
        await using (stream.ConfigureAwait(false))
        {
            var settings = await JsonSerializer.DeserializeAsync(stream, AppSettingsJsonContext.Default.AppSettings, cancellationToken).ConfigureAwait(false);
            return [.. (settings?.RecentProjects ?? []).Where(AppSettingsStore.IsValidFolder).Distinct(StringComparer.OrdinalIgnoreCase).Take(AppSettingsStore.MaxRecentProjects)];
        }
    }

    /// <summary>Reads the first-run dismissal of an old <c>models-page.json</c>.</summary>
    /// <param name="path">The file.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The flag, or <see langword="null"/> when the file is missing.</returns>
    internal static async Task<bool?> ReadLegacyDismissedAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        var stream = File.OpenRead(path);
        await using (stream.ConfigureAwait(false))
        {
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("firstRunPromptDismissed", out var value)
                && value.ValueKind == JsonValueKind.True;
        }
    }

    /// <summary>Serialises a recent-project list for <see cref="AppSettingKeys.RecentProjects"/>.</summary>
    /// <param name="folders">The folders.</param>
    /// <returns>The JSON array.</returns>
    internal static string SerializeList(IReadOnlyList<string> folders) => JsonSerializer.Serialize([.. folders], AppSettingsDbJsonContext.Default.StringArray);

    /// <summary>Parses a value written by <see cref="SerializeList"/>; anything unreadable is an empty list.</summary>
    /// <param name="json">The stored value.</param>
    /// <returns>The folders.</returns>
    internal static IReadOnlyList<string> DeserializeList(string? json) => TryDeserializeList(json, out var folders) ? folders : [];

    /// <summary>Parses a value written by <see cref="SerializeList"/>.</summary>
    /// <param name="json">The stored value; empty or missing is an empty list.</param>
    /// <param name="folders">The folders; empty when the value is damaged.</param>
    /// <returns><see langword="false"/> when the value is present but is not a JSON array of strings.</returns>
    internal static bool TryDeserializeList(string? json, out IReadOnlyList<string> folders)
    {
        folders = [];
        if (string.IsNullOrWhiteSpace(json))
        {
            return true;
        }

        try
        {
            folders = JsonSerializer.Deserialize(json, AppSettingsDbJsonContext.Default.StringArray) ?? [];
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// Imports the old JSON files once: inside one immediate transaction (so two processes never both import), skipped when the marker is set,
    /// never overwriting a value the database already has. After the commit the old files are renamed with <see cref="LegacySettingsFiles.ImportedSuffix"/>;
    /// a failed rename is only logged, because the marker already stops a second import.
    /// </summary>
    private async Task ImportLegacyAsync(SqliteConnection connection, LegacySettingsFiles legacy, CancellationToken cancellationToken)
    {
        var imported = new List<string>();
        _legacyReadFailedTransiently = false;
        var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            var command = connection.CreateCommand();
            await using (command.ConfigureAwait(false))
            {
                command.Transaction = transaction;
                command.CommandText = "SELECT 1 FROM setting WHERE key = $key;";
                command.Parameters.AddWithValue("$key", AppSettingKeys.LegacyImported);
                if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null)
                {
                    return;
                }
            }

            if (legacy.AppSettingsJson is { } appSettings && await TryReadAsync(() => ReadLegacyRecentAsync(appSettings, cancellationToken), appSettings).ConfigureAwait(false) is { } recent)
            {
                imported.Add(appSettings);
                await ExecuteAsync(connection, transaction, InsertIfMissingSql, cancellationToken, ("$key", AppSettingKeys.RecentProjects), ("$value", SerializeList(recent))).ConfigureAwait(false);
                if (recent.Count > 0)
                {
                    await ExecuteAsync(connection, transaction, InsertIfMissingSql, cancellationToken, ("$key", AppSettingKeys.LastProject), ("$value", recent[0])).ConfigureAwait(false);
                }
            }

            if (legacy.ModelsPageJson is { } modelsPage && await TryReadAsync(() => ReadLegacyFlagAsync(modelsPage, cancellationToken), modelsPage).ConfigureAwait(false) is { } dismissed)
            {
                imported.Add(modelsPage);
                await ExecuteAsync(connection, transaction, InsertIfMissingSql, cancellationToken, ("$key", AppSettingKeys.FirstRunPromptDismissed), ("$value", dismissed.Value ? "true" : "false")).ConfigureAwait(false);
            }

            // A file that was locked or not readable (antivirus, an old build still running) is tried again at the next start: no marker.
            // A corrupt file (JSON error) is final. Values already imported are never overwritten by the retry.
            if (!_legacyReadFailedTransiently)
            {
                var now = _timeProvider.GetUtcNow().ToString("O", CultureInfo.InvariantCulture);
                await ExecuteAsync(connection, transaction, UpsertSql, cancellationToken, ("$key", AppSettingKeys.LegacyImported), ("$value", now)).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        foreach (var file in imported)
        {
            try
            {
                File.Move(file, file + LegacySettingsFiles.ImportedSuffix, overwrite: true);
                LogImported(_logger, file, DatabasePath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LogRenameFailed(_logger, ex, file);
            }
        }
    }

    private static async Task<Box<bool>?> ReadLegacyFlagAsync(string path, CancellationToken cancellationToken) =>
        await ReadLegacyDismissedAsync(path, cancellationToken).ConfigureAwait(false) is { } value ? new Box<bool>(value) : null;

    /// <summary>Reads an old file; an unreadable or corrupt file is logged and skipped (treated as missing). An unreadable one sets <see cref="_legacyReadFailedTransiently"/>.</summary>
    private async Task<T?> TryReadAsync<T>(Func<Task<T?>> read, string path)
        where T : class
    {
        try
        {
            return await read().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _legacyReadFailedTransiently = true;
            LogLegacyUnreadable(_logger, ex, path);
            return null;
        }
        catch (JsonException ex)
        {
            LogLegacyUnreadable(_logger, ex, path);
            return null;
        }
    }

    private async Task<long> ScalarAsync(string sql, CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken).ConfigureAwait(false);
        var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = connection.CreateCommand();
            await using (command.ConfigureAwait(false))
            {
                command.CommandText = sql;
                return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
            }
        }
    }

    private static async Task ExecuteAsync(SqliteConnection connection, SqliteTransaction? transaction, string sql, CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        var command = connection.CreateCommand();
        await using (command.ConfigureAwait(false))
        {
            command.Transaction = transaction;
            command.CommandText = sql;
            foreach (var (name, value) in parameters)
            {
                command.Parameters.AddWithValue(name, value);
            }

            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var connection = new SqliteConnection(_connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            // The app and other tools may write at once: wait for another writer's lock instead of failing with SQLITE_BUSY.
            await ExecuteAsync(connection, null, $"PRAGMA busy_timeout = {BusyTimeoutMilliseconds};", cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    [LoggerMessage(EventId = 440, Level = LogLevel.Information, Message = "Imported the old settings file {Path} into {Database}")]
    private static partial void LogImported(ILogger logger, string path, string database);

    [LoggerMessage(EventId = 441, Level = LogLevel.Warning, Message = "The old settings file {Path} was imported but could not be renamed")]
    private static partial void LogRenameFailed(ILogger logger, Exception exception, string path);

    [LoggerMessage(EventId = 442, Level = LogLevel.Warning, Message = "The old settings file {Path} cannot be read; it is not imported")]
    private static partial void LogLegacyUnreadable(ILogger logger, Exception exception, string path);

    /// <summary>A reference wrapper, so a value-type result fits <see cref="TryReadAsync{T}"/>.</summary>
    private sealed record Box<T>(T Value);
}

/// <summary>Source-generated JSON for the values of <see cref="AppSettingsDatabase"/>.</summary>
[JsonSerializable(typeof(string[]))]
internal sealed partial class AppSettingsDbJsonContext : JsonSerializerContext;
