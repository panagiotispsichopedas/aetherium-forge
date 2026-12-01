using System.Numerics;
using AetheriumForge.Rendering.Textures;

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

/// <summary>
/// The before and after textures of one mesh part (index-aligned with <see cref="Core.Meshes.PreviewMesh.Parts"/>).
/// </summary>
/// <param name="Before">Textures left of the split.</param>
/// <param name="After">Textures right of the split.</param>
public sealed record PartTextureSets(PreviewTextureSet Before, PreviewTextureSet After);

/// <summary>
/// The camera and the effective light directions of the last frame, for the light gizmo and the corner indicator.
/// </summary>
/// <param name="CameraYawDegrees">The camera yaw.</param>
/// <param name="KeyAzimuthOffsetDegrees">What "light follows camera" adds to the key azimuth.</param>
/// <param name="KeyDirectionView">Unit vector towards the key light in view space (x right, y up, z towards the viewer).</param>
/// <param name="TorchDirectionView">Unit vector from the mesh centre towards the torch in view space.</param>
/// <param name="TorchEnabled">Whether the torch is on.</param>
public sealed record MeshViewState(float CameraYawDegrees, float KeyAzimuthOffsetDegrees, Vector3 KeyDirectionView, Vector3 TorchDirectionView, bool TorchEnabled);
