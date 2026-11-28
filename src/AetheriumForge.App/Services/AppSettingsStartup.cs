using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AetheriumForge.App.Services;

/// <summary>
/// Opens the app settings database at startup (schema and the one-time import of the old JSON files) and loads the theme, before the main
/// window is created, so the window opens in the chosen theme. The app then calls <see cref="IThemeService.ApplyCurrent"/> on the UI thread.
/// </summary>
/// <param name="database">The app settings database.</param>
/// <param name="theme">The theme service.</param>
/// <param name="logger">Logger.</param>
public sealed partial class AppSettingsStartup(AppSettingsDatabase database, IThemeService theme, ILogger<AppSettingsStartup> logger) : IHostedService
{
    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await database.InitializeAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            // Not fatal: every reader falls back to its default and logs again.
            LogInitFailed(logger, ex, database.DatabasePath);
        }

        await theme.LoadAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(EventId = 443, Level = LogLevel.Error, Message = "The app settings database {Path} could not be opened; using defaults")]
    private static partial void LogInitFailed(ILogger logger, Exception exception, string path);
}
