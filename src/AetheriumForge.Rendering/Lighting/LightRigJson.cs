using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AetheriumForge.Rendering.Lighting;

/// <summary>
/// JSON form of <see cref="LightRig"/> and of the user's presets, as stored in the app settings table. Missing or out-of-range fields fall
/// back to <see cref="LightRigPresets.Studio"/> or are clamped, so an old or hand-edited value still loads.
/// </summary>
public static class LightRigJson
{
    /// <summary>The format version written to every document.</summary>
    public const int FormatVersion = 1;

    /// <summary>Serialises a rig.</summary>
    /// <param name="rig">The rig.</param>
    /// <returns>The JSON.</returns>
    public static string Serialize(LightRig rig)
    {
        ArgumentNullException.ThrowIfNull(rig);

        return JsonSerializer.Serialize(ToDto(rig), LightRigJsonContext.Default.LightRigDto);
    }

    /// <summary>Parses a rig.</summary>
    /// <param name="json">The JSON.</param>
    /// <param name="rig">The rig, or <see langword="null"/> when the text is not a rig.</param>
    /// <returns><see langword="true"/> when the text parsed.</returns>
    public static bool TryDeserialize(string? json, out LightRig? rig)
    {
        rig = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            rig = JsonSerializer.Deserialize(json, LightRigJsonContext.Default.LightRigDto) is { } dto ? FromDto(dto) : null;
            return rig is not null;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Serialises user presets (built-in flags are not stored).</summary>
    /// <param name="presets">The presets.</param>
    /// <returns>The JSON array.</returns>
    public static string SerializePresets(IReadOnlyList<LightRigPreset> presets)
    {
        ArgumentNullException.ThrowIfNull(presets);

        var dtos = presets.Select(p => new LightRigPresetDto { Name = p.Name, Rig = ToDto(p.Rig) }).ToArray();
        return JsonSerializer.Serialize(dtos, LightRigJsonContext.Default.LightRigPresetDtoArray);
    }

    /// <summary>Parses user presets; entries without a name or rig are skipped, and so are duplicate names (first wins).</summary>
    /// <param name="json">The JSON array.</param>
    /// <returns>The presets; empty when the text is missing or not an array of presets.</returns>
    public static IReadOnlyList<LightRigPreset> DeserializePresets(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        LightRigPresetDto[]? dtos;
        try
        {
            dtos = JsonSerializer.Deserialize(json, LightRigJsonContext.Default.LightRigPresetDtoArray);
        }
        catch (JsonException)
        {
            return [];
        }

        var presets = new List<LightRigPreset>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dto in dtos ?? [])
        {
            var name = dto?.Name?.Trim();
            if (dto?.Rig is null || string.IsNullOrEmpty(name) || !names.Add(name))
            {
                continue;
            }

            presets.Add(new LightRigPreset(name, FromDto(dto.Rig)));
        }

        return presets;
    }

    internal static LightRigDto ToDto(LightRig rig) => new()
    {
        Version = FormatVersion,
        KeyAzimuth = rig.Key.AzimuthDegrees,
        KeyElevation = rig.Key.ElevationDegrees,
        KeyIntensity = rig.Key.Intensity,
        KeyKelvin = rig.Key.TemperatureKelvin,
        SkyColor = ToArray(rig.Ambient.SkyColor),
        GroundColor = ToArray(rig.Ambient.GroundColor),
        AmbientIntensity = rig.Ambient.Intensity,
        TorchEnabled = rig.Torch.Enabled,
        TorchAngle = rig.Torch.OrbitAngleDegrees,
        TorchHeight = rig.Torch.Height,
        TorchDistance = rig.Torch.Distance,
        TorchColor = ToArray(rig.Torch.Color),
        TorchKelvin = rig.Torch.TemperatureKelvin,
        TorchUseKelvin = rig.Torch.UseTemperature,
        TorchIntensity = rig.Torch.Intensity,
        TorchRadius = rig.Torch.Radius,
        Exposure = rig.ExposureStops,
        FollowCamera = rig.LightFollowsCamera,
        AutoOrbit = rig.AutoOrbit.ToString(),
        AutoOrbitSpeed = rig.AutoOrbitDegreesPerSecond,
        Specular = rig.SpecularEnabled,
        NormalStrength = rig.NormalStrength,
        Background = rig.Background.ToString(),
    };

    internal static LightRig FromDto(LightRigDto dto)
    {
        var d = LightRigPresets.Studio;
        return new LightRig(
            new KeyLight(
                LightMath.WrapDegrees(Finite(dto.KeyAzimuth, d.Key.AzimuthDegrees)),
                Math.Clamp(Finite(dto.KeyElevation, d.Key.ElevationDegrees), -90f, 90f),
                Math.Clamp(Finite(dto.KeyIntensity, d.Key.Intensity), 0f, 100f),
                Math.Clamp(Finite(dto.KeyKelvin, d.Key.TemperatureKelvin), ColorTemperature.MinKelvin, ColorTemperature.MaxKelvin)),
            new HemisphereAmbient(
                Color(dto.SkyColor, d.Ambient.SkyColor),
                Color(dto.GroundColor, d.Ambient.GroundColor),
                Math.Clamp(Finite(dto.AmbientIntensity, d.Ambient.Intensity), 0f, 100f)),
            new PointLight(
                dto.TorchEnabled ?? d.Torch.Enabled,
                LightMath.WrapDegrees(Finite(dto.TorchAngle, d.Torch.OrbitAngleDegrees)),
                Math.Clamp(Finite(dto.TorchHeight, d.Torch.Height), -100f, 100f),
                Math.Clamp(Finite(dto.TorchDistance, d.Torch.Distance), 0f, 100f),
                Color(dto.TorchColor, d.Torch.Color),
                Math.Clamp(Finite(dto.TorchKelvin, d.Torch.TemperatureKelvin), ColorTemperature.MinKelvin, ColorTemperature.MaxKelvin),
                dto.TorchUseKelvin ?? d.Torch.UseTemperature,
                Math.Clamp(Finite(dto.TorchIntensity, d.Torch.Intensity), 0f, 100f),
                Math.Clamp(Finite(dto.TorchRadius, d.Torch.Radius), 0.01f, 100f)),
            Math.Clamp(Finite(dto.Exposure, d.ExposureStops), -10f, 10f),
            dto.FollowCamera ?? d.LightFollowsCamera,
            Enum.TryParse<AutoOrbitTarget>(dto.AutoOrbit, ignoreCase: true, out var orbit) && Enum.IsDefined(orbit) ? orbit : d.AutoOrbit,
            Math.Clamp(Finite(dto.AutoOrbitSpeed, d.AutoOrbitDegreesPerSecond), -360f, 360f),
            dto.Specular ?? d.SpecularEnabled,
            Math.Clamp(Finite(dto.NormalStrength, d.NormalStrength), 0f, 4f),
            Enum.TryParse<PreviewBackground>(dto.Background, ignoreCase: true, out var background) && Enum.IsDefined(background) ? background : d.Background);
    }

    private static float Finite(float? value, float fallback) => value is { } v && float.IsFinite(v) ? v : fallback;

    private static float[] ToArray(Vector3 color) => [color.X, color.Y, color.Z];

    private static Vector3 Color(float[]? values, Vector3 fallback) =>
        values is { Length: 3 } && values.All(float.IsFinite)
            ? Vector3.Clamp(new Vector3(values[0], values[1], values[2]), Vector3.Zero, new Vector3(4f))
            : fallback;
}

/// <summary>The stored form of a <see cref="LightRig"/> (every field optional so partial documents load).</summary>
internal sealed class LightRigDto
{
    public int Version { get; set; }

    public float? KeyAzimuth { get; set; }

    public float? KeyElevation { get; set; }

    public float? KeyIntensity { get; set; }

    public float? KeyKelvin { get; set; }

    public float[]? SkyColor { get; set; }

    public float[]? GroundColor { get; set; }

    public float? AmbientIntensity { get; set; }

    public bool? TorchEnabled { get; set; }

    public float? TorchAngle { get; set; }

    public float? TorchHeight { get; set; }

    public float? TorchDistance { get; set; }

    public float[]? TorchColor { get; set; }

    public float? TorchKelvin { get; set; }

    public bool? TorchUseKelvin { get; set; }

    public float? TorchIntensity { get; set; }

    public float? TorchRadius { get; set; }

    public float? Exposure { get; set; }

    public bool? FollowCamera { get; set; }

    public string? AutoOrbit { get; set; }

    public float? AutoOrbitSpeed { get; set; }

    public bool? Specular { get; set; }

    public float? NormalStrength { get; set; }

    public string? Background { get; set; }
}

/// <summary>The stored form of a user preset.</summary>
internal sealed class LightRigPresetDto
{
    public string? Name { get; set; }

    public LightRigDto? Rig { get; set; }
}

/// <summary>Source-generated JSON metadata (trimming-safe).</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(LightRigDto))]
[JsonSerializable(typeof(LightRigPresetDto[]))]
internal sealed partial class LightRigJsonContext : JsonSerializerContext;
