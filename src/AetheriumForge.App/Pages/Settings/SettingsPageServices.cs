using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AetheriumForge.App.Pages.Settings;

/// <summary>The pickers and shell actions of the Settings page; a seam so the page is unit-testable.</summary>
public interface ISettingsPageServices
{
    /// <summary>Lets the user pick <c>texconv.exe</c>.</summary>
    /// <param name="startFolder">Where the picker opens, or <see langword="null"/>.</param>
    /// <returns>The picked file, or <see langword="null"/> when cancelled.</returns>
    Task<string?> PickTexconvAsync(string? startFolder);

    /// <summary>Lets the user pick the models folder.</summary>
    /// <param name="startFolder">Where the picker opens, or <see langword="null"/>.</param>
    /// <returns>The picked folder, or <see langword="null"/> when cancelled.</returns>
    Task<string?> PickModelsFolderAsync(string? startFolder);

    /// <summary>Opens a folder in File Explorer (creating it when missing).</summary>
    /// <param name="folder">The folder.</param>
    /// <returns><see langword="null"/> when it opened, else why not.</returns>
    string? OpenFolder(string folder);
}

/// <summary><see cref="ISettingsPageServices"/> on the main window's storage provider and File Explorer.</summary>
/// <param name="logger">Logs failures to open a folder.</param>
public sealed partial class AvaloniaSettingsPageServices(ILogger<AvaloniaSettingsPageServices>? logger = null) : ISettingsPageServices
{
    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;

    /// <inheritdoc />
    public async Task<string?> PickTexconvAsync(string? startFolder)
    {
        var provider = MainWindow().StorageProvider;
        var options = new FilePickerOpenOptions
        {
            Title = "Pick texconv.exe",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("texconv") { Patterns = ["texconv.exe"] }],
        };
        if (!string.IsNullOrWhiteSpace(startFolder) && Directory.Exists(startFolder))
        {
            options.SuggestedStartLocation = await provider.TryGetFolderFromPathAsync(startFolder);
        }

        var files = await provider.OpenFilePickerAsync(options);
        return files.Count == 1 ? files[0].TryGetLocalPath() : null;
    }

    /// <inheritdoc />
    public async Task<string?> PickModelsFolderAsync(string? startFolder)
    {
        var provider = MainWindow().StorageProvider;
        var options = new FolderPickerOpenOptions { Title = "Pick the models folder", AllowMultiple = false };
        if (!string.IsNullOrWhiteSpace(startFolder) && Directory.Exists(startFolder))
        {
            options.SuggestedStartLocation = await provider.TryGetFolderFromPathAsync(startFolder);
        }

        var folders = await provider.OpenFolderPickerAsync(options);
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    /// <inheritdoc />
    public string? OpenFolder(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        try
        {
            Directory.CreateDirectory(folder);
            using var process = Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { folder }, UseShellExecute = false });
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            LogOpenFailed(_logger, ex, folder);
            return $"The folder could not be opened: {ex.Message}";
        }
    }

    private static Window MainWindow() =>
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow
        ?? throw new InvalidOperationException("The main window is not open.");

    [LoggerMessage(EventId = 470, Level = LogLevel.Warning, Message = "Opening the folder {Folder} failed")]
    private static partial void LogOpenFailed(ILogger logger, Exception exception, string folder);
}
