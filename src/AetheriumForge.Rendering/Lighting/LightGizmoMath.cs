using System.Numerics;

namespace AetheriumForge.Rendering.Lighting;

/// <summary>
/// Maps between a light direction and a point on the light gizmo: an orthographic view of the upper hemisphere from straight above,
/// turned so that the top of the gizmo is the direction the camera looks. The centre is the zenith, the rim is the horizon, and the bottom
/// of the rim is behind the camera (front lighting).
/// </summary>
/// <remarks>
/// Points are in gizmo units: x to the right, y downwards (screen convention), the unit circle is the horizon. A point at radius r has
/// elevation <c>acos(r)</c>, so the gizmo looks like a lit sphere seen from above.
/// </remarks>
public static class LightGizmoMath
{
    /// <summary>Points closer to the centre than this keep the previous azimuth (the zenith has none).</summary>
    public const float CenterEpsilon = 1e-4f;

    /// <summary>Converts a light direction to a gizmo point.</summary>
    /// <param name="azimuthDegrees">Light azimuth in world space (0 = +X, 90 = +Y).</param>
    /// <param name="elevationDegrees">Light elevation; below the horizon is drawn on the rim.</param>
    /// <param name="viewYawDegrees">The camera's yaw (the azimuth it looks along).</param>
    /// <returns>The point (unit circle = horizon).</returns>
    public static Vector2 ToPoint(float azimuthDegrees, float elevationDegrees, float viewYawDegrees)
    {
        var relative = (azimuthDegrees - viewYawDegrees) * MathF.PI / 180f;
        var elevation = Math.Clamp(elevationDegrees, 0f, 90f) * MathF.PI / 180f;
        var r = MathF.Cos(elevation);

        // Screen right is the camera's right, screen up is the camera's forward (see the type remarks).
        return new Vector2(-r * MathF.Sin(relative), -r * MathF.Cos(relative));
    }

    /// <summary>Converts a gizmo point (from a click or drag) to a light direction.</summary>
    /// <param name="point">The point in gizmo units; points outside the unit circle are put on the horizon.</param>
    /// <param name="viewYawDegrees">The camera's yaw.</param>
    /// <param name="currentAzimuthDegrees">The azimuth to keep when the point is at the zenith.</param>
    /// <returns>The azimuth (-180..180) and elevation (0..90) in degrees.</returns>
    public static (float AzimuthDegrees, float ElevationDegrees) FromPoint(Vector2 point, float viewYawDegrees, float currentAzimuthDegrees)
    {
        var r = MathF.Min(point.Length(), 1f);
        var elevation = MathF.Acos(r) * 180f / MathF.PI;
        if (point.Length() < CenterEpsilon)
        {
            return (LightMath.WrapDegrees(currentAzimuthDegrees), 90f);
        }

        var relative = MathF.Atan2(-point.X, -point.Y) * 180f / MathF.PI;
        return (LightMath.WrapDegrees(viewYawDegrees + relative), elevation);
    }
}
