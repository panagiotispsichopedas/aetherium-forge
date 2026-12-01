using AetheriumForge.App.Pages.Compare;
using AetheriumForge.Core.Imaging;
using AetheriumForge.Core.Jobs;

namespace AetheriumForge.Core.Tests.App.Compare;

public sealed class LitShadingTests
{
    private static RgbaImage Solid(int size, byte r, byte g, byte b)
    {
        var pixels = new byte[size * size * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (r, g, b, 255);
        }

        return new RgbaImage(size, size, pixels);
    }

    internal static JobRecord Job(long id, string path) =>
        new(id, path, "Skyrim - Textures0.bsa", 64, 64, "BC1_UNORM", "Diffuse", "Clutter", 256, "m", JobState.Queued, 0, null, null, null);

    [Fact]
    public void Shade_FlatNormal_KeepsTheColour()
    {
        // Arrange: (128, 128) is a normal pointing at the viewer.
        var diffuse = Solid(4, 200, 100, 50);

        // Act
        var lit = LitShading.Shade(diffuse, Solid(4, 128, 128, 255));

        // Assert
        Assert.Equal(new byte[] { 200, 100, 50, 255 }, lit.Pixels[..4]);
    }

    [Fact]
    public void Shade_NormalFacingAwayFromTheLight_IsDarker()
    {
        // Arrange: a normal tilted to the bottom right, away from the top-left light.
        var diffuse = Solid(4, 200, 200, 200);

        // Act
        var lit = LitShading.Shade(diffuse, Solid(4, 230, 230, 128));

        // Assert
        Assert.True(lit.Pixels[0] < 200);
    }

    [Fact]
    public void Shade_NormalMapOfAnotherSize_KeepsTheDiffuseSize()
    {
        // Act
        var lit = LitShading.Shade(Solid(8, 10, 10, 10), Solid(2, 128, 128, 255));

        // Assert
        Assert.Equal((8, 8), (lit.Width, lit.Height));
    }

    [Fact]
    public void Pair_DiffuseWithNormal_ListsOneItemWithItsNormal()
    {
        // Arrange
        var diffuse = Job(1, @"textures\clutter\bucket01.dds");
        var normal = Job(2, @"textures\clutter\bucket01_n.dds");
        var other = Job(3, @"textures\clutter\rope.dds");

        // Act
        var pairs = TexturePairs.Pair([diffuse, normal, other]);

        // Assert
        Assert.Equal(
            [(1L, (long?)2L), (3L, null)],
            pairs.Select(pair => (pair.Primary.Id, pair.Normal?.Id)).ToList());
    }

    [Fact]
    public void Pair_NormalWithoutDiffuse_StaysOnItsOwn()
    {
        // Arrange
        var normal = Job(2, @"textures\clutter\lonely_n.dds");

        // Act
        var pairs = TexturePairs.Pair([normal]);

        // Assert
        Assert.Equal((2L, (long?)null), (Assert.Single(pairs).Primary.Id, pairs[0].Normal?.Id));
    }
}
