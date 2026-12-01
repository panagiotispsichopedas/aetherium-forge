using System.Globalization;
using System.Text;
using AetheriumForge.App.Pages.Style;
using AetheriumForge.Rendering.Viewport;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace AetheriumForge.App.Dev;

/// <summary>
/// Drives mouse input into the Style page's 3D view the way the mouse device does after the platform layer: the window's hit test picks
/// the element under the point, pointer events are raised on it (or on the element that captured the pointer) and bubble up, and reports what each gesture changed: drag turns the object, Ctrl+drag orbits, Shift+drag pans, the wheel zooms,
/// a double-click frames and a drag on the split line moves the split. Part of <c>--capture-style</c>.
/// </summary>
internal static class StyleInputCheck
{
    private static readonly Pointer Mouse = new(Pointer.GetNextFreeId(), PointerType.Mouse, isPrimary: true);
    private static ulong _time = 1;

    /// <summary>Runs the gestures and appends the results to the report.</summary>
    /// <param name="window">The main window.</param>
    /// <param name="viewport">The Style page's 3D viewport.</param>
    /// <param name="workspace">The Style workspace.</param>
    /// <param name="report">The report.</param>
    /// <returns>A task that completes when every gesture ran.</returns>
    public static async Task RunAsync(Window window, MeshViewport viewport, StyleWorkspaceViewModel workspace, StringBuilder report)
    {
        report.AppendLine().AppendLine("== mouse input (window hit test + routed pointer events)");
        var size = viewport.Bounds.Size;
        var start = ToWindow(viewport, window, new Point(size.Width * 0.3, size.Height * 0.5));
        var end = start + new Point(120, 40);
        report.AppendLine(CultureInfo.InvariantCulture, $"Hit test at the drag start: {Describe(window.InputHitTest(start))}");

        var rotation = viewport.ModelRotation;
        await DragAsync(window, start, end, KeyModifiers.None).ConfigureAwait(true);
        report.AppendLine(CultureInfo.InvariantCulture, $"Left drag (turn object): rotation {(viewport.ModelRotation != rotation ? "CHANGED" : "UNCHANGED")} ({viewport.ModelRotation})");

        var yaw = viewport.Camera.Yaw;
        await DragAsync(window, start, end, KeyModifiers.Control).ConfigureAwait(true);
        report.AppendLine(CultureInfo.InvariantCulture, $"Ctrl+drag (orbit): camera yaw {yaw:0.0} -> {viewport.Camera.Yaw:0.0}");

        var target = viewport.Camera.Target;
        await DragAsync(window, start, end, KeyModifiers.Shift).ConfigureAwait(true);
        report.AppendLine(CultureInfo.InvariantCulture, $"Shift+drag (pan): target {(viewport.Camera.Target != target ? "CHANGED" : "UNCHANGED")}");

        var distance = viewport.Camera.Distance;
        var wheelTarget = Target(window, start);
        wheelTarget.RaiseEvent(new PointerWheelEventArgs(wheelTarget, Mouse, window, start, _time++, Properties(PointerUpdateKind.Other, false), KeyModifiers.None, new Vector(0, 2)));
        await Task.Delay(100).ConfigureAwait(true);
        report.AppendLine(CultureInfo.InvariantCulture, $"Wheel up (zoom): distance {distance:0.00} -> {viewport.Camera.Distance:0.00}");

        distance = viewport.Camera.Distance;
        for (var click = 1; click <= 2; click++)
        {
            Press(window, start, KeyModifiers.None, click);
            Release(window, start, KeyModifiers.None);
        }

        await Task.Delay(100).ConfigureAwait(true);
        report.AppendLine(CultureInfo.InvariantCulture, $"Double-click (frame): distance {distance:0.00} -> {viewport.Camera.Distance:0.00}");

        var split = workspace.Compare.Split;
        var line = ToWindow(viewport, window, new Point(size.Width * viewport.SplitPosition, size.Height * 0.5));
        report.AppendLine(CultureInfo.InvariantCulture, $"Hit test on the split line: {Describe(window.InputHitTest(line))}");
        await DragAsync(window, line, line + new Point(-size.Width * 0.2, 0), KeyModifiers.None).ConfigureAwait(true);
        report.AppendLine(CultureInfo.InvariantCulture, $"Split-line drag: split {split:0.00} -> {workspace.Compare.Split:0.00} (viewport {viewport.SplitPosition:0.00})");
        workspace.Compare.Split = 0.5;
    }

    private static async Task DragAsync(Window window, Point from, Point to, KeyModifiers modifiers)
    {
        Press(window, from, modifiers, 1);
        for (var step = 1; step <= 8; step++)
        {
            var point = from + ((to - from) * (step / 8.0));
            var target = Target(window, point);
            target.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, target, Mouse, window, point, _time++, Properties(PointerUpdateKind.Other, true), modifiers));
        }

        Release(window, to, modifiers);
        _time += 1000;
        await Task.Delay(150).ConfigureAwait(true);
    }

    private static void Press(Window window, Point point, KeyModifiers modifiers, int clickCount)
    {
        var target = Target(window, point);
        target.RaiseEvent(new PointerPressedEventArgs(target, Mouse, window, point, _time++, Properties(PointerUpdateKind.LeftButtonPressed, true), modifiers, clickCount));
    }

    private static void Release(Window window, Point point, KeyModifiers modifiers)
    {
        var target = Target(window, point);
        target.RaiseEvent(new PointerReleasedEventArgs(target, Mouse, window, point, _time++, Properties(PointerUpdateKind.LeftButtonReleased, false), modifiers, MouseButton.Left));
        Mouse.Capture(null);
    }

    /// <summary>The captured element, else the window's hit test at the point (as the mouse device routes).</summary>
    private static Interactive Target(Window window, Point point) =>
        Mouse.Captured as Interactive ?? window.InputHitTest(point) as Interactive ?? window;

    private static PointerPointProperties Properties(PointerUpdateKind kind, bool leftDown) =>
        new(leftDown ? RawInputModifiersLeft : default, kind);

    private static RawInputModifiers RawInputModifiersLeft => RawInputModifiers.LeftMouseButton;

    private static Point ToWindow(Visual visual, Window window, Point point) =>
        visual.TranslatePoint(point, window) ?? throw new InvalidOperationException("The viewport is not in the window.");

    private static string Describe(IInputElement? element)
    {
        if (element is not Visual visual)
        {
            return element?.GetType().Name ?? "(nothing)";
        }

        var chain = visual.GetSelfAndVisualAncestors().Take(4).Select(v => v is Control { Name: { } name } ? $"{v.GetType().Name}#{name}" : v.GetType().Name);
        return string.Join(" < ", chain);
    }
}
