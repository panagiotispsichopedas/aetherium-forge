using AetheriumForge.Core.Imaging;
using AetheriumForge.Core.Textures;

namespace AetheriumForge.Core.Tests.Imaging;

public sealed class MipChainTests
{
    [Theory]
    [InlineData(4096, 2048, 13)]
    [InlineData(1024, 512, 11)]
    [InlineData(16, 8, 5)]
    [InlineData(1, 1, 1)]
    [InlineData(256, 4, 9)]
    public void LevelCount_Size_IsFullChainToOneByOne(int width, int height, int expected)
    {
        // Act
        int count = MipChain.LevelCount(width, height);

        // Assert
        Assert.Equal(expected, count);
    }

    [Fact]
    public void Build_4096x2048From1024x512Source_HasTexconvLevelSizes()
    {
        // Arrange
        RgbaImage top = Solid(4096, 2048, 10, 20, 30, 255);
        List<RgbaImage> vanilla = Chain(ImagingTestData.Noise(1024, 512), 11);

        // Act
        IReadOnlyList<RgbaImage> levels = MipChain.Build(top, new MipChainOptions(TextureKind.Diffuse), vanilla);

        // Assert: 4096×2048 … 2×1, 1×1 — 13 levels, the long side keeps halving after the short side reaches 1.
        (int, int)[] expected = [.. Enumerable.Range(0, 13).Select(k => (Math.Max(1, 4096 >> k), Math.Max(1, 2048 >> k)))];
        Assert.Equal(expected, levels.Select(l => (l.Width, l.Height)).ToArray());
    }

    [Fact]
    public void Build_WithVanillaChain_SplicesVanillaLevelsExactly()
    {
        // Arrange
        RgbaImage top = Solid(256, 128, 10, 20, 30, 255);
        List<RgbaImage> vanilla = Chain(ImagingTestData.Noise(64, 32), 7, opaque: true);

        // Act
        IReadOnlyList<RgbaImage> levels = MipChain.Build(top, new MipChainOptions(TextureKind.Diffuse), vanilla);

        // Assert: levels 2.. (64×32 and below) are the vanilla levels, byte for byte.
        Assert.All(Enumerable.Range(0, 7), j => Assert.Equal(vanilla[j].Pixels, levels[j + 2].Pixels));
    }

    [Fact]
    public void Build_VanillaWithoutMips_GeneratesLowerLevelsFromVanillaTop()
    {
        // Arrange
        RgbaImage top = Solid(64, 64, 0, 0, 0, 255);
        RgbaImage vanilla = Solid(16, 16, 200, 100, 50, 255);

        // Act
        IReadOnlyList<RgbaImage> levels = MipChain.Build(top, new MipChainOptions(TextureKind.Diffuse), [vanilla]);

        // Assert: 16×16 is vanilla; 8×8 … 1×1 are box-downsampled from it (a solid colour stays the same colour), not from the black top.
        Assert.All(levels.Skip(2), level => Assert.Equal(new byte[] { 200, 100, 50, 255 }, level.Pixels[..4]));
    }

    [Fact]
    public void Build_WithoutDetail_LevelsAboveSourceAreBoxDownsampledInLinearLight()
    {
        // Arrange: a 2×2 checker of black and white; one box step averages them.
        var top = new RgbaImage(2, 2, [0, 0, 0, 255, 255, 255, 255, 255, 255, 255, 255, 255, 0, 0, 0, 255]);

        // Act
        IReadOnlyList<RgbaImage> levels = MipChain.Build(top, new MipChainOptions(TextureKind.Diffuse));

        // Assert: linear 0.5 encodes to sRGB 188, not the gamma-space 128.
        Assert.Equal(188, levels[1].Pixels[0]);
    }

    [Fact]
    public void Build_DataKind_AveragesStoredValues()
    {
        // Arrange
        var top = new RgbaImage(2, 2, [0, 0, 0, 255, 255, 255, 255, 255, 255, 255, 255, 255, 0, 0, 0, 255]);

        // Act
        IReadOnlyList<RgbaImage> levels = MipChain.Build(top, new MipChainOptions(TextureKind.Specular));

        // Assert
        Assert.Equal(128, levels[1].Pixels[0]);
    }

    [Fact]
    public void Build_NormalMap_RenormalisesAveragedVectors()
    {
        // Arrange: two normals tilted ±45° in X; their average points straight up after renormalising.
        byte left = (byte)Math.Round((-0.7071 + 1) * 127.5);
        byte right = (byte)Math.Round((0.7071 + 1) * 127.5);
        byte up = (byte)Math.Round((0.7071 + 1) * 127.5);
        var top = new RgbaImage(2, 1, [left, 128, up, 255, right, 128, up, 255]);

        // Act
        IReadOnlyList<RgbaImage> levels = MipChain.Build(top, new MipChainOptions(TextureKind.Normal));

        // Assert: Z is unit length again (255), not the plain average (~218).
        Assert.InRange(levels[1].Pixels[2], 254, 255);
    }

    [Fact]
    public void Build_NonSquareTail_StopsAtOneByOne()
    {
        // Arrange
        RgbaImage top = ImagingTestData.Noise(8, 2);

        // Act
        IReadOnlyList<RgbaImage> levels = MipChain.Build(top, new MipChainOptions(TextureKind.Diffuse));

        // Assert
        Assert.Equal([(8, 2), (4, 1), (2, 1), (1, 1)], levels.Select(l => (l.Width, l.Height)).ToArray());
    }

    [Fact]
    public void Build_OpaqueTop_ForcesSplicedAlphaOpaque()
    {
        // Arrange
        RgbaImage top = Solid(32, 32, 1, 2, 3, 255);
        RgbaImage vanilla = Solid(8, 8, 9, 9, 9, 200);

        // Act
        IReadOnlyList<RgbaImage> levels = MipChain.Build(top, new MipChainOptions(TextureKind.Diffuse), [vanilla]);

        // Assert
        Assert.All(levels, level => Assert.All(Enumerable.Range(0, level.Width * level.Height), p => Assert.Equal(255, level.Pixels[(p * 4) + 3])));
    }

    [Fact]
    public void Build_AlphaTested_KeepsCoverageWithinTwoPercentAtEveryLevel()
    {
        // Arrange: thin cut-out strands, which plain box filtering thins out at distance.
        RgbaImage top = Foliage(256, 256);
        double reference = MipChain.Coverage(top, MipChain.DefaultAlphaThreshold);

        // Act
        IReadOnlyList<RgbaImage> levels = MipChain.Build(top, new MipChainOptions(TextureKind.Diffuse, PreserveCoverage: true));

        // Assert: every level with at least 64 pixels (smaller ones cannot express 2 % steps).
        Assert.All(levels.Where(l => l.Width * l.Height >= 64), level =>
            Assert.InRange(MipChain.Coverage(level, MipChain.DefaultAlphaThreshold), reference - 0.02, reference + 0.02));
    }

    [Fact]
    public void Build_AlphaTested_PushesNearThresholdAlphaAwayFromThreshold()
    {
        // Arrange
        RgbaImage top = Foliage(256, 256);

        // Act
        IReadOnlyList<RgbaImage> levels = MipChain.Build(top, new MipChainOptions(TextureKind.Diffuse, PreserveCoverage: true));

        // Assert: below level 0 no alpha sits within the BC7-safety margin of 128 (only 104 or 152 at the margin edges).
        int[] near = [.. levels.Skip(1).SelectMany(l => l.Pixels.Where((_, i) => i % 4 == 3)).Select(a => (int)a).Where(a => a > 104 && a < 152)];
        Assert.Empty(near);
    }

    [Fact]
    public void Build_AlphaTestedWithoutCoverage_LosesCoverage()
    {
        // Arrange
        RgbaImage top = Foliage(256, 256);
        double reference = MipChain.Coverage(top, MipChain.DefaultAlphaThreshold);

        // Act
        IReadOnlyList<RgbaImage> levels = MipChain.Build(top, new MipChainOptions(TextureKind.Diffuse));

        // Assert: the control case — without coverage scaling the strands thin out.
        Assert.True(Math.Abs(MipChain.Coverage(levels[3], MipChain.DefaultAlphaThreshold) - reference) > 0.02);
    }

    [Fact]
    public void Build_AlphaTestedSplicedLevels_KeepCoverage()
    {
        // Arrange: the vanilla mips have lost coverage (a faded vanilla chain); level 0 keeps full strands.
        RgbaImage top = Foliage(128, 128);
        RgbaImage vanilla = Foliage(32, 32);
        double reference = MipChain.Coverage(top, MipChain.DefaultAlphaThreshold);

        // Act
        IReadOnlyList<RgbaImage> levels = MipChain.Build(top, new MipChainOptions(TextureKind.Diffuse, PreserveCoverage: true), [vanilla]);

        // Assert
        Assert.All(levels.Where(l => l.Width * l.Height >= 64), level =>
            Assert.InRange(MipChain.Coverage(level, MipChain.DefaultAlphaThreshold), reference - 0.02, reference + 0.02));
    }

    [Fact]
    public void Build_DetailNotSmallerThanTop_IsIgnored()
    {
        // Arrange
        RgbaImage top = Solid(16, 16, 0, 0, 0, 255);
        RgbaImage detail = Solid(16, 16, 255, 255, 255, 255);

        // Act
        IReadOnlyList<RgbaImage> levels = MipChain.Build(top, new MipChainOptions(TextureKind.Diffuse), [detail]);

        // Assert
        Assert.Equal(0, levels[1].Pixels[0]);
    }

    [Fact]
    public void Build_TinyDetailWithWrongAspect_FallsBackToDownsampling()
    {
        // Arrange: a 2×2 "detail" under a 1024×512 output has the wrong aspect, which a top-unit tolerance used to accept.
        RgbaImage top = Solid(1024, 512, 0, 0, 0, 255);
        RgbaImage detail = Solid(2, 2, 255, 255, 255, 255);

        // Act
        IReadOnlyList<RgbaImage> levels = MipChain.Build(top, new MipChainOptions(TextureKind.Diffuse), [detail]);

        // Assert: the 2×1 and 1×1 levels come from the black output, not the white detail.
        Assert.Equal((0, 0), (levels[9].Pixels[0], levels[10].Pixels[0]));
    }

    [Fact]
    public void Build_NonPowerOfTwoTarget_ResamplesNearestLargerDetailLevel()
    {
        // Arrange: 96×96 output over a 64×64 source — no output level matches a vanilla size above 48.
        RgbaImage top = Solid(96, 96, 0, 0, 0, 255);
        RgbaImage vanilla = Solid(64, 64, 90, 90, 90, 255);

        // Act
        IReadOnlyList<RgbaImage> levels = MipChain.Build(top, new MipChainOptions(TextureKind.Diffuse), [vanilla]);

        // Assert: 48×48 is resampled from the 64×64 vanilla level.
        Assert.Equal((48, 48), (levels[1].Width, levels[1].Height));
        Assert.Equal(90, levels[1].Pixels[0]);
    }

    private static RgbaImage Solid(int width, int height, byte r, byte g, byte b, byte a)
    {
        var image = new RgbaImage(width, height);
        for (int i = 0; i < image.Pixels.Length; i += 4)
        {
            image.Pixels[i] = r;
            image.Pixels[i + 1] = g;
            image.Pixels[i + 2] = b;
            image.Pixels[i + 3] = a;
        }

        return image;
    }

    private static List<RgbaImage> Chain(RgbaImage top, int count, bool opaque = false)
    {
        if (opaque)
        {
            for (int i = 3; i < top.Pixels.Length; i += 4)
            {
                top.Pixels[i] = 255;
            }
        }

        var chain = new List<RgbaImage> { top };
        for (int k = 1; k < count; k++)
        {
            (int w, int h) = MipChain.LevelSize(top.Width, top.Height, k);
            chain.Add(MipChain.Downsample(chain[k - 1], w, h, TextureKind.Specular));
        }

        return chain;
    }

    private static RgbaImage Foliage(int width, int height)
    {
        var image = new RgbaImage(width, height);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = ((y * width) + x) * 4;
                image.Pixels[i] = 120;
                image.Pixels[i + 1] = 140;
                image.Pixels[i + 2] = 60;
                // Foliage-like cut-out: fine slanted strands (averaged away by the box filter) over broad clumps.
                double strands = 0.35 * Math.Sin((0.9 * x) + (0.7 * y));
                double clumps = 0.45 * Math.Sin(0.05 * x) * Math.Sin((0.07 * y) + 1.0);
                image.Pixels[i + 3] = (byte)Math.Clamp(255.0 * (strands + clumps + 0.25), 0, 255);
            }
        }

        return image;
    }
}
