using AetheriumForge.Core.Imaging;
using AetheriumForge.Core.Meshes;
using AetheriumForge.Rendering.Viewport;

namespace AetheriumForge.Rendering.Textures;

/// <summary>
/// Turns the decoded textures of a mesh (<see cref="MeshPreviewTextureLoader"/>) into the viewport's per-part before/after sets.
/// </summary>
public static class MeshTextureSets
{
    /// <summary>Gets the slots the viewport draws.</summary>
    public static IReadOnlyCollection<TextureSlot> DrawnSlots { get; } = [TextureSlot.Diffuse, TextureSlot.Normal, TextureSlot.Glow];

    /// <summary>
    /// Builds the per-part sets. Missing diffuse or normal maps fall back to the neutral set; slot 2 is used as a glow map only when its
    /// file name says so (<c>_g</c> / <c>_glow</c>), since other shaders put skin tints or detail maps there. Images shared between
    /// parts or halves stay shared, so the viewport uploads them once.
    /// </summary>
    /// <param name="loaded">Per part, the decoded slots.</param>
    /// <returns>The sets, index-aligned with the parts.</returns>
    public static IReadOnlyList<PartTextureSets?> Build(IReadOnlyList<IReadOnlyDictionary<TextureSlot, LoadedPreviewTexture>> loaded)
    {
        ArgumentNullException.ThrowIfNull(loaded);

        var images = new Dictionary<RgbaImage, TextureImage>(ReferenceEqualityComparer.Instance);
        TextureImage? Convert(RgbaImage? image)
        {
            if (image is null)
            {
                return null;
            }

            if (!images.TryGetValue(image, out var texture))
            {
                texture = new TextureImage(image.Width, image.Height, image.Pixels);
                images[image] = texture;
            }

            return texture;
        }

        var result = new List<PartTextureSets?>(loaded.Count);
        foreach (var slots in loaded)
        {
            var neutral = PreviewTextureSet.Neutral;
            var diffuse = slots.GetValueOrDefault(TextureSlot.Diffuse);
            var normal = slots.GetValueOrDefault(TextureSlot.Normal);
            var glow = slots.GetValueOrDefault(TextureSlot.Glow) is { } g && IsGlowMap(g.Plan.TexturePath) ? g : null;
            var before = new PreviewTextureSet(Convert(diffuse?.Before) ?? neutral.Diffuse, Convert(normal?.Before) ?? neutral.Normal, Convert(glow?.Before));
            var after = new PreviewTextureSet(Convert(diffuse?.After) ?? before.Diffuse, Convert(normal?.After) ?? before.Normal, Convert(glow?.After) ?? before.Glow);
            result.Add(new PartTextureSets(before, after));
        }

        return result;
    }

    /// <summary>Gets whether a texture path names a glow map.</summary>
    /// <param name="texturePath">The texture path.</param>
    /// <returns><see langword="true"/> for <c>*_g.dds</c> and <c>*_glow.dds</c>.</returns>
    public static bool IsGlowMap(string texturePath)
    {
        ArgumentNullException.ThrowIfNull(texturePath);

        var name = Path.GetFileNameWithoutExtension(texturePath);
        return name.EndsWith("_g", StringComparison.OrdinalIgnoreCase) || name.EndsWith("_glow", StringComparison.OrdinalIgnoreCase);
    }
}
