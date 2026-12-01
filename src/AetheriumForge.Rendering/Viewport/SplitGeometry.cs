namespace AetheriumForge.Rendering.Viewport;

/// <summary>
/// Pure geometry of the before/after split line (hit-testing and dragging), kept out of the control for testing.
/// </summary>
public static class SplitGeometry
{
    /// <summary>Half-width of the grab area around the line, in device-independent pixels.</summary>
    public const double GrabHalfWidth = 12;

    /// <summary>Gets the line's x coordinate.</summary>
    /// <param name="position">Split position 0..1.</param>
    /// <param name="width">Control width.</param>
    /// <returns>The x coordinate.</returns>
    public static double LineX(double position, double width) => Math.Clamp(position, 0, 1) * width;

    /// <summary>Gets whether a point's x is inside the grab area.</summary>
    /// <param name="x">Pointer x.</param>
    /// <param name="position">Split position 0..1.</param>
    /// <param name="width">Control width.</param>
    /// <returns><see langword="true"/> when the line can be grabbed there.</returns>
    public static bool IsInGrabArea(double x, double position, double width) => Math.Abs(x - LineX(position, width)) <= GrabHalfWidth;

    /// <summary>Converts a pointer x to a split position.</summary>
    /// <param name="x">Pointer x (minus the grab offset).</param>
    /// <param name="width">Control width.</param>
    /// <returns>The position, clamped to 0..1.</returns>
    public static double PositionFromX(double x, double width) => width <= 0 ? 0.5 : Math.Clamp(x / width, 0, 1);
}
