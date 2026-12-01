using System.Numerics;
using AetheriumForge.Rendering.Cameras;

namespace AetheriumForge.Rendering.Lighting;

/// <summary>
/// The lighting of one frame, resolved from a <see cref="LightRig"/>, the camera and the mesh bounds: world-space light vectors and
/// radiances, ready for the shader. The viewport computes it once per frame and draws both halves of the before/after split with it,
/// so the comparison is always fair: only the textures differ between the halves.
/// </summary>
/// <param name="KeyDirection">Unit vector towards the key light (world space).</param>
/// <param name="KeyRadiance">Key colour × intensity (linear).</param>
/// <param name="SkyColor">Ambient sky colour × intensity.</param>
/// <param name="GroundColor">Ambient ground colour × intensity.</param>
/// <param name="TorchPosition">Torch position (world space).</param>
/// <param name="TorchRadiance">Torch colour × intensity, zero when off.</param>
/// <param name="TorchRadius">Torch falloff radius in world units.</param>
/// <param name="Exposure">Linear exposure multiplier.</param>
/// <param name="SpecularScale">1 with specular on, 0 with it off.</param>
/// <param name="NormalStrength">Normal-map strength multiplier.</param>
public readonly record struct SceneLighting(
    Vector3 KeyDirection,
    Vector3 KeyRadiance,
    Vector3 SkyColor,
    Vector3 GroundColor,
    Vector3 TorchPosition,
    Vector3 TorchRadiance,
    float TorchRadius,
    float Exposure,
    float SpecularScale,
    float NormalStrength)
{
    /// <summary>Gets the key azimuth offset that "light follows camera" adds for a camera yaw.</summary>
    /// <param name="rig">The rig.</param>
    /// <param name="cameraYawDegrees">The camera yaw.</param>
    /// <returns>The offset in degrees (0 when the light does not follow the camera).</returns>
    public static float FollowOffset(LightRig rig, float cameraYawDegrees)
    {
        ArgumentNullException.ThrowIfNull(rig);

        return rig.LightFollowsCamera ? cameraYawDegrees - OrbitCamera.DefaultYaw : 0f;
    }

    /// <summary>Resolves a rig for a frame.</summary>
    /// <param name="rig">The rig.</param>
    /// <param name="cameraYawDegrees">The camera yaw (for "light follows camera").</param>
    /// <param name="meshCenter">Mesh bounding-box centre.</param>
    /// <param name="meshRadius">Mesh bounding radius.</param>
    /// <returns>The frame's lighting.</returns>
    public static SceneLighting Resolve(LightRig rig, float cameraYawDegrees, Vector3 meshCenter, float meshRadius)
    {
        ArgumentNullException.ThrowIfNull(rig);

        return new SceneLighting(
            rig.Key.GetDirection(FollowOffset(rig, cameraYawDegrees)),
            rig.Key.Radiance,
            rig.Ambient.SkyColor * rig.Ambient.Intensity,
            rig.Ambient.GroundColor * rig.Ambient.Intensity,
            rig.Torch.GetPosition(meshCenter, meshRadius),
            rig.Torch.Radiance,
            rig.Torch.Radius * meshRadius,
            MathF.Pow(2f, rig.ExposureStops),
            rig.SpecularEnabled ? 1f : 0f,
            rig.NormalStrength);
    }

    /// <summary>Gets the background gradient colours (sRGB, 0..1) for a rig: bottom then top.</summary>
    /// <param name="rig">The rig.</param>
    /// <returns>The two colours (equal for the flat backgrounds).</returns>
    public static (Vector3 Bottom, Vector3 Top) BackgroundColors(LightRig rig)
    {
        ArgumentNullException.ThrowIfNull(rig);

        switch (rig.Background)
        {
            case PreviewBackground.Dark:
                var dark = new Vector3(0.11f, 0.115f, 0.13f);
                return (dark, dark);
            case PreviewBackground.SkyGradient:
                return (Encode(Hue(rig.Ambient.GroundColor) * 0.3f), Encode(Hue(rig.Ambient.SkyColor) * 0.75f));
            case PreviewBackground.NeutralGrey:
            default:
                var grey = new Vector3(0.38f, 0.38f, 0.385f);
                return (grey, grey);
        }
    }

    private static Vector3 Hue(Vector3 color)
    {
        var max = MathF.Max(color.X, MathF.Max(color.Y, color.Z));
        return max > 1e-4f ? color / max : new Vector3(0.5f);
    }

    private static Vector3 Encode(Vector3 linear) =>
        new(MathF.Pow(Math.Clamp(linear.X, 0f, 1f), 1f / 2.2f), MathF.Pow(Math.Clamp(linear.Y, 0f, 1f), 1f / 2.2f), MathF.Pow(Math.Clamp(linear.Z, 0f, 1f), 1f / 2.2f));
}
