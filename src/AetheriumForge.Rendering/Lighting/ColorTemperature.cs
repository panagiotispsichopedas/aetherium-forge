using System.Numerics;

namespace AetheriumForge.Rendering.Lighting;

/// <summary>
/// Converts a black-body colour temperature to RGB.
/// </summary>
public static class ColorTemperature
{
    /// <summary>The lowest supported temperature in Kelvin.</summary>
    public const float MinKelvin = 1000f;

    /// <summary>The highest supported temperature in Kelvin.</summary>
    public const float MaxKelvin = 40000f;

    /// <summary>
    /// Converts a temperature to an sRGB-encoded colour (0..1), using Tanner Helland's fit of the black-body curve. 6600 K is about white.
    /// </summary>
    /// <param name="kelvin">Temperature in Kelvin; clamped to <see cref="MinKelvin"/>..<see cref="MaxKelvin"/>.</param>
    /// <returns>The sRGB colour.</returns>
    public static Vector3 ToSrgb(float kelvin)
    {
        var t = Math.Clamp(kelvin, MinKelvin, MaxKelvin) / 100f;

        float red;
        float green;
        float blue;
        if (t <= 66f)
        {
            red = 255f;
            green = (99.4708025861f * MathF.Log(t)) - 161.1195681661f;
            blue = t <= 19f ? 0f : (138.5177312231f * MathF.Log(t - 10f)) - 305.0447927307f;
        }
        else
        {
            red = 329.698727446f * MathF.Pow(t - 60f, -0.1332047592f);
            green = 288.1221695283f * MathF.Pow(t - 60f, -0.0755148492f);
            blue = 255f;
        }

        return new Vector3(Math.Clamp(red, 0f, 255f), Math.Clamp(green, 0f, 255f), Math.Clamp(blue, 0f, 255f)) / 255f;
    }

    /// <summary>
    /// Converts a temperature to a linear-light RGB colour (0..1) for the lighting shader.
    /// </summary>
    /// <param name="kelvin">Temperature in Kelvin.</param>
    /// <returns>The linear colour.</returns>
    public static Vector3 ToLinear(float kelvin)
    {
        var srgb = ToSrgb(kelvin);
        return new Vector3(SrgbToLinear(srgb.X), SrgbToLinear(srgb.Y), SrgbToLinear(srgb.Z));
    }

    /// <summary>
    /// Gets the swatch colour the lighting panel shows next to a Kelvin slider: the sRGB colour rounded to bytes, normalised so that the
    /// brightest channel is 255 (the swatch shows the hue of the light, not its brightness).
    /// </summary>
    /// <param name="kelvin">Temperature in Kelvin.</param>
    /// <returns>The red, green and blue bytes.</returns>
    public static (byte R, byte G, byte B) ToSwatch(float kelvin)
    {
        var srgb = ToSrgb(kelvin);
        var max = MathF.Max(srgb.X, MathF.Max(srgb.Y, srgb.Z));
        if (max <= 0f)
        {
            return (0, 0, 0);
        }

        static byte Byte(float value) => (byte)Math.Clamp(MathF.Round(value * 255f), 0f, 255f);
        return (Byte(srgb.X / max), Byte(srgb.Y / max), Byte(srgb.Z / max));
    }

    /// <summary>Decodes one sRGB channel to linear light.</summary>
    /// <param name="value">sRGB value 0..1.</param>
    /// <returns>The linear value.</returns>
    public static float SrgbToLinear(float value) =>
        value <= 0.04045f ? value / 12.92f : MathF.Pow((value + 0.055f) / 1.055f, 2.4f);
}
