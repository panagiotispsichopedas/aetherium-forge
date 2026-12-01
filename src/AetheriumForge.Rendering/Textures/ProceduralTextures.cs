namespace AetheriumForge.Rendering.Textures;

/// <summary>
/// Procedural before/after texture sets for the dev window: a stone-brick pattern with mortar, fine grain and a specular mask.
/// "After" is the full-resolution pattern; "before" is the same pattern rendered at 1/8 resolution and bilinearly upscaled, like a
/// low-resolution vanilla texture.
/// </summary>
public static class ProceduralTextures
{
    /// <summary>Builds the before and after sets.</summary>
    /// <param name="size">Edge length of the textures in pixels (a power of two, 64..4096).</param>
    /// <returns>The sets.</returns>
    public static (PreviewTextureSet Before, PreviewTextureSet After) CreateBrickSets(int size)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 64);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(size, 4096);

        var after = BuildSet(size, size);
        var low = BuildSet(size / 8, size);
        var before = new PreviewTextureSet(Upscale(low.Diffuse, size), Upscale(low.Normal, size));
        return (before, after);
    }

    /// <summary>Renders the pattern at <paramref name="resolution"/> pixels, sampling it as if it were <paramref name="patternScale"/> wide.</summary>
    private static PreviewTextureSet BuildSet(int resolution, int patternScale)
    {
        var height = new float[resolution * resolution];
        var diffuse = new byte[resolution * resolution * 4];
        var spec = new float[resolution * resolution];
        var step = (float)patternScale / resolution;

        for (var y = 0; y < resolution; y++)
        {
            for (var x = 0; x < resolution; x++)
            {
                // Area-average a 2×2 sub-grid per pixel so the low-resolution version is a fair downsample.
                float h = 0, r = 0, g = 0, b = 0, s = 0;
                for (var sy = 0; sy < 2; sy++)
                {
                    for (var sx = 0; sx < 2; sx++)
                    {
                        var px = ((x + ((sx + 0.5f) / 2f)) * step) / patternScale;
                        var py = ((y + ((sy + 0.5f) / 2f)) * step) / patternScale;
                        var sample = Sample(px, py);
                        h += sample.Height;
                        r += sample.R;
                        g += sample.G;
                        b += sample.B;
                        s += sample.Spec;
                    }
                }

                var i = (y * resolution) + x;
                height[i] = h / 4f;
                spec[i] = s / 4f;
                diffuse[(i * 4) + 0] = ToByte(r / 4f);
                diffuse[(i * 4) + 1] = ToByte(g / 4f);
                diffuse[(i * 4) + 2] = ToByte(b / 4f);
                diffuse[(i * 4) + 3] = 255;
            }
        }

        var normal = HeightToNormal(height, spec, resolution, strength: 6f * resolution / 1024f);
        return new PreviewTextureSet(new TextureImage(resolution, resolution, diffuse), new TextureImage(resolution, resolution, normal));
    }

    /// <summary>Samples the pattern at normalised coordinates (0..1, wrapping).</summary>
    private static (float Height, float R, float G, float B, float Spec) Sample(float u, float v)
    {
        const int Rows = 8;
        const int Columns = 4;
        const float Mortar = 0.06f;

        var row = (int)MathF.Floor(v * Rows);
        var fy = (v * Rows) - row;
        var shift = (row & 1) == 0 ? 0f : 0.5f;
        var cu = (u * Columns) + shift;
        var column = (int)MathF.Floor(cu);
        var fx = cu - column;

        // Distance to the brick edge in brick-height units.
        var edge = MathF.Min(MathF.Min(fx, 1f - fx) * Rows / Columns * 2f, MathF.Min(fy, 1f - fy));
        var brick = SmoothStep(Mortar * 0.5f, Mortar * 1.5f, edge);

        var seed = Hash(column & (Columns - 1), row & (Rows - 1));
        var grain = (Noise(u * 220f, v * 220f) * 0.6f) + (Noise(u * 900f, v * 900f) * 0.4f);
        var tint = 0.75f + (0.25f * seed);
        var chip = Noise(u * 60f, v * 60f) > 0.82f ? 0.35f : 0f;

        var r = brick * ((0.55f * tint) + (0.15f * grain)) + ((1f - brick) * 0.35f);
        var g = brick * ((0.38f * tint) + (0.12f * grain)) + ((1f - brick) * 0.33f);
        var b = brick * ((0.30f * tint) + (0.10f * grain)) + ((1f - brick) * 0.30f);
        var height = (brick * (0.8f + (0.2f * grain) - chip)) + ((1f - brick) * 0.1f * grain);
        var spec = brick * (0.25f + (0.5f * grain));
        return (height, r, g, b, spec);
    }

    /// <summary>Converts a wrapping height field to a normal map: green points down the image (towards +V, DirectX / "Y-"), the convention vanilla Skyrim maps use (M9c).</summary>
    private static byte[] HeightToNormal(float[] height, float[] spec, int size, float strength)
    {
        var result = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var left = height[(y * size) + ((x - 1 + size) % size)];
                var right = height[(y * size) + ((x + 1) % size)];
                var up = height[((((y - 1) + size) % size) * size) + x];
                var down = height[(((y + 1) % size) * size) + x];
                var nx = (left - right) * strength;
                var ny = (up - down) * strength;
                var length = MathF.Sqrt((nx * nx) + (ny * ny) + 1f);
                var i = ((y * size) + x) * 4;
                result[i] = ToByte(((nx / length) * 0.5f) + 0.5f);
                result[i + 1] = ToByte(((ny / length) * 0.5f) + 0.5f);
                result[i + 2] = ToByte(((1f / length) * 0.5f) + 0.5f);
                result[i + 3] = ToByte(spec[(y * size) + x]);
            }
        }

        return result;
    }

    /// <summary>Bilinear, wrapping upscale to a square texture of <paramref name="size"/>.</summary>
    private static TextureImage Upscale(TextureImage source, int size)
    {
        var result = new byte[size * size * 4];
        var scale = (float)source.Width / size;
        for (var y = 0; y < size; y++)
        {
            var sy = ((y + 0.5f) * scale) - 0.5f;
            var y0 = (int)MathF.Floor(sy);
            var fy = sy - y0;
            for (var x = 0; x < size; x++)
            {
                var sx = ((x + 0.5f) * scale) - 0.5f;
                var x0 = (int)MathF.Floor(sx);
                var fx = sx - x0;
                for (var c = 0; c < 4; c++)
                {
                    var a = Texel(source, x0, y0, c);
                    var b = Texel(source, x0 + 1, y0, c);
                    var d = Texel(source, x0, y0 + 1, c);
                    var e = Texel(source, x0 + 1, y0 + 1, c);
                    var top = a + ((b - a) * fx);
                    var bottom = d + ((e - d) * fx);
                    result[(((y * size) + x) * 4) + c] = (byte)Math.Clamp(MathF.Round(top + ((bottom - top) * fy)), 0f, 255f);
                }
            }
        }

        return new TextureImage(size, size, result);
    }

    private static float Texel(TextureImage image, int x, int y, int channel)
    {
        x = ((x % image.Width) + image.Width) % image.Width;
        y = ((y % image.Height) + image.Height) % image.Height;
        return image.Rgba[(((y * image.Width) + x) * 4) + channel];
    }

    private static float SmoothStep(float edge0, float edge1, float x)
    {
        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - (2f * t));
    }

    private static float Hash(int x, int y)
    {
        var h = unchecked((uint)((x * 374761393) + (y * 668265263)));
        h = unchecked((h ^ (h >> 13)) * 1274126177u);
        return (h & 0xFFFF) / 65535f;
    }

    /// <summary>Value noise on an integer lattice.</summary>
    private static float Noise(float x, float y)
    {
        var xi = (int)MathF.Floor(x);
        var yi = (int)MathF.Floor(y);
        var fx = x - xi;
        var fy = y - yi;
        fx = fx * fx * (3f - (2f * fx));
        fy = fy * fy * (3f - (2f * fy));
        var a = Hash(xi, yi);
        var b = Hash(xi + 1, yi);
        var c = Hash(xi, yi + 1);
        var d = Hash(xi + 1, yi + 1);
        return a + ((b - a) * fx) + ((c - a) * fy) + ((a - b - c + d) * fx * fy);
    }

    private static byte ToByte(float value) => (byte)Math.Clamp(MathF.Round(value * 255f), 0f, 255f);
}
