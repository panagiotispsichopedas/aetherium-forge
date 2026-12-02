using AetheriumForge.Core.Imaging;
using AetheriumForge.Core.Pipeline;
using AetheriumForge.Core.Rules;
using AetheriumForge.Core.Textures;

namespace AetheriumForge.Core.Tests.Pipeline;

/// <summary>The texture processor's own mip chain and vanilla splice (IMPLEMENTATION_GUIDE §9a Q3).</summary>
public sealed class TextureProcessorMipSpliceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"af-splice-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task ProcessAsync_SpliceOn_LowerLevelsAreVanillaMips()
    {
        // Arrange: a 16×8 source whose stored mips are a different colour than its top level.
        List<RgbaImage> vanilla = VanillaChain();
        var (processor, codec) = Create(vanilla);

        // Act
        await processor.ProcessAsync(Job(TextureKind.Diffuse, look: null), null, PauseToken.None, TestContext.Current.CancellationToken);

        // Assert: 64×32 → 7 levels; levels 2.. are the 16×8 vanilla chain.
        Assert.Equal(vanilla.Select(l => l.Pixels), codec.EncodedLevels!.Skip(2).Select(l => l.Pixels));
    }

    [Fact]
    public async Task ProcessAsync_SpliceOff_EveryLevelComesFromTheOutput()
    {
        // Arrange
        var (processor, codec) = Create(VanillaChain());

        // Act
        await processor.ProcessAsync(Job(TextureKind.Diffuse, LookSettings.Neutral with { MipSplice = false }), null, PauseToken.None, TestContext.Current.CancellationToken);

        // Assert: the full 7-level chain, all the top level's colour (the vanilla mips' blue never appears).
        Assert.Equal((7, 200), (codec.EncodedLevels!.Count, (int)codec.EncodedLevels[4].Pixels[0]));
    }

    [Fact]
    public async Task ProcessAsync_SpliceWithColourGrading_GradesSplicedLevels()
    {
        // Arrange
        List<RgbaImage> vanilla = VanillaChain();
        var (processor, codec) = Create(vanilla);
        var look = LookSettings.Neutral with { Brightness = 0.2 };

        // Act
        await processor.ProcessAsync(Job(TextureKind.Diffuse, look), null, PauseToken.None, TestContext.Current.CancellationToken);

        // Assert: the spliced 16×8 level gets the same per-pixel grade as the processed top, so there is no mip pop.
        var rgb = ImageOps.ToPlanarRgb(vanilla[0]);
        byte[] expected = LookRenderer.Render(new LookInput(rgb, rgb, null, TextureKind.Diffuse), look).Pixels;
        Assert.Equal(expected, codec.EncodedLevels![2].Pixels);
    }

    [Fact]
    public async Task ProcessAsync_CustomDetailSource_IsSpliced()
    {
        // Arrange: a Q6-style source returning just a cleaned level 0.
        var cleaned = Solid(16, 8, 7, 7, 7, 255);
        var (processor, codec) = Create(VanillaChain(), new FixedDetailSource(cleaned));

        // Act
        await processor.ProcessAsync(Job(TextureKind.Diffuse, look: null), null, PauseToken.None, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal((7, 7), (codec.EncodedLevels![2].Pixels[0], codec.EncodedLevels[6].Pixels[0]));
    }

    [Fact]
    public void PrepareDetailLevels_OpaqueNormalWithSpecularScale_AddsScaledAlpha()
    {
        // Arrange: an opaque normal map has no alpha plane; its specular is 1 everywhere and must still be scaled.
        var job = Job(TextureKind.Normal, LookSettings.Neutral with { SpecularScale = 0.5 });
        RgbaImage level = Solid(4, 4, 128, 128, 255, 255);

        // Act
        IReadOnlyList<RgbaImage> prepared = TextureProcessor.PrepareDetailLevels(job, [level]);

        // Assert
        Assert.Equal(128, prepared[0].Pixels[3]);
    }

    [Fact]
    public async Task EncodeBc7MipChainAsync_DefaultImplementationWithSeveralLevels_Throws()
    {
        // Arrange: a codec that does not override the chain encode.
        ITextureCodec codec = new LevelZeroOnlyCodec();

        // Act + Assert: it must not silently drop levels 1..n.
        await Assert.ThrowsAsync<NotSupportedException>(() => codec.EncodeBc7MipChainAsync([new RgbaImage(2, 2), new RgbaImage(1, 1)], "o.dds", "w", srgb: false, TestContext.Current.CancellationToken));
    }

    private static TextureJob Job(TextureKind kind, LookSettings? look) =>
        new(@"textures\test\a.dds", "Skyrim - Textures0.bsa", kind, 64, 32, "fake", 1.0, Look: look);

    private static List<RgbaImage> VanillaChain()
    {
        var chain = new List<RgbaImage> { Solid(16, 8, 200, 100, 50, 255) };
        for (int k = 1; k < MipChain.LevelCount(16, 8); k++)
        {
            (int w, int h) = MipChain.LevelSize(16, 8, k);
            chain.Add(Solid(w, h, 10, 20, (byte)(200 + k), 255));
        }

        return chain;
    }

    private static RgbaImage Solid(int width, int height, byte r, byte g, byte b, byte a)
    {
        var image = new RgbaImage(width, height);
        for (var i = 0; i < image.Pixels.Length; i += 4)
        {
            image.Pixels[i] = r;
            image.Pixels[i + 1] = g;
            image.Pixels[i + 2] = b;
            image.Pixels[i + 3] = a;
        }

        return image;
    }

    private (TextureProcessor Processor, ChainCodec Codec) Create(IReadOnlyList<RgbaImage> chain, IMipDetailSource? detail = null)
    {
        var work = Path.Combine(_root, "work");
        Directory.CreateDirectory(work);
        var codec = new ChainCodec(chain);
        var processor = new TextureProcessor(new OneSource(), codec, _ => new NearestUpscaler(), Path.Combine(_root, "out"), work, mipDetail: detail);
        return (processor, codec);
    }

    private sealed class FixedDetailSource(RgbaImage level0) : IMipDetailSource
    {
        public IReadOnlyList<RgbaImage>? GetLevels(TextureJob job, IReadOnlyList<RgbaImage> sourceLevels) => [level0];
    }

    private sealed class LevelZeroOnlyCodec : ITextureCodec
    {
        public Task<RgbaImage> DecodeAsync(string ddsPath, string workFolder, CancellationToken ct = default) => Task.FromResult(new RgbaImage(1, 1));

        public Task EncodeBc7Async(RgbaImage image, string outputDdsPath, string workFolder, bool srgb, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class OneSource : ITextureSource
    {
        public Task<byte[]> ReadAsync(string path, string archiveName, CancellationToken cancellationToken = default) => Task.FromResult(new byte[] { 1 });
    }

    private sealed class ChainCodec(IReadOnlyList<RgbaImage> chain) : ITextureCodec
    {
        public IReadOnlyList<RgbaImage>? EncodedLevels { get; private set; }

        public Task<RgbaImage> DecodeAsync(string ddsPath, string workFolder, CancellationToken ct = default) => Task.FromResult(chain[0]);

        public Task<IReadOnlyList<RgbaImage>> DecodeMipChainAsync(string ddsPath, string workFolder, CancellationToken ct = default) => Task.FromResult(chain);

        public Task EncodeBc7Async(RgbaImage image, string outputDdsPath, string workFolder, bool srgb, CancellationToken ct = default) =>
            throw new InvalidOperationException("The processor must encode the whole chain.");

        public async Task EncodeBc7MipChainAsync(IReadOnlyList<RgbaImage> levels, string outputDdsPath, string workFolder, bool srgb, CancellationToken ct = default)
        {
            EncodedLevels = levels;
            Directory.CreateDirectory(Path.GetDirectoryName(outputDdsPath)!);
            await File.WriteAllBytesAsync(outputDdsPath, [0x44, 0x44, 0x53, 0x20], ct);
        }
    }

    private sealed class NearestUpscaler : IUpscaler
    {
        public string ModelName => "fake";

        public int Scale => 4;

        public void Dispose()
        {
        }

        public Task<PlanarImage> UpscaleAsync(PlanarImage rgb, IProgress<TileProgress>? progress, PauseToken pause, CancellationToken cancellationToken)
        {
            var output = new PlanarImage(rgb.Channels, rgb.Width * Scale, rgb.Height * Scale);
            for (var c = 0; c < rgb.Channels; c++)
            {
                for (var y = 0; y < output.Height; y++)
                {
                    for (var x = 0; x < output.Width; x++)
                    {
                        output.Data[output.IndexOf(c, x, y)] = rgb.Data[rgb.IndexOf(c, x / Scale, y / Scale)];
                    }
                }
            }

            return Task.FromResult(output);
        }
    }
}
