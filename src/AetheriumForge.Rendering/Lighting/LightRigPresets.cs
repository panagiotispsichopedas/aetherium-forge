using System.Numerics;

namespace AetheriumForge.Rendering.Lighting;

/// <summary>
/// The built-in light rigs. Values are tuned by eye to resemble the matching Skyrim situations; Kelvin values follow the usual
/// photographic references (noon sun ≈ 5,500–6,000 K, overcast sky ≈ 7,000–7,500 K, low sun ≈ 2,500 K, moonlight rendered cool,
/// torch ≈ 1,900 K, candle ≈ 1,800 K).
/// </summary>
public static class LightRigPresets
{
    /// <summary>Gets the neutral studio rig (the default).</summary>
    public static LightRig Studio { get; } = new(
        new KeyLight(AzimuthDegrees: 150f, ElevationDegrees: 40f, Intensity: 2.2f, TemperatureKelvin: 5600f),
        new HemisphereAmbient(new Vector3(0.55f, 0.62f, 0.75f), new Vector3(0.25f, 0.22f, 0.18f), Intensity: 0.35f),
        new PointLight(
            Enabled: false,
            OrbitAngleDegrees: 125f,
            Height: 0.6f,
            Distance: 1.4f,
            Color: new Vector3(1f, 0.55f, 0.25f),
            TemperatureKelvin: 1900f,
            UseTemperature: true,
            Intensity: 3f,
            Radius: 3f),
        ExposureStops: 0f,
        LightFollowsCamera: false,
        AutoOrbit: AutoOrbitTarget.Camera,
        AutoOrbitDegreesPerSecond: 0f,
        SpecularEnabled: true,
        NormalStrength: 1f,
        Background: PreviewBackground.NeutralGrey);

    /// <summary>Gets the built-in presets, <see cref="Studio"/> first.</summary>
    public static IReadOnlyList<LightRigPreset> BuiltIn { get; } =
    [
        new("Studio", Studio, IsBuiltIn: true),
        new("Exterior noon", Studio with
        {
            Key = new KeyLight(120f, 68f, 3.2f, 5800f),
            Ambient = new HemisphereAmbient(new Vector3(0.45f, 0.6f, 0.9f), new Vector3(0.32f, 0.28f, 0.2f), 0.55f),
        }, IsBuiltIn: true),
        new("Overcast", Studio with
        {
            Key = new KeyLight(110f, 60f, 0.5f, 7500f),
            Ambient = new HemisphereAmbient(new Vector3(0.72f, 0.75f, 0.8f), new Vector3(0.3f, 0.3f, 0.3f), 1f),
        }, IsBuiltIn: true),
        new("Dusk", Studio with
        {
            Key = new KeyLight(170f, 6f, 2.2f, 2400f),
            Ambient = new HemisphereAmbient(new Vector3(0.38f, 0.33f, 0.55f), new Vector3(0.18f, 0.11f, 0.08f), 0.35f),
            ExposureStops = 0.3f,
        }, IsBuiltIn: true),
        new("Night (moon)", Studio with
        {
            Key = new KeyLight(-160f, 35f, 0.45f, 9500f),
            Ambient = new HemisphereAmbient(new Vector3(0.18f, 0.24f, 0.42f), new Vector3(0.04f, 0.04f, 0.05f), 0.18f),
            ExposureStops = 1f,
        }, IsBuiltIn: true),
        new("Dungeon torch", Studio with
        {
            Key = new KeyLight(90f, 60f, 0.05f, 9000f),
            Ambient = new HemisphereAmbient(new Vector3(0.2f, 0.24f, 0.36f), new Vector3(0.05f, 0.04f, 0.03f), 0.1f),
            Torch = Studio.Torch with { Enabled = true, OrbitAngleDegrees = 115f, Height = 0.5f, Distance = 1.2f, TemperatureKelvin = 1900f, Intensity = 5f, Radius = 4f },
            ExposureStops = 0.5f,
        }, IsBuiltIn: true),
        new("Candle-lit interior", Studio with
        {
            Key = new KeyLight(60f, 45f, 0.12f, 2200f),
            Ambient = new HemisphereAmbient(new Vector3(0.36f, 0.26f, 0.18f), new Vector3(0.12f, 0.08f, 0.05f), 0.2f),
            Torch = Studio.Torch with { Enabled = true, OrbitAngleDegrees = 140f, Height = 0.3f, Distance = 0.9f, TemperatureKelvin = 1800f, Intensity = 2.5f, Radius = 2.5f },
            ExposureStops = 0.7f,
        }, IsBuiltIn: true),
    ];
}
