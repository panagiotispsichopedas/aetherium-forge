using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AetheriumForge.App.Pages.Package;

/// <summary>
/// Desktop <see cref="IPackagePageServices"/>: Explorer through <c>explorer.exe</c> and the close-during-build question as a small modal
/// dialog on the main window. "Keep building" is the default and the cancel answer; "Cancel build and close" is never the accent.
/// </summary>
/// <param name="logger">Logger.</param>
public sealed partial class AvaloniaPackagePageServices(ILogger<AvaloniaPackagePageServices>? logger = null) : IPackagePageServices
{
    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;

    private static Window? MainWindow => (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

    /// <inheritdoc />
    public void OpenFolder(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        StartExplorer($"\"{folder}\"");
    }

    /// <inheritdoc />
    public void ShowInFolder(string file)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(file);
        StartExplorer(File.Exists(file) ? $"/select,\"{file}\"" : $"\"{Path.GetDirectoryName(file)}\"");
    }

    /// <inheritdoc />
    public async Task<bool> ConfirmCloseDuringBuildAsync()
    {
        var owner = MainWindow;
        if (owner is null || !owner.IsVisible)
        {
            return true;
        }

        var close = false;
        var dialog = new Window
        {
            Title = "Package build running",
            Width = 460,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var keep = new Button { Content = "Keep building", IsDefault = true, IsCancel = true, MinWidth = 110 };
        var stop = new Button { Content = "Cancel build and close", MinWidth = 110 };
        stop.Classes.Add("danger");
        keep.Click += (_, _) => dialog.Close();
        stop.Click += (_, _) =>
        {
            close = true;
            dialog.Close();
        };

        dialog.Content = new StackPanel
        {
            Margin = new Thickness(24),
            Spacing = 16,
            Children =
            {
                new TextBlock
                {
                    Text = "A package build is running. Closing cancels it; no partial package is left behind, and you can build again later.",
                    TextWrapping = TextWrapping.Wrap,
                },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { stop, keep },
                },
            },
        };

        await dialog.ShowDialog(owner).ConfigureAwait(true);
        return close;
    }

    private void StartExplorer(string arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("explorer.exe", arguments) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            LogExplorerFailed(_logger, ex, arguments);
        }
    }

    [LoggerMessage(EventId = 506, Level = LogLevel.Warning, Message = "Opening Explorer with {Arguments} failed")]
    private static partial void LogExplorerFailed(ILogger logger, Exception exception, string arguments);
}
