using AetheriumForge.App.Pages.Compare;
using AetheriumForge.App.Pages.Rules;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace AetheriumForge.App.Pages.Style;

/// <summary>
/// View for <see cref="StyleWorkspaceViewModel"/>. Code-behind only handles pointer gestures bindings cannot express: dragging a group's
/// handle to reorder it, and in the preview viewport dragging the split line, panning, zooming with the mouse wheel and the preview keys
/// (<see cref="PreviewKeys"/>: arrows pan, <c>+</c>/<c>-</c> zoom, <c>[</c>/<c>]</c> move the split) while the viewport has the focus.
/// </summary>
public sealed partial class StyleWorkspaceView : UserControl
{
    // Matches the 28 px grab area around the split line in the view (14 px each side).
    private const double SplitGrabDistance = 14;

    private DragMode _drag;
    private Point _lastPointer;
    private RuleGroupViewModel? _draggedGroup;

    /// <summary>Initializes a new instance of the <see cref="StyleWorkspaceView"/> class.</summary>
    public StyleWorkspaceView()
    {
        InitializeComponent();
        Viewport.PointerPressed += OnViewportPointerPressed;
        Viewport.PointerMoved += OnViewportPointerMoved;
        Viewport.PointerReleased += OnViewportPointerReleased;
        Viewport.PointerCaptureLost += (_, _) => _drag = DragMode.None;
        Viewport.PointerWheelChanged += OnViewportPointerWheelChanged;
        Viewport.KeyDown += OnViewportKeyDown;
        Viewport.SizeChanged += (_, args) =>
        {
            if (Preview is { } preview)
            {
                preview.ViewportWidth = args.NewSize.Width;
                preview.ViewportHeight = args.NewSize.Height;
            }
        };

        GroupsList.AddHandler(PointerMovedEvent, OnGroupsPointerMoved, RoutingStrategies.Tunnel);
        GroupsList.AddHandler(PointerReleasedEvent, OnGroupsPointerReleased, RoutingStrategies.Tunnel);
        GroupsList.PointerCaptureLost += (_, _) => _draggedGroup = null;
    }

    private enum DragMode
    {
        None,
        Split,
        Pan,
    }

    private StyleWorkspaceViewModel? ViewModel => DataContext as StyleWorkspaceViewModel;

    private CompareViewModel? Preview => ViewModel?.Compare;

    /// <inheritdoc />
    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        if (Preview is { } preview)
        {
            preview.ViewportWidth = Viewport.Bounds.Width;
            preview.ViewportHeight = Viewport.Bounds.Height;
            _ = LoadPreviewAsync(preview);
        }
    }

    /// <summary>Loads the groups on the first visit, then shows a sample so the preview never opens empty.</summary>
    private static async Task LoadPreviewAsync(CompareViewModel preview)
    {
        if (preview.Groups.Count == 0)
        {
            await preview.RefreshAsync();
        }

        await preview.EnsureSampleAsync();
    }

    private void OnSliderDoubleTapped(object? sender, TappedEventArgs e)
    {
        // Double-clicking a slider is a shortcut for its reset button.
        if (sender is Slider { DataContext: LookControlViewModel row } && row.ResetCommand.CanExecute(null))
        {
            row.ResetCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnDragHandlePressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: RuleGroupViewModel group } || !e.GetCurrentPoint(GroupsList).Properties.IsLeftButtonPressed)
        {
            return;
        }

        _draggedGroup = group;
        if (ViewModel is { } viewModel)
        {
            viewModel.Rules.SelectedGroup = group;
        }

        e.Pointer.Capture(GroupsList);
        e.Handled = true;
    }

    private void OnGroupsPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_draggedGroup is null || ViewModel is not { } viewModel)
        {
            return;
        }

        var from = viewModel.Rules.Groups.IndexOf(_draggedGroup);
        var to = IndexAt(e.GetPosition(GroupsList).Y);
        if (from >= 0 && to >= 0 && to != from)
        {
            viewModel.MoveGroup(from, to);
        }

        e.Handled = true;
    }

    private void OnGroupsPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_draggedGroup is null)
        {
            return;
        }

        _draggedGroup = null;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    /// <summary>Finds the list row under a y position in the list's coordinates (the last row below the end, the first above the top).</summary>
    private int IndexAt(double y)
    {
        var count = GroupsList.ItemCount;
        for (var index = 0; index < count; index++)
        {
            if (GroupsList.ContainerFromIndex(index) is not { } container || container.TranslatePoint(default, GroupsList) is not { } top)
            {
                continue;
            }

            if (y < top.Y + container.Bounds.Height)
            {
                return index;
            }
        }

        return count - 1;
    }

    private void OnViewportPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (Preview is not { } preview || !e.GetCurrentPoint(Viewport).Properties.IsLeftButtonPressed)
        {
            return;
        }

        var onStage = e.GetPosition(Stage);
        _drag = Math.Abs(onStage.X - preview.SplitOffset) <= SplitGrabDistance ? DragMode.Split : DragMode.Pan;
        _lastPointer = e.GetPosition(Viewport);
        Viewport.Focus(NavigationMethod.Pointer);
        e.Pointer.Capture(Viewport);
        e.Handled = true;
    }

    private void OnViewportPointerMoved(object? sender, PointerEventArgs e)
    {
        if (Preview is not { } preview || _drag == DragMode.None)
        {
            return;
        }

        if (_drag == DragMode.Split)
        {
            preview.SetSplitFromOffset(e.GetPosition(Stage).X);
        }
        else
        {
            var position = e.GetPosition(Viewport);
            preview.PanBy(position.X - _lastPointer.X, position.Y - _lastPointer.Y);
            _lastPointer = position;
        }

        e.Handled = true;
    }

    private void OnViewportPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        _drag = DragMode.None;
        e.Pointer.Capture(null);
    }

    private void OnViewportKeyDown(object? sender, KeyEventArgs e)
    {
        if (Preview is { } preview && preview.HandlePreviewKey(PreviewKeys.From(e.Key, e.KeyModifiers)))
        {
            e.Handled = true;
        }
    }

    private void OnViewportPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (Preview is not { } preview)
        {
            return;
        }

        if (e.Delta.Y > 0)
        {
            preview.ZoomIn();
        }
        else if (e.Delta.Y < 0)
        {
            preview.ZoomOut();
        }

        e.Handled = true;
    }
}
