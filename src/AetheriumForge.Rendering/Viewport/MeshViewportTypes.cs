namespace AetheriumForge.Rendering.Viewport;

/// <summary>
/// What the viewport shows instead of the lit result (for checking inputs).
/// </summary>
public enum MeshDebugView
{
    /// <summary>The lit result.</summary>
    Lit = 0,

    /// <summary>World-space shading normals as colours.</summary>
    Normals = 1,

    /// <summary>Unlit diffuse.</summary>
    Albedo = 2,

    /// <summary>The specular mask (normal map alpha × specular strength).</summary>
    SpecularMask = 3,
}

/// <summary>
/// Render statistics, reported about twice a second.
/// </summary>
/// <param name="FramesPerSecond">Rendered frames per second over the window (0 when idle, since frames are only drawn on change).</param>
/// <param name="AverageFrameMilliseconds">Average time spent in the render callback per frame; includes the GPU (glFinish) when continuous rendering is on.</param>
/// <param name="TriangleCount">Triangles drawn per frame.</param>
public sealed record MeshViewportStats(double FramesPerSecond, double AverageFrameMilliseconds, int TriangleCount);
