using AetheriumForge.Core.Imaging;
using AetheriumForge.Core.Textures;

namespace AetheriumForge.Core.Tests.Imaging;

/// <summary>
/// Encodes spliced mip chains with the real texconv on the CPU (<c>-nogpu</c>). Skipped unless <c>AETHERIUM_TEXCONV</c> points to texconv.exe.
/// Synthetic images only.
/// </summary>
public sealed class MipChainIntegrationTests
{
    private static Texconv Create()
    {
        string? path = ImagingTestData.TexconvPath;
        Assert.SkipUnless(path is not null, $"Set {ImagingTestData.TexconvVariable} to texconv.exe to run texconv integration tests.");
        return new Texconv(new TexconvOptions { ExecutablePath = path!, UseGpu = false });
    }

    [Fact]
    public async Task EncodeBc7MipChainAsync_SplicedChain_KeepsEveryLevelAndHeader()
    {
        // Arrange: a 256×128 output over a 64×32 "vanilla" chain.
        Texconv texconv = Create();
        using var folder = new TempFolder();
        IReadOnlyList<RgbaImage> vanilla = MipChain.Build(ImagingTestData.Noise(64, 32), new MipChainOptions(TextureKind.Specular));
        IReadOnlyList<RgbaImage> levels = MipChain.Build(ImagingTestData.Gradient(256, 128, opaque: true), new MipChainOptions(TextureKind.Diffuse), vanilla);
        string output = Path.Combine(folder.Path, "out.dds");

        // Act
        await texconv.EncodeBc7MipChainAsync(levels, output, Path.Combine(folder.Path, "work"), srgb: false, TestContext.Current.CancellationToken);

        // Assert: BC7_UNORM (98), 256×128, 9 levels, and the data size of a full BC7 chain (tail levels padded to one 4×4 block).
        byte[] dds = await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken);
        Assert.True(DdsHeader.TryParse(dds, out DdsHeader header));
        int blocks = Enumerable.Range(0, 9).Sum(k => Math.Max(1, ((256 >> k) + 3) / 4) * Math.Max(1, ((Math.Max(1, 128 >> k)) + 3) / 4));
        Assert.Equal((256, 128, 9, 98, 148 + (blocks * 16)), (header.Width, header.Height, header.MipCount, header.DxgiFormat, dds.Length));
    }

    [Fact]
    public async Task EncodeBc7MipChainAsync_SplicedLevels_MatchVanillaEncodedAlone()
    {
        // Arrange
        Texconv texconv = Create();
        using var folder = new TempFolder();
        string work = Path.Combine(folder.Path, "work");
        IReadOnlyList<RgbaImage> vanilla = MipChain.Build(ImagingTestData.Noise(64, 32), new MipChainOptions(TextureKind.Specular));
        IReadOnlyList<RgbaImage> levels = MipChain.Build(ImagingTestData.Gradient(256, 128), new MipChainOptions(TextureKind.Specular), vanilla);
        string spliced = Path.Combine(folder.Path, "spliced.dds");
        string alone = Path.Combine(folder.Path, "vanilla.dds");

        // Act: BC7 is deterministic per block with the same settings, so a level compresses the same inside either chain.
        await texconv.EncodeBc7MipChainAsync(levels, spliced, work, srgb: false, TestContext.Current.CancellationToken);
        await texconv.EncodeBc7MipChainAsync(vanilla, alone, work, srgb: false, TestContext.Current.CancellationToken);
        IReadOnlyList<RgbaImage> splicedDecoded = await texconv.DecodeMipChainAsync(spliced, work, TestContext.Current.CancellationToken);
        IReadOnlyList<RgbaImage> aloneDecoded = await texconv.DecodeMipChainAsync(alone, work, TestContext.Current.CancellationToken);

        // Assert: output levels 2.. are the vanilla levels 0.. after the same re-encode.
        Assert.Equal(aloneDecoded.Select(l => l.Pixels), splicedDecoded.Skip(2).Select(l => l.Pixels));
    }

    [Fact]
    public async Task DecodeMipChainAsync_SourceWithoutMips_ReturnsOneLevel()
    {
        // Arrange
        Texconv texconv = Create();
        using var folder = new TempFolder();
        string source = Path.Combine(folder.Path, "flat.dds");
        await RawDds.WriteAsync(ImagingTestData.Noise(32, 16), source, TestContext.Current.CancellationToken);

        // Act
        IReadOnlyList<RgbaImage> levels = await texconv.DecodeMipChainAsync(source, Path.Combine(folder.Path, "work"), TestContext.Current.CancellationToken);

        // Assert: texconv must not invent mips for a flat source.
        Assert.Single(levels);
    }

    [Fact]
    public async Task EncodeBc7MipChainAsync_AlphaTested_CoverageSurvivesBc7()
    {
        // Arrange
        Texconv texconv = Create();
        using var folder = new TempFolder();
        string work = Path.Combine(folder.Path, "work");
        RgbaImage top = Foliage(256, 256);
        double reference = MipChain.Coverage(top, MipChain.DefaultAlphaThreshold);
        IReadOnlyList<RgbaImage> levels = MipChain.Build(top, new MipChainOptions(TextureKind.Diffuse, PreserveCoverage: true));
        string output = Path.Combine(folder.Path, "cutout.dds");

        // Act
        await texconv.EncodeBc7MipChainAsync(levels, output, work, srgb: false, TestContext.Current.CancellationToken);
        IReadOnlyList<RgbaImage> decoded = await texconv.DecodeMipChainAsync(output, work, TestContext.Current.CancellationToken);

        // Assert
        Assert.All(decoded.Where(l => l.Width * l.Height >= 64), level =>
            Assert.InRange(MipChain.Coverage(level, MipChain.DefaultAlphaThreshold), reference - 0.02, reference + 0.02));
    }

    private static RgbaImage Foliage(int width, int height)
    {
        var image = new RgbaImage(width, height);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = ((y * width) + x) * 4;
                image.Pixels[i] = 90;
                image.Pixels[i + 1] = 130;
                image.Pixels[i + 2] = 40;
                double strands = 0.35 * Math.Sin((0.9 * x) + (0.7 * y));
                double clumps = 0.45 * Math.Sin(0.05 * x) * Math.Sin((0.07 * y) + 1.0);
                image.Pixels[i + 3] = (byte)Math.Clamp(255.0 * (strands + clumps + 0.25), 0, 255);
            }
        }

        return image;
    }
}
