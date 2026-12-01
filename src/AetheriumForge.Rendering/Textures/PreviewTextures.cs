namespace AetheriumForge.Rendering.Textures;

/// <summary>
/// An 8-bit RGBA texture for the viewport: rows top to bottom (DDS / D3D order, matching NIF UVs), 4 bytes per pixel, no padding.
/// </summary>
public sealed class TextureImage
{
    /// <summary>
    /// Initializes a new instance of the <see cref="TextureImage"/> class.
    /// </summary>
    /// <param name="width">Width in pixels (at least 1).</param>
    /// <param name="height">Height in pixels (at least 1).</param>
    /// <param name="rgba">Pixels; length must be <c>width × height × 4</c>.</param>
    /// <exception cref="ArgumentException"><paramref name="rgba"/> has the wrong length.</exception>
    public TextureImage(int width, int height, byte[] rgba)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        ArgumentNullException.ThrowIfNull(rgba);
        if (rgba.Length != checked(width * height * 4))
        {
            throw new ArgumentException($"Expected {width * height * 4} bytes for {width}×{height} RGBA, got {rgba.Length}.", nameof(rgba));
        }

        Width = width;
        Height = height;
        Rgba = rgba;
    }

    /// <summary>Gets the width in pixels.</summary>
    public int Width { get; }

    /// <summary>Gets the height in pixels.</summary>
    public int Height { get; }

    /// <summary>Gets the pixel bytes (R, G, B, A).</summary>
    public byte[] Rgba { get; }

    /// <summary>Creates a 1×1 texture of one colour.</summary>
    /// <param name="r">Red.</param>
    /// <param name="g">Green.</param>
    /// <param name="b">Blue.</param>
    /// <param name="a">Alpha.</param>
    /// <returns>The texture.</returns>
    public static TextureImage Solid(byte r, byte g, byte b, byte a) => new(1, 1, [r, g, b, a]);
}

/// <summary>
/// The textures of one side of the split (before or after). Diffuse is sRGB colour + alpha; normal is a tangent-space (or model-space)
/// normal map with specular strength in alpha; glow is optional.
/// </summary>
/// <param name="Diffuse">Diffuse map.</param>
/// <param name="Normal">Normal map.</param>
/// <param name="Glow">Glow map, or <see langword="null"/>.</param>
public sealed record PreviewTextureSet(TextureImage Diffuse, TextureImage Normal, TextureImage? Glow = null)
{
    /// <summary>Gets a neutral set: white diffuse, flat normal with full specular.</summary>
    public static PreviewTextureSet Neutral { get; } = new(TextureImage.Solid(200, 200, 200, 255), TextureImage.Solid(128, 128, 255, 255));
}
