using System.Numerics;

namespace AetheriumForge.Rendering.Lighting;

/// <summary>
/// The directional key light (the sun or a studio key).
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
    /// <param name="azimuthOffsetDegrees">Added to the azimuth (the camera yaw when the light follows the camera).</param>
    /// <returns>The direction.</returns>
    public Vector3 GetDirection(float azimuthOffsetDegrees = 0f)
    {
        var azimuth = (AzimuthDegrees + azimuthOffsetDegrees) * MathF.PI / 180f;
        var elevation = Math.Clamp(ElevationDegrees, -90f, 90f) * MathF.PI / 180f;
        return Vector3.Normalize(new Vector3(MathF.Cos(elevation) * MathF.Cos(azimuth), MathF.Cos(elevation) * MathF.Sin(azimuth), MathF.Sin(elevation)));
    }
}

/// <summary>
/// Hemisphere ambient: a sky colour from above blended to a ground colour from below.
/// </summary>
/// <param name="SkyColor">Sky colour (linear RGB).</param>
/// <param name="GroundColor">Ground colour (linear RGB).</param>
/// <param name="Intensity">Intensity multiplier.</param>
public sealed record HemisphereAmbient(Vector3 SkyColor, Vector3 GroundColor, float Intensity);

/// <summary>
/// The point light ("torch"). Position and radius are relative to the mesh so that one rig suits a dagger and a dragon.
/// </summary>
/// <param name="Enabled">Whether the torch is on.</param>
/// <param name="Offset">Position relative to the mesh centre, in multiples of the mesh's bounding radius.</param>
/// <param name="Color">Colour (linear RGB).</param>
/// <param name="Intensity">Intensity multiplier.</param>
/// <param name="Radius">Falloff radius in multiples of the mesh's bounding radius; the light reaches zero there.</param>
public sealed record PointLight(bool Enabled, Vector3 Offset, Vector3 Color, float Intensity, float Radius)
{
    /// <summary>Gets the world position for a mesh.</summary>
    /// <param name="meshCenter">Mesh bounding-box centre.</param>
    /// <param name="meshRadius">Mesh bounding radius.</param>
    /// <returns>The position.</returns>
    public Vector3 GetPosition(Vector3 meshCenter, float meshRadius) => meshCenter + (Offset * meshRadius);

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

/// <summary>
/// The scene lighting of the 3D preview: key light, hemisphere ambient, one point light and exposure. Immutable; change it with
/// <c>with</c>. The 9c lighting panel edits this model.
/// </summary>
/// <param name="Key">The key light.</param>
/// <param name="Ambient">The hemisphere ambient.</param>
/// <param name="Torch">The point light.</param>
/// <param name="ExposureStops">Exposure in stops (0 = none; +1 doubles the brightness).</param>
/// <param name="LightFollowsCamera">Whether the key azimuth is relative to the camera, so the lit side stays in view while orbiting.</param>
/// <param name="AutoOrbitDegreesPerSecond">Turntable speed in degrees per second (0 = off).</param>
public sealed record LightRig(KeyLight Key, HemisphereAmbient Ambient, PointLight Torch, float ExposureStops, bool LightFollowsCamera, float AutoOrbitDegreesPerSecond)
{
    /// <summary>Degrees of light azimuth / elevation per pixel of Alt+drag.</summary>
    public const float DragDegreesPerPixel = 0.5f;

    /// <summary>Gets the default rig: a neutral studio key from front-left above (the camera starts on the +Y side), soft sky ambient, torch off.</summary>
    public static LightRig Default { get; } = new(
        new KeyLight(AzimuthDegrees: 150f, ElevationDegrees: 40f, Intensity: 2.2f, TemperatureKelvin: 5600f),
        new HemisphereAmbient(new Vector3(0.55f, 0.62f, 0.75f), new Vector3(0.25f, 0.22f, 0.18f), Intensity: 0.35f),
        new PointLight(Enabled: false, new Vector3(-0.8f, 1.2f, 0.6f), new Vector3(1f, 0.55f, 0.25f), Intensity: 3f, Radius: 3f),
        ExposureStops: 0f,
        LightFollowsCamera: false,
        AutoOrbitDegreesPerSecond: 0f);

    /// <summary>Gets the named presets, <see cref="Default"/> first.</summary>
    public static IReadOnlyList<LightRigPreset> Presets { get; } =
    [
        new("Studio", Default),
        new("Midday sun", Default with
        {
            Key = new KeyLight(100f, 65f, 3f, 5800f),
            Ambient = new HemisphereAmbient(new Vector3(0.45f, 0.6f, 0.9f), new Vector3(0.3f, 0.27f, 0.2f), 0.5f),
        }),
        new("Overcast", Default with
        {
            Key = new KeyLight(110f, 55f, 0.6f, 7000f),
            Ambient = new HemisphereAmbient(new Vector3(0.7f, 0.74f, 0.8f), new Vector3(0.3f, 0.3f, 0.3f), 0.9f),
        }),
        new("Sunset", Default with
        {
            Key = new KeyLight(170f, 8f, 2.5f, 2600f),
            Ambient = new HemisphereAmbient(new Vector3(0.4f, 0.35f, 0.55f), new Vector3(0.2f, 0.12f, 0.08f), 0.35f),
        }),
        new("Torchlit dungeon", Default with
        {
            Key = new KeyLight(90f, 60f, 0.15f, 9000f),
            Ambient = new HemisphereAmbient(new Vector3(0.2f, 0.25f, 0.4f), new Vector3(0.05f, 0.04f, 0.03f), 0.15f),
            Torch = new PointLight(true, new Vector3(-0.8f, 1.2f, 0.6f), new Vector3(1f, 0.5f, 0.2f), 4f, 3.5f),
            ExposureStops = 0.5f,
        }),
        new("Rim light", Default with
        {
            Key = new KeyLight(-60f, 25f, 3f, 6500f),
            Ambient = new HemisphereAmbient(new Vector3(0.5f, 0.55f, 0.6f), new Vector3(0.2f, 0.2f, 0.2f), 0.25f),
            LightFollowsCamera = true,
        }),
    ];

    /// <summary>Returns a copy with the key light moved by an Alt+drag in the viewport.</summary>
    /// <param name="deltaX">Horizontal drag in pixels (right turns the light counter-clockwise seen from above, which moves a light on the camera side to the right).</param>
    /// <param name="deltaY">Vertical drag in pixels (up raises the light).</param>
    /// <returns>The new rig.</returns>
    public LightRig WithKeyDragged(float deltaX, float deltaY)
    {
        var azimuth = Key.AzimuthDegrees + (deltaX * DragDegreesPerPixel);
        azimuth = ((azimuth % 360f) + 540f) % 360f - 180f;
        var elevation = Math.Clamp(Key.ElevationDegrees - (deltaY * DragDegreesPerPixel), -89f, 89f);
        return this with { Key = Key with { AzimuthDegrees = azimuth, ElevationDegrees = elevation } };
    }
}

/// <summary>
/// A named light rig.
/// </summary>
/// <param name="Name">Display name.</param>
/// <param name="Rig">The rig.</param>
public sealed record LightRigPreset(string Name, LightRig Rig);
