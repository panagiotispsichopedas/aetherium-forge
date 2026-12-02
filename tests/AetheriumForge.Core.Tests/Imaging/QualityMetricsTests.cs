using AetheriumForge.Core.Imaging;
using AetheriumForge.Core.Imaging.Quality;

namespace AetheriumForge.Core.Tests.Imaging;

public sealed class QualityMetricsTests
{
    [Fact]
    public void LumaShift_BrighterOutput_ReturnsPercent()
    {
        // Arrange
        PlanarImage vanilla = Plane(8, 8, (_, _) => 0.5f);
        PlanarImage output = Plane(32, 32, (_, _) => 0.52f);

        // Act
        double shift = QualityMetrics.LumaShift(vanilla, output);

        // Assert
        Assert.Equal(4.0, shift, 1e-4);
    }

    [Fact]
    public void Luma_RgbImage_UsesRec709Weights()
    {
        // Arrange
        var image = new RgbaImage(1, 1, [255, 0, 0, 255]);

        // Act
        PlanarImage luma = QualityMetrics.Luma(image);

        // Assert
        Assert.Equal(0.2126f, luma.Data[0], 1e-6f);
    }

    [Fact]
    public void LocalContrast_HalvedContrastSameSize_ReturnsHalf()
    {
        // Arrange
        PlanarImage vanilla = Texture(32, 32);
        PlanarImage output = Plane(32, 32, (x, y) => 0.5f + (0.5f * (vanilla.Data[(y * 32) + x] - 0.5f)));

        // Act
        double contrast = QualityMetrics.LocalContrast(vanilla, output);

        // Assert
        Assert.Equal(0.5, contrast, 1e-5);
    }

    [Fact]
    public void DetailVsLanczos_PlainLanczosUpscale_ReturnsOne()
    {
        // Arrange
        PlanarImage vanilla = Texture(32, 32);
        PlanarImage output = ImageOps.Resize(vanilla, 128, 128, ResizeFilter.Lanczos3);

        // Act
        double detail = QualityMetrics.DetailVsLanczos(vanilla, output);

        // Assert
        Assert.Equal(1.0, detail, 1e-9);
    }

    [Fact]
    public void LaplacianVariance_BlockInteriorOnly_IgnoresBlockEdges()
    {
        // Arrange: a 4-pixel staircase (constant inside each 4-wide block), so the Laplacian is non-zero only at block edges.
        PlanarImage stairs = Plane(16, 16, (x, _) => (x / 4) * 0.1f);

        // Act
        double inner = QualityMetrics.LaplacianVariance(stairs, blockInteriorOnly: true);

        // Assert
        Assert.Equal(0.0, inner, 1e-12);
    }

    [Fact]
    public void AtDistance_NearestNeighbourUpscale_ReturnsOne()
    {
        // Arrange: every vanilla pixel repeated 4×4, so the box mip chain gives the vanilla image back.
        PlanarImage vanilla = Texture(16, 16);
        PlanarImage output = Plane(64, 64, (x, y) => vanilla.Data[((y / 4) * 16) + (x / 4)]);

        // Act
        double distance = QualityMetrics.AtDistance(vanilla, output);

        // Assert
        Assert.Equal(1.0, distance, 1e-5);
    }

    [Fact]
    public void Ssim_IdenticalPlanes_ReturnsOne()
    {
        // Arrange
        PlanarImage plane = Texture(24, 24);

        // Act
        double ssim = QualityMetrics.Ssim(plane, plane);

        // Assert
        Assert.Equal(1.0, ssim, 1e-9);
    }

    [Fact]
    public void Ssim_InvertedPlane_ReturnsLow()
    {
        // Arrange
        PlanarImage plane = Texture(24, 24);
        PlanarImage inverted = Plane(24, 24, (x, y) => 1f - plane.Data[(y * 24) + x]);

        // Act
        double ssim = QualityMetrics.Ssim(plane, inverted);

        // Assert
        Assert.InRange(ssim, -1.0, 0.0);
    }

    [Fact]
    public void BlockGrid_SmoothRamp_ReturnsOne()
    {
        // Arrange
        PlanarImage vanilla = Plane(8, 8, (_, _) => 0.5f);
        PlanarImage output = Plane(32, 4, (x, _) => x * 0.01f);

        // Act
        double grid = QualityMetrics.BlockGrid(vanilla, output);

        // Assert
        Assert.Equal(1.0, grid, 1e-4);
    }

    [Fact]
    public void BlockGrid_StepsOnSourceBlockEdges_ReturnsStepRatio()
    {
        // Arrange: 4× output; source blocks are 16 output pixels wide. A ramp of 0.01 per pixel plus an extra 0.04 at each boundary.
        PlanarImage vanilla = Plane(8, 8, (_, _) => 0.5f);
        PlanarImage output = Plane(32, 4, (x, _) => (x * 0.01f) + ((x / 16) * 0.04f));

        // Act
        double grid = QualityMetrics.BlockGrid(vanilla, output);

        // Assert: boundary gradient 0.05 against 0.01 inside.
        Assert.Equal(5.0, grid, 1e-3);
    }

    [Theory]
    [InlineData(4, 0.0)]
    [InlineData(20, 1.0)]
    public void NewDetail_SingleFrequency_ReturnsShareAboveNyquist(int cyclesPerImage, double expected)
    {
        // Arrange: a 16-pixel source has its Nyquist at 8 cycles per image.
        PlanarImage vanilla = Plane(16, 16, (_, _) => 0.5f);
        PlanarImage output = Plane(64, 64, (x, _) => 0.5f + (0.2f * (float)Math.Cos(2 * Math.PI * cyclesPerImage * x / 64)));

        // Act
        double share = QualityMetrics.NewDetail(vanilla, output);

        // Assert
        Assert.Equal(expected, share, 1e-4);
    }

    [Fact]
    public void NewDetail_EqualPowerBelowAndAbove_ReturnsHalf()
    {
        // Arrange
        PlanarImage vanilla = Plane(16, 16, (_, _) => 0.5f);
        PlanarImage output = Plane(64, 64, (x, y) => 0.5f + (0.2f * (float)Math.Cos(2 * Math.PI * 4 * x / 64)) + (0.2f * (float)Math.Cos(2 * Math.PI * 20 * y / 64)));

        // Act
        double share = QualityMetrics.NewDetail(vanilla, output);

        // Assert
        Assert.Equal(0.5, share, 1e-4);
    }

    [Fact]
    public void Measure_PlainLanczosUpscale_EqualsTheLanczosCeiling()
    {
        // Arrange
        PlanarImage vanilla = Texture(32, 32);
        PlanarImage output = ImageOps.Resize(vanilla, 128, 128, ResizeFilter.Lanczos3);

        // Act
        QualityReport report = QualityMetrics.Measure(vanilla, output);

        // Assert
        Assert.Equal((report.LanczosLocalContrast, report.LanczosSsim, true), (report.LocalContrast, report.Ssim, report.MeetsQ2Targets));
    }

    [Fact]
    public void MeetsQ2Targets_SsimMoreThanMarginBelowCeiling_IsFalse()
    {
        // Arrange
        var report = new QualityReport(0.0, 0.97, 1.0, 0.6, 0.979, 1.0, 0.05) { LanczosLocalContrast = 0.975, LanczosSsim = 0.99 };

        // Act
        bool meets = report.MeetsQ2Targets;

        // Assert
        Assert.False(meets);
    }

    private static PlanarImage Plane(int width, int height, Func<int, int, float> value) => ImagingTestData.Planar(1, width, height, (_, x, y) => value(x, y));

    private static PlanarImage Texture(int width, int height) => QualityMetrics.Luma(SyntheticTexture.Source(width, height));

    [Fact]
    public void BlockGrid_NonIntegerRatioSmoothRamp_ReturnsOne()
    {
        // Arrange: 2.5× (8 → 20), so source columns are 2 or 3 output pixels wide.
        PlanarImage vanilla = Plane(8, 8, (_, _) => 0.5f);
        PlanarImage output = Plane(20, 4, (x, _) => x * 0.01f);

        // Act
        double grid = QualityMetrics.BlockGrid(vanilla, output);

        // Assert
        Assert.Equal(1.0, grid, 1e-4);
    }

    [Fact]
    public void NewDetail_NonPowerOfTwoSmoothImage_IgnoresThePaddingStep()
    {
        // Arrange: a smooth ramp at 60×60 (padded to 64); without the border taper the step into the padding reads as new detail.
        PlanarImage vanilla = Plane(15, 15, (_, _) => 0.5f);
        PlanarImage output = Plane(60, 60, (x, y) => 0.2f + (0.01f * (x + y)));

        // Act
        double share = QualityMetrics.NewDetail(vanilla, output);

        // Assert
        Assert.InRange(share, 0.0, 0.02);
    }

    [Fact]
    public void AtDistance_NonPowerOfTwoRatio_ResizesTheLastStep()
    {
        // Arrange: 3× nearest-neighbour; one box halving (48 → 24) then a Lanczos step to 16.
        PlanarImage vanilla = Texture(16, 16);
        PlanarImage output = Plane(48, 48, (x, y) => vanilla.Data[((y / 3) * 16) + (x / 3)]);

        // Act
        double distance = QualityMetrics.AtDistance(vanilla, output);

        // Assert: close to vanilla (the old halving loop compared a 12×12 mip against 16×16 vanilla).
        Assert.InRange(distance, 0.7, 1.1);
    }
}
