using Avalonia;
using Avalonia.Styling;
using Avalonia.Threading;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AetheriumForge.App.Services;

/// <summary>The user's theme choice (IMPLEMENTATION_GUIDE §14 "Theme").</summary>
public enum ThemePreference
{
    /// <summary>Follow the OS (the default).</summary>
    System,

    /// <summary>Always light.</summary>
    Light,

    /// <summary>Always dark.</summary>
    Dark,
}

/// <summary>Converts <see cref="ThemePreference"/> to its stored form and to an Avalonia <see cref="ThemeVariant"/>.</summary>
public static class ThemePreferences
{
    /// <summary>Parses a stored value; anything unknown or missing is <see cref="ThemePreference.System"/>.</summary>
    /// <param name="value">The stored value.</param>
    /// <returns>The preference.</returns>
    public static ThemePreference Parse(string? value) =>
        Enum.TryParse<ThemePreference>(value, ignoreCase: true, out var preference) && Enum.IsDefined(preference) ? preference : ThemePreference.System;

    /// <summary>Gets the stored form of a preference.</summary>
    /// <param name="preference">The preference.</param>
    /// <returns>The value to store.</returns>
    public static string ToStorage(ThemePreference preference) => preference.ToString();

    /// <summary>Gets the variant to request: <see cref="ThemeVariant.Default"/> follows the OS.</summary>
    /// <param name="preference">The preference.</param>
    /// <returns>The variant for <c>Application.RequestedThemeVariant</c>.</returns>
    public static ThemeVariant ToVariant(ThemePreference preference) => preference switch
    {
        ThemePreference.Light => ThemeVariant.Light,
        ThemePreference.Dark => ThemeVariant.Dark,
        _ => ThemeVariant.Default,
    };
}

/// <summary>The theme switch: the stored preference, applied live.</summary>
public interface IThemeService
{
    /// <summary>Raised on the caller's thread after <see cref="Current"/> changed.</summary>
    event EventHandler? Changed;

    /// <summary>Gets the current preference.</summary>
    ThemePreference Current { get; }

    /// <summary>Reads the stored preference (does not apply it; call <see cref="ApplyCurrent"/> on the UI thread).</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>A task that completes when <see cref="Current"/> holds the stored preference.</returns>
    Task LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>Applies <see cref="Current"/> to the app.</summary>
    void ApplyCurrent();

    /// <summary>Applies a preference at once and stores it. A failed write keeps the applied theme for this session.</summary>
    /// <param name="preference">The preference.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when the preference is stored.</returns>
    Task SetAsync(ThemePreference preference, CancellationToken cancellationToken = default);
}

/// <summary>
/// <see cref="IThemeService"/> backed by <see cref="AppSettingKeys.Theme"/> in the app settings database; applies through
/// <c>Application.RequestedThemeVariant</c>, so every <c>DynamicResource</c> brush switches without a restart.
/// </summary>
public sealed partial class ThemeService : IThemeService
{
    private readonly IAppSettingsDatabase _database;
    private readonly Action<ThemeVariant> _apply;
    private readonly ILogger _logger;

    /// <summary>Initializes a new instance of the <see cref="ThemeService"/> class.</summary>
    /// <param name="database">The app settings database.</param>
    /// <param name="apply">Applies a variant; <see langword="null"/> sets <c>Application.Current.RequestedThemeVariant</c> on the UI thread.</param>
    /// <param name="logger">Receives read and write failures.</param>
    public ThemeService(IAppSettingsDatabase database, Action<ThemeVariant>? apply = null, ILogger<ThemeService>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        _database = database;
        _apply = apply ?? ApplyToApplication;
        _logger = logger ?? (ILogger)NullLogger.Instance;
    }

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public ThemePreference Current { get; private set; } = ThemePreference.System;

    /// <inheritdoc />
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            Current = ThemePreferences.Parse(await _database.GetAsync(AppSettingKeys.Theme, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            LogReadFailed(_logger, ex, _database.DatabasePath);
            Current = ThemePreference.System;
        }
    }

    /// <inheritdoc />
    public void ApplyCurrent() => _apply(ThemePreferences.ToVariant(Current));

    /// <inheritdoc />
    public async Task SetAsync(ThemePreference preference, CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(preference))
        {
            throw new ArgumentOutOfRangeException(nameof(preference), preference, "Unknown theme.");
        }

        if (preference != Current)
        {
            Current = preference;
            ApplyCurrent();
            Changed?.Invoke(this, EventArgs.Empty);
        }

        try
        {
            await _database.SetAsync(new Dictionary<string, string?> { [AppSettingKeys.Theme] = ThemePreferences.ToStorage(preference) }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            LogWriteFailed(_logger, ex, _database.DatabasePath);
        }
    }

    private static void ApplyToApplication(ThemeVariant variant)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            Set(variant);
        }
        else
        {
            Dispatcher.UIThread.Post(() => Set(variant));
        }

        static void Set(ThemeVariant variant)
        {
            if (Application.Current is { } app)
            {
                app.RequestedThemeVariant = variant;
            }
        }
    }

    [LoggerMessage(EventId = 450, Level = LogLevel.Warning, Message = "Reading the theme from {Path} failed; following the OS")]
    private static partial void LogReadFailed(ILogger logger, Exception exception, string path);

    [LoggerMessage(EventId = 451, Level = LogLevel.Warning, Message = "Saving the theme to {Path} failed; it applies to this session only")]
    private static partial void LogWriteFailed(ILogger logger, Exception exception, string path);
}
