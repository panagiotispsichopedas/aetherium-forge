using AetheriumForge.Core.Imaging;
using AetheriumForge.Core.Pipeline;
using AetheriumForge.Core.Textures;

namespace AetheriumForge.Core.Tests.Imaging;

public sealed class NormalRg0Tests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static PlanarImage Pixel(float r, float g, float b) => new(3, 1, 1, [r, g, b]);

    [Theory]
    [InlineData(0.5f, 0.5f, 1.0f)]   // flat: x = y = 0 → z = 1
    [InlineData(1.0f, 0.5f, 0.5f)]   // x = 1 → z = 0
    [InlineData(1.0f, 1.0f, 0.5f)]   // |xy| > 1 → z clamped to 0
    [InlineData(0.8f, 0.5f, 0.9f)]   // x = 0.6 → z = 0.8
    public void RebuildNormalBlue_Xy_SetsBlueFromUnitZ(float r, float g, float expectedBlue)
    {
        // Arrange
        var image = Pixel(r, g, 0f);

        // Act
        ImageOps.RebuildNormalBlue(image);

        // Assert
        Assert.Equal(expectedBlue, image.Data[2], 4);
    }

    [Fact]
    public void RebuildNormalBlue_KeepsRedAndGreen()
    {
        // Arrange
        var image = Pixel(0.8f, 0.3f, 0f);

        // Act
        ImageOps.RebuildNormalBlue(image);

        // Assert
        Assert.Equal((0.8f, 0.3f), (image.Data[0], image.Data[1]));
    }

    [Fact]
    public void WithZeroBlue_ReturnsCopyWithBlueZero()
    {
        // Arrange
        var image = Pixel(0.2f, 0.4f, 0.9f);

        // Act
        var zeroed = ImageOps.WithZeroBlue(image);

        // Assert
        Assert.Equal((0.2f, 0.4f, 0f, 0.9f), (zeroed.Data[0], zeroed.Data[1], zeroed.Data[2], image.Data[2]));
    }

    [Fact]
    public async Task UpscaleTextureAsync_Rg0ModelOnNormalMap_ZeroesBlueInAndRebuildsItOut()
    {
        // Arrange
        var upscaler = new RecordingUpscaler(rg0: true);

        // Act
        var output = await upscaler.UpscaleTextureAsync(Pixel(0.5f, 0.5f, 0.9f), TextureKind.Normal, null, PauseToken.None, Ct);

        // Assert
        Assert.Equal((0f, 1f), (upscaler.InputBlue, output.Data[2 * 4]));
    }

    [Theory]
    [InlineData(true, TextureKind.Diffuse)]
    [InlineData(false, TextureKind.Normal)]
    public async Task UpscaleTextureAsync_OtherCases_PassThrough(bool rg0, TextureKind kind)
    {
        // Arrange
        var upscaler = new RecordingUpscaler(rg0);

        // Act
        var output = await upscaler.UpscaleTextureAsync(Pixel(0.5f, 0.5f, 0.9f), kind, null, PauseToken.None, Ct);

        // Assert
        Assert.Equal((0.9f, 0.9f), (upscaler.InputBlue, output.Data[2 * 4]));
    }

    /// <summary>A ×2 nearest-neighbour upscaler that records the blue value it was given.</summary>
    private sealed class RecordingUpscaler(bool rg0) : IUpscaler
    {
        public float InputBlue { get; private set; } = float.NaN;

        public string ModelName => "rg";

        public int Scale => 2;

        public bool UsesRg0Normals => rg0;

        public Task<PlanarImage> UpscaleAsync(PlanarImage rgb, IProgress<TileProgress>? progress, PauseToken pause, CancellationToken cancellationToken)
        {
            InputBlue = rgb.Data[2];
            var output = new PlanarImage(3, 2, 2);
            for (var c = 0; c < 3; c++)
            {
                Array.Fill(output.Data, rgb.Data[c], c * 4, 4);
            }

            return Task.FromResult(output);
        }

        public void Dispose()
        {
        }
    }
}
