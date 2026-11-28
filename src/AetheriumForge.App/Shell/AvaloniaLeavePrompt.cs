using AetheriumForge.App.Services;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;

namespace AetheriumForge.App.Shell;

/// <summary>
/// Desktop <see cref="ILeavePrompt"/>: a small modal dialog on the main window. "Stay" is the default and the cancel answer; the
/// destructive "Discard changes" is never the accent.
/// </summary>
public sealed class AvaloniaLeavePrompt : ILeavePrompt
{
    private static Window? MainWindow => (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

    /// <inheritdoc />
    public async Task<LeaveChoice> AskAsync(string stepTitle, IReadOnlyList<string> descriptions)
    {
        ArgumentNullException.ThrowIfNull(descriptions);

        var owner = MainWindow;
        if (owner is null || !owner.IsVisible)
        {
            return LeaveChoice.Stay;
        }

        var choice = LeaveChoice.Stay;
        var dialog = new Window
        {
            Title = "Unsaved changes",
            Width = 460,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var stay = new Button { Content = "Stay", IsDefault = true, IsCancel = true, MinWidth = 90 };
        var keep = new Button { Content = "Leave, keep edits", MinWidth = 90 };
        var discard = new Button { Content = "Discard changes", MinWidth = 90 };
        discard.Classes.Add("danger");
        stay.Click += (_, _) => dialog.Close();
        keep.Click += (_, _) =>
        {
            choice = LeaveChoice.KeepAndLeave;
            dialog.Close();
        };
        discard.Click += (_, _) =>
        {
            choice = LeaveChoice.DiscardAndLeave;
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
                new TextBlock
                {
                    Text = $"{stepTitle} has changes that are not applied. Kept edits stay unsaved in this session; opening or rescanning a project drops them.",
                    TextWrapping = TextWrapping.Wrap,
                },
                list,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { discard, keep, stay },
                },
            },
        };

        await dialog.ShowDialog(owner).ConfigureAwait(true);
        return choice;
    }
}
