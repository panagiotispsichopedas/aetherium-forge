using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Threading;

namespace AetheriumForge.App.Pages.Forge;

/// <summary>
/// View for <see cref="ForgeWorkspaceViewModel"/>. Keeps the log tab scrolled to the newest line.
/// </summary>
public sealed partial class ForgeWorkspaceView : UserControl
{
    private ForgeWorkspaceViewModel? _viewModel;

    /// <summary>Initializes a new instance of the <see cref="ForgeWorkspaceView"/> class.</summary>
    public ForgeWorkspaceView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(DataContext as ForgeWorkspaceViewModel);
        DetachedFromVisualTree += (_, _) => Attach(null);
        AttachedToVisualTree += (_, _) => Attach(DataContext as ForgeWorkspaceViewModel);
    }

    private void Attach(ForgeWorkspaceViewModel? viewModel)
    {
        if (_viewModel is not null)
        {
            _viewModel.Run.LogLines.CollectionChanged -= OnLogChanged;
        }

        _viewModel = viewModel;
        if (_viewModel is not null)
        {
            _viewModel.Run.LogLines.CollectionChanged += OnLogChanged;
        }
    }

    private void OnLogChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Add || _viewModel is not { ShowLog: true, Run.LogLines.Count: > 0 } viewModel)
        {
            return;
        }

        // Scroll after layout so the new item has been realized; the list may have been trimmed or cleared by then.
        Dispatcher.UIThread.Post(
            () =>
            {
                var last = viewModel.Run.LogLines.Count - 1;
                if (last >= 0)
                {
                    LogList.ScrollIntoView(last);
                }
            },
            DispatcherPriority.Background);
    }
}
