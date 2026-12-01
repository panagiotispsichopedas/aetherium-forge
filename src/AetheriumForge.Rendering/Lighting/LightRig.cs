using System.Numerics;

namespace AetheriumForge.Rendering.Lighting;

/// <summary>
/// The directional key light (the sun, the moon or a studio key).
/// </summary>
/// <param name="AzimuthDegrees">Direction around the up axis in degrees (0 = from +X, 90 = from +Y).</param>
/// <param name="ElevationDegrees">Height above the horizon in degrees (-90..90).</param>
/// <param name="Intensity">Intensity multiplier (linear).</param>
/// <param name="TemperatureKelvin">Colour temperature in Kelvin.</param>
public sealed record KeyLight(float AzimuthDegrees, float ElevationDegrees, float Intensity, float TemperatureKelvin)
{
    /// <summary>Gets the linear RGB colour times the intensity.</summary>
    public Vector3 Radiance => ColorTemperature.ToLinear(TemperatureKelvin) * Intensity;

    /// <summary>Gets the unit vector from the surface towards the light in world space (Z up).</summary>
    /// <param name="azimuthOffsetDegrees">Added to the azimuth (camera yaw when the light follows the camera, auto-orbit angle).</param>
    /// <returns>The direction.</returns>
    public Vector3 GetDirection(float azimuthOffsetDegrees = 0f) => LightMath.Direction(AzimuthDegrees + azimuthOffsetDegrees, ElevationDegrees);
}

/// <summary>
/// Hemisphere ambient: a sky colour from above blended to a ground colour from below.
/// </summary>
/// <param name="SkyColor">Sky colour (linear RGB).</param>
/// <param name="GroundColor">Ground colour (linear RGB).</param>
/// <param name="Intensity">Intensity multiplier.</param>
public sealed record HemisphereAmbient(Vector3 SkyColor, Vector3 GroundColor, float Intensity);

/// <summary>
/// The point light ("torch"). It orbits the mesh: its position and radius are in multiples of the mesh's bounding radius, so one rig
/// suits a dagger and a dragon. Light that skims across a surface shows its relief, which is why the torch matters for judging normal maps.
/// </summary>
/// <param name="Enabled">Whether the torch is on.</param>
/// <param name="OrbitAngleDegrees">Angle around the mesh's vertical axis (same convention as the key azimuth: 0 = +X, 90 = +Y).</param>
/// <param name="Height">Height above the mesh centre, in bounding radii.</param>
/// <param name="Distance">Horizontal distance from the mesh centre, in bounding radii.</param>
/// <param name="Color">Colour (linear RGB), used when <paramref name="UseTemperature"/> is off.</param>
/// <param name="TemperatureKelvin">Colour temperature, used when <paramref name="UseTemperature"/> is on.</param>
/// <param name="UseTemperature">Whether the colour comes from <paramref name="TemperatureKelvin"/> instead of <paramref name="Color"/>.</param>
/// <param name="Intensity">Intensity multiplier.</param>
/// <param name="Radius">Falloff radius in bounding radii; the light reaches zero there.</param>
public sealed record PointLight(
    bool Enabled,
    float OrbitAngleDegrees,
    float Height,
    float Distance,
    Vector3 Color,
    float TemperatureKelvin,
    bool UseTemperature,
    float Intensity,
    float Radius)
{
    /// <summary>Gets the linear colour (from the temperature or the RGB colour), without the intensity.</summary>
    public Vector3 LinearColor => UseTemperature ? ColorTemperature.ToLinear(TemperatureKelvin) : Color;

    /// <summary>Gets the colour times the intensity, or zero when the torch is off.</summary>
    public Vector3 Radiance => Enabled ? LinearColor * Intensity : Vector3.Zero;

    /// <summary>Gets the offset from the mesh centre in bounding radii.</summary>
    /// <param name="angleOffsetDegrees">Added to the orbit angle (auto-orbit).</param>
    /// <returns>The offset.</returns>
    public Vector3 GetOffset(float angleOffsetDegrees = 0f)
    {
        var angle = (OrbitAngleDegrees + angleOffsetDegrees) * MathF.PI / 180f;
        return new Vector3(Distance * MathF.Cos(angle), Distance * MathF.Sin(angle), Height);
    }

    /// <summary>Gets the world position for a mesh.</summary>
    /// <param name="meshCenter">Mesh bounding-box centre.</param>
    /// <param name="meshRadius">Mesh bounding radius.</param>
    /// <param name="angleOffsetDegrees">Added to the orbit angle (auto-orbit).</param>
    /// <returns>The position.</returns>
    public Vector3 GetPosition(Vector3 meshCenter, float meshRadius, float angleOffsetDegrees = 0f) => meshCenter + (GetOffset(angleOffsetDegrees) * meshRadius);

    /// <summary>
    /// Gets the falloff at a distance: a smooth inverse-square-like window that is 1 at the light and exactly 0 at the radius
    /// (the shader uses the same formula).
    /// </summary>
    /// <param name="distance">Distance from the light in world units.</param>
    /// <param name="worldRadius">Radius in world units.</param>
    /// <returns>The attenuation 0..1.</returns>
    public static float Attenuation(float distance, float worldRadius)
    {
        if (worldRadius <= 0f)
        {
            return 0f;
        }

        var ratio = distance / worldRadius;
        var window = Math.Clamp(1f - (ratio * ratio * ratio * ratio), 0f, 1f);
        return window * window / (1f + (ratio * ratio * 4f));
    }
}

/// <summary>What auto-orbit turns.</summary>
public enum AutoOrbitTarget
{
    /// <summary>The camera turns around the mesh (turntable).</summary>
    Camera = 0,

    /// <summary>The key light circles the mesh.</summary>
    KeyLight = 1,

    /// <summary>The torch circles the mesh.</summary>
    Torch = 2,
}

/// <summary>The viewport background.</summary>
public enum PreviewBackground
{
    /// <summary>A neutral mid grey (judges brightness without a colour cast).</summary>
    NeutralGrey = 0,

    /// <summary>A near-black grey.</summary>
    Dark = 1,

    /// <summary>A vertical gradient from the ambient ground colour to the ambient sky colour.</summary>
    SkyGradient = 2,
}

/// <summary>
/// The scene lighting of the 3D preview: key light, hemisphere ambient, one point light, exposure and the preview-only shading
/// switches. Immutable; change it with <c>with</c>. The <see cref="Controls.LightingPanel"/> edits it, and the viewport draws both halves
/// of the before/after split with the same rig.
/// </summary>
/// <param name="Key">The key light.</param>
/// <param name="Ambient">The hemisphere ambient.</param>
/// <param name="Torch">The point light.</param>
/// <param name="ExposureStops">Exposure in stops (0 = none; +1 doubles the brightness).</param>
/// <param name="LightFollowsCamera">Whether the key azimuth is relative to the camera, so the lit side stays in view while orbiting.</param>
/// <param name="AutoOrbit">What auto-orbit turns.</param>
/// <param name="AutoOrbitDegreesPerSecond">Auto-orbit speed in degrees per second (0 = off).</param>
/// <param name="SpecularEnabled">Whether specular highlights are drawn (preview only; does not change the textures).</param>
/// <param name="NormalStrength">Normal-map strength multiplier (preview only; 1 = as authored).</param>
/// <param name="Background">The viewport background.</param>
public sealed record LightRig(
    KeyLight Key,
    HemisphereAmbient Ambient,
    PointLight Torch,
    float ExposureStops,
    bool LightFollowsCamera,
    AutoOrbitTarget AutoOrbit,
    float AutoOrbitDegreesPerSecond,
    bool SpecularEnabled,
    float NormalStrength,
    PreviewBackground Background)
{
    /// <summary>Degrees of light azimuth / elevation per pixel of Alt+drag.</summary>
    public const float DragDegreesPerPixel = 0.5f;

    /// <summary>The lowest Kelvin the panel offers.</summary>
    public const float MinKelvin = 1800f;

    /// <summary>The highest Kelvin the panel offers.</summary>
    public const float MaxKelvin = 10000f;

    /// <summary>Gets the default rig: a neutral studio key from front-left above (the camera starts on the +Y side), soft sky ambient, torch off.</summary>
    public static LightRig Default => LightRigPresets.Studio;

    /// <summary>Gets the built-in presets, <see cref="Default"/> first.</summary>
    public static IReadOnlyList<LightRigPreset> Presets => LightRigPresets.BuiltIn;

    /// <summary>
    /// Returns a copy that takes the lighting of <paramref name="preset"/> (key, ambient, torch, exposure, follow-camera) and keeps this
    /// rig's view settings (auto-orbit, specular, normal strength, background), so picking a preset does not undo a debugging switch.
    /// </summary>
    /// <param name="preset">The preset rig.</param>
    /// <returns>The combined rig.</returns>
    public LightRig WithLightingFrom(LightRig preset)
    {
        ArgumentNullException.ThrowIfNull(preset);

        return this with
        {
            Key = preset.Key,
            Ambient = preset.Ambient,
            Torch = preset.Torch,
            ExposureStops = preset.ExposureStops,
            LightFollowsCamera = preset.LightFollowsCamera,
        };
    }

    /// <summary>Returns whether this rig has the same lighting as <paramref name="other"/> (the fields <see cref="WithLightingFrom"/> copies).</summary>
    /// <param name="other">The other rig.</param>
    /// <returns><see langword="true"/> when the lighting matches.</returns>
    public bool HasSameLighting(LightRig other)
    {
        ArgumentNullException.ThrowIfNull(other);

        return Key == other.Key
            && Ambient.Intensity == other.Ambient.Intensity && Ambient.SkyColor == other.Ambient.SkyColor && Ambient.GroundColor == other.Ambient.GroundColor
            && Torch == other.Torch && ExposureStops == other.ExposureStops && LightFollowsCamera == other.LightFollowsCamera;
    }

    /// <summary>Returns a copy with the key light moved by an Alt+drag in the viewport.</summary>
    /// <param name="deltaX">Horizontal drag in pixels (right turns the light counter-clockwise seen from above, which moves a light on the camera side to the right).</param>
    /// <param name="deltaY">Vertical drag in pixels (up raises the light).</param>
    /// <returns>The new rig.</returns>
    public LightRig WithKeyDragged(float deltaX, float deltaY)
    {
        var azimuth = LightMath.WrapDegrees(Key.AzimuthDegrees + (deltaX * DragDegreesPerPixel));
        var elevation = Math.Clamp(Key.ElevationDegrees - (deltaY * DragDegreesPerPixel), -89f, 89f);
        return this with { Key = Key with { AzimuthDegrees = azimuth, ElevationDegrees = elevation } };
    }
}

/// <summary>
/// A named light rig.
/// </summary>
/// <param name="Name">Display name.</param>
/// <param name="Rig">The rig.</param>
/// <param name="IsBuiltIn">Whether the preset ships with the app (built-in presets cannot be renamed or deleted).</param>
public sealed record LightRigPreset(string Name, LightRig Rig, bool IsBuiltIn = false);

/// <summary>Small angle helpers shared by the rig, the gizmo and the viewport.</summary>
public static class LightMath
{
    /// <summary>Wraps an angle to -180..180 degrees.</summary>
    /// <param name="degrees">The angle.</param>
    /// <returns>The wrapped angle.</returns>
    public static float WrapDegrees(float degrees) => ((((degrees + 180f) % 360f) + 360f) % 360f) - 180f;

    /// <summary>Gets the unit vector towards a light at an azimuth and elevation (Z up).</summary>
    /// <param name="azimuthDegrees">Azimuth (0 = +X, 90 = +Y).</param>
    /// <param name="elevationDegrees">Elevation (-90..90; clamped).</param>
    /// <returns>The direction.</returns>
    public static Vector3 Direction(float azimuthDegrees, float elevationDegrees)
    {
        var azimuth = azimuthDegrees * MathF.PI / 180f;
        var elevation = Math.Clamp(elevationDegrees, -90f, 90f) * MathF.PI / 180f;
        return Vector3.Normalize(new Vector3(MathF.Cos(elevation) * MathF.Cos(azimuth), MathF.Cos(elevation) * MathF.Sin(azimuth), MathF.Sin(elevation)));
    }
}
