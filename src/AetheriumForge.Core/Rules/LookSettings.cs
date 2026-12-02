using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using AetheriumForge.Core.Textures;

namespace AetheriumForge.Core.Rules;

/// <summary>
/// Artistic direction for one group (IMPLEMENTATION_GUIDE §8, "Look"). Every value defaults to neutral. The neutral look runs the
/// frequency-split merge (§9a, Q2) with <see cref="SourceAnchor"/> 1 and <see cref="AiStrength"/> 1: the source band from the source, the
/// band above the source Nyquist from the model. The plain model output is <see cref="ModelOnly"/>.
/// </summary>
/// <remarks>
/// The ranges below are enforced when rules are read from JSON (<see cref="ForgeRules.FromJson"/> throws <see cref="JsonException"/>
/// for a value outside them) and are exposed as constants so editors can bound their sliders.
/// </remarks>
public sealed record LookSettings
{
    /// <summary>The lowest <see cref="SourceAnchor"/>.</summary>
    public const double MinSourceAnchor = 0.0;

    /// <summary>The highest <see cref="SourceAnchor"/>.</summary>
    public const double MaxSourceAnchor = 1.0;

    /// <summary>The lowest <see cref="AiStrength"/>.</summary>
    public const double MinAiStrength = 0.0;

    /// <summary>The highest <see cref="AiStrength"/>.</summary>
    public const double MaxAiStrength = 1.0;

    /// <summary>The lowest <see cref="Denoise"/>.</summary>
    public const double MinDenoise = 0.0;

    /// <summary>The highest <see cref="Denoise"/>.</summary>
    public const double MaxDenoise = 1.0;

    /// <summary>The lowest <see cref="Brightness"/>.</summary>
    public const double MinBrightness = -1.0;

    /// <summary>The highest <see cref="Brightness"/>.</summary>
    public const double MaxBrightness = 1.0;

    /// <summary>The lowest <see cref="Contrast"/>.</summary>
    public const double MinContrast = 0.5;

    /// <summary>The highest <see cref="Contrast"/>.</summary>
    public const double MaxContrast = 2.0;

    /// <summary>The lowest <see cref="Gamma"/>.</summary>
    public const double MinGamma = 0.5;

    /// <summary>The highest <see cref="Gamma"/>.</summary>
    public const double MaxGamma = 2.0;

    /// <summary>The lowest <see cref="Saturation"/>.</summary>
    public const double MinSaturation = 0.0;

    /// <summary>The highest <see cref="Saturation"/>.</summary>
    public const double MaxSaturation = 2.0;

    /// <summary>The lowest <see cref="Temperature"/> (coolest).</summary>
    public const double MinTemperature = -1.0;

    /// <summary>The highest <see cref="Temperature"/> (warmest).</summary>
    public const double MaxTemperature = 1.0;

    /// <summary>The lowest <see cref="NormalStrength"/> (0 flattens the normal map).</summary>
    public const double MinNormalStrength = 0.0;

    /// <summary>The highest <see cref="NormalStrength"/>.</summary>
    public const double MaxNormalStrength = 4.0;

    /// <summary>The lowest <see cref="SpecularScale"/>.</summary>
    public const double MinSpecularScale = 0.0;

    /// <summary>The highest <see cref="SpecularScale"/>.</summary>
    public const double MaxSpecularScale = 2.0;

    /// <summary>Gets the neutral look (all defaults).</summary>
    public static LookSettings Neutral { get; } = new();

    /// <summary>Gets the look that renders the plain model output (no frequency merge): <see cref="SourceAnchor"/> 0, everything else neutral.</summary>
    public static LookSettings ModelOnly { get; } = new() { SourceAnchor = 0.0 };

    /// <summary>
    /// Gets "Keep original colour &amp; tone" (the frequency merge's <c>a</c>, §9a): how much of the band the source can represent comes
    /// from a plain Lanczos upscale of the source instead of the model, 0–1. 1 anchors colour, tone and local contrast to the original.
    /// </summary>
    public double SourceAnchor { get; init; } = 1.0;

    /// <summary>
    /// Gets "New detail" (the frequency merge's <c>s</c>, §9a): how much of the band above the source Nyquist comes from the model instead
    /// of the Lanczos upscale, 0–1. 1 keeps all of the model's new detail.
    /// </summary>
    public double AiStrength { get; init; } = 1.0;

    /// <summary>Gets the unsharp mask applied after resizing (colour kinds only).</summary>
    public SharpenSettings Sharpen { get; init; } = SharpenSettings.None;

    /// <summary>
    /// Gets the denoise strength (0–1) for models that support it, or <see langword="null"/> for the model's default.
    /// </summary>
    /// <remarks>Persisted, but neither applied nor hashed yet: no published model has a denoise variant (see <c>LookRenderer</c>).</remarks>
    public double? Denoise { get; init; }

    /// <summary>Gets the brightness offset in linear light, −1–1 (colour kinds only).</summary>
    public double Brightness { get; init; }

    /// <summary>Gets the contrast multiplier around linear mid-grey (0.18), 0.5–2 (colour kinds only).</summary>
    public double Contrast { get; init; } = 1.0;

    /// <summary>Gets the gamma applied to the perceptual (sRGB-encoded) value as <c>v^(1/gamma)</c>, 0.5–2; above 1 brightens mid-tones (colour kinds only).</summary>
    public double Gamma { get; init; } = 1.0;

    /// <summary>Gets the saturation multiplier around Rec.709 luma, 0–2 (colour kinds only).</summary>
    public double Saturation { get; init; } = 1.0;

    /// <summary>Gets the colour temperature shift, −1 (cool) to 1 (warm), luminance preserving (colour kinds only).</summary>
    public double Temperature { get; init; }

    /// <summary>Gets the normal-map XY strength ("how 3D"), 0–4; 1 keeps the relief unchanged.</summary>
    public double NormalStrength { get; init; } = 1.0;

    /// <summary>Gets the specular intensity multiplier ("how shiny"), 0–2, for specular maps and the specular alpha of normal maps.</summary>
    public double SpecularScale { get; init; } = 1.0;

    /// <summary>
    /// Gets a value indicating whether the output mip chain keeps the source's own detail at distance ("Keep original detail at distance",
    /// IMPLEMENTATION_GUIDE §9a Q3): mip levels at or below the source size come from the decoded source mips instead of being
    /// downsampled from the upscale. Default <see langword="true"/>. Applies to every kind and is part of every per-kind hash.
    /// </summary>
    public bool MipSplice { get; init; } = true;

    /// <summary>Gets a value indicating whether every control is at its neutral value.</summary>
    [JsonIgnore]
    public bool IsNeutral => this == Neutral;

    /// <summary>
    /// Gets a stable hash of every rendered control: canonical JSON (fixed property order, compact, shortest round-trip numbers,
    /// <c>-0</c> written as <c>0</c>) → SHA-256 → the first 16 lowercase hex digits.
    /// </summary>
    /// <remarks>
    /// <see cref="Denoise"/> is left out while it is not rendered. <see cref="MipSplice"/> is always included. The job store uses the per-kind <see cref="GetStableHash(TextureKind)"/>.
    /// </remarks>
    /// <returns>A 16-character hex string; equal settings always give the same hash, across runs and machines.</returns>
    public string GetStableHash() => Hash(includeAi: true, includeColor: true, includeNormal: true, includeSpecular: true);

    /// <summary>
    /// Gets a stable hash of only the controls that apply to <paramref name="kind"/> (§8), so that editing, say, the normal strength
    /// does not mark a group's diffuse jobs as changed. Same canonical form as <see cref="GetStableHash()"/>.
    /// </summary>
    /// <remarks>
    /// The frequency merge (<see cref="SourceAnchor"/> and <see cref="AiStrength"/>) applies to every kind except
    /// <see cref="TextureKind.Parallax"/> (which never runs the model); sharpen and colour
    /// grading to diffuse, glow and backlight; normal strength to <see cref="TextureKind.Normal"/>; specular scale to
    /// <see cref="TextureKind.Specular"/> and <see cref="TextureKind.Normal"/> (its alpha); <see cref="MipSplice"/> to every kind.
    /// <see cref="Denoise"/> is not hashed while it is not rendered.
    /// </remarks>
    /// <param name="kind">The texture kind of the job.</param>
    /// <returns>A 16-character hex string.</returns>
    public string GetStableHash(TextureKind kind) => Hash(
        includeAi: kind != TextureKind.Parallax,
        includeColor: kind is TextureKind.Diffuse or TextureKind.Glow or TextureKind.Backlight,
        includeNormal: kind == TextureKind.Normal,
        includeSpecular: kind is TextureKind.Specular or TextureKind.Normal);

    /// <summary>
    /// Throws <see cref="JsonException"/> when a value is outside its range or not finite.
    /// </summary>
    /// <param name="label">The owner, for example <c>Group 'Clutter'</c>, used in the message.</param>
    /// <exception cref="JsonException">A value is out of range.</exception>
    internal void Validate(string label)
    {
        if (Sharpen is null)
        {
            throw new JsonException($"{label}: 'look.sharpen' must be an object.");
        }

        CheckRange(label, "sourceAnchor", SourceAnchor, MinSourceAnchor, MaxSourceAnchor);
        CheckRange(label, "aiStrength", AiStrength, MinAiStrength, MaxAiStrength);
        CheckRange(label, "sharpen.amount", Sharpen.Amount, SharpenSettings.MinAmount, SharpenSettings.MaxAmount);
        CheckRange(label, "sharpen.radius", Sharpen.Radius, SharpenSettings.MinRadius, SharpenSettings.MaxRadius);
        if (Denoise is { } denoise)
        {
            CheckRange(label, "denoise", denoise, MinDenoise, MaxDenoise);
        }

        CheckRange(label, "brightness", Brightness, MinBrightness, MaxBrightness);
        CheckRange(label, "contrast", Contrast, MinContrast, MaxContrast);
        CheckRange(label, "gamma", Gamma, MinGamma, MaxGamma);
        CheckRange(label, "saturation", Saturation, MinSaturation, MaxSaturation);
        CheckRange(label, "temperature", Temperature, MinTemperature, MaxTemperature);
        CheckRange(label, "normalStrength", NormalStrength, MinNormalStrength, MaxNormalStrength);
        CheckRange(label, "specularScale", SpecularScale, MinSpecularScale, MaxSpecularScale);
    }

    private string Hash(bool includeAi, bool includeColor, bool includeNormal, bool includeSpecular)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            if (includeAi)
            {
                // sourceAnchor (Q2) changes the hash of every model kind, so jobs finished before the merge count as changed.
                writer.WriteNumber("sourceAnchor", Canonical(SourceAnchor));
                writer.WriteNumber("aiStrength", Canonical(AiStrength));
            }

            if (includeColor)
            {
                writer.WriteStartObject("sharpen");
                writer.WriteNumber("amount", Canonical(Sharpen.Amount));
                writer.WriteNumber("radius", Canonical(Sharpen.Radius));
                writer.WriteEndObject();
                writer.WriteNumber("brightness", Canonical(Brightness));
                writer.WriteNumber("contrast", Canonical(Contrast));
                writer.WriteNumber("gamma", Canonical(Gamma));
                writer.WriteNumber("saturation", Canonical(Saturation));
                writer.WriteNumber("temperature", Canonical(Temperature));
            }

            if (includeNormal)
            {
                writer.WriteNumber("normalStrength", Canonical(NormalStrength));
            }

            if (includeSpecular)
            {
                writer.WriteNumber("specularScale", Canonical(SpecularScale));
            }

            writer.WriteBoolean("mipSplice", MipSplice);

            writer.WriteEndObject();
        }

        byte[] digest = SHA256.HashData(buffer.WrittenSpan);
        return Convert.ToHexStringLower(digest.AsSpan(0, 8));
    }

    private static void CheckRange(string label, string name, double value, double min, double max)
    {
        if (!double.IsFinite(value) || value < min || value > max)
        {
            throw new JsonException($"{label}: 'look.{name}' must be between {min:0.###} and {max:0.###}, got {value}.");
        }
    }

    // Adding +0.0 turns -0.0 into +0.0, so the two spellings of zero hash the same.
    private static double Canonical(double value) => value + 0.0;
}

/// <summary>
/// Unsharp-mask settings.
/// </summary>
/// <param name="Amount">Strength, 0–5; 0 disables sharpening.</param>
/// <param name="Radius">Gaussian radius (sigma) in output pixels, 0.1–10.</param>
public sealed record SharpenSettings(double Amount = 0.0, double Radius = 1.0)
{
    /// <summary>The lowest <see cref="Amount"/>.</summary>
    public const double MinAmount = 0.0;

    /// <summary>The highest <see cref="Amount"/>.</summary>
    public const double MaxAmount = 5.0;

    /// <summary>The lowest <see cref="Radius"/>.</summary>
    public const double MinRadius = 0.1;

    /// <summary>The highest <see cref="Radius"/>.</summary>
    public const double MaxRadius = 10.0;

    /// <summary>Gets the disabled setting.</summary>
    public static SharpenSettings None { get; } = new();
}
