using AetheriumForge.App.Services;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;

namespace AetheriumForge.App.Shell;

/// <summary>
/// Desktop <see cref="IDiscardPrompt"/>: a small modal dialog on the main window. "Keep editing" is the default and the cancel answer; the
/// destructive "Discard and …" is never the accent.
/// </summary>
public sealed class AvaloniaDiscardPrompt : IDiscardPrompt
{
    private static Window? MainWindow => (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

    /// <inheritdoc />
    public async Task<bool> AskDiscardAsync(string action, IReadOnlyList<string> descriptions)
    {
        ArgumentNullException.ThrowIfNull(descriptions);

        var owner = MainWindow;
        if (owner is null || !owner.IsVisible)
        {
            return false;
        }

        var discard = false;
        var dialog = new Window
        {
            Title = "Unsaved changes",
            Width = 460,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var keep = new Button { Content = "Keep editing", IsDefault = true, IsCancel = true, MinWidth = 110 };
        var drop = new Button { Content = $"Discard and {action}", MinWidth = 110 };
        drop.Classes.Add("danger");
        keep.Click += (_, _) => dialog.Close();
        drop.Click += (_, _) =>
        {
            discard = true;
            dialog.Close();
        };

        var list = new StackPanel { Spacing = 2 };
        foreach (var description in descriptions)
        {
            list.Children.Add(new TextBlock { Text = $"• {description}", TextWrapping = TextWrapping.Wrap });
        }

        dialog.Content = new StackPanel
        {
            Margin = new Thickness(24),
            Spacing = 16,
            Children =
            {
                new TextBlock { Text = $"Some changes are not applied. To {action}, they must be discarded; apply them in Style first to keep them.", TextWrapping = TextWrapping.Wrap },
                list,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { drop, keep },
                },
            },
        };

        await dialog.ShowDialog(owner).ConfigureAwait(true);
        return discard;
    }
}
