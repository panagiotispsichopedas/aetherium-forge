using AetheriumForge.App.Pages.Compare;
using AetheriumForge.Core.Imaging;
using AetheriumForge.Core.Pipeline;
using AetheriumForge.Core.Rules;
using AetheriumForge.Core.Tests.Imaging;
using AetheriumForge.Core.Textures;

namespace AetheriumForge.Core.Tests.App.Compare;

public sealed class PreviewMergeTests
{
    [Fact]
    public void Input_PreviewSample_CarriesTheSourceSizeSoTheMergeRuns()
    {
        // Arrange: the model drifted a flat 0.4 source to 0.8.
        var request = new PreviewRequest(@"textures\a.dds", "a.bsa", TextureKind.Diffuse, 64, 64, "m");
        var sample = new PreviewSample(request, new RgbaImage(16, 16), Constant(0.8f, 64), Constant(0.4f, 64), null, usedModel: true);

        // Act
        RgbaImage rendered = LookRenderer.Render(sample.Input, LookSettings.Neutral);

        // Assert: 0.4 × 255 = 102.
        Assert.Equal(102, rendered.Pixels[0]);
    }

    [Theory]
    [InlineData(TextureKind.Diffuse, 1.0, 1.0)]
    [InlineData(TextureKind.Normal, 1.0, 1.0)]
    [InlineData(TextureKind.Diffuse, 0.6, 0.4)]
    public void Render_PreviewAtTargetSize_MatchesTheTextureProcessor(TextureKind kind, double anchor, double strength)
    {
        // Arrange: a 4× fake model output and a 2× target; the processor merges at 4× before resizing, the preview after.
        PlanarImage source = SyntheticTexture.Source(48, 48);
        PlanarImage model = SyntheticTexture.FakeModel(source, 4);
        LookSettings look = LookSettings.Neutral with { SourceAnchor = anchor, AiStrength = strength };
        var job = new TextureJob(@"textures\t\a.dds", "a.bsa", kind, 96, 96, "m", 1.0, Look: look);
        var input = new LookInput(
            ImageOps.Resize(model, 96, 96, ResizeFilter.Lanczos3),
            ImageOps.Resize(source, 96, 96, ResizeFilter.Lanczos3),
            null,
            kind,
            48,
            48);

        // Act
        byte[] processed = TextureProcessor.PostProcess(job, model, null, source).Pixels;
        byte[] previewed = LookRenderer.Render(input, look).Pixels;

        // Assert: away from the edges, the mean difference stays well under one 8-bit step.
        Assert.InRange(MeanAbsoluteDifference(processed, previewed, 96, 16), 0.0, 0.5);
    }

    private static PlanarImage Constant(float value, int size) => ImagingTestData.Planar(3, size, size, (_, _, _) => value);

    private static double MeanAbsoluteDifference(byte[] a, byte[] b, int width, int margin)
    {
        double sum = 0;
        int count = 0;
        for (int y = margin; y < width - margin; y++)
        {
            for (int x = margin; x < width - margin; x++)
            {
                for (int c = 0; c < 3; c++)
                {
                    int i = (((y * width) + x) * 4) + c;
                    sum += Math.Abs(a[i] - b[i]);
                    count++;
                }
            }
        }

        return sum / count;
    }
}
