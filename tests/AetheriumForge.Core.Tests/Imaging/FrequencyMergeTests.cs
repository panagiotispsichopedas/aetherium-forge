using System.Diagnostics;
using AetheriumForge.Core.Imaging;

namespace AetheriumForge.Core.Tests.Imaging;

public sealed class FrequencyMergeTests
{
    [Theory]
    [InlineData(1.0, 1.0)]
    [InlineData(0.5, 0.3)]
    [InlineData(0.0, 0.0)]
    public void Apply_ConstantColour_ReturnsSameColour(double anchor, double strength)
    {
        // Arrange: a non-power-of-two size also exercises the mirror padding.
        PlanarImage flat = ImagingTestData.Planar(3, 60, 44, (c, _, _) => 0.2f + (0.25f * c));

        // Act
        PlanarImage merged = FrequencyMerge.Apply(flat, flat, 15, 11, anchor, strength);

        // Assert
        Assert.All(Enumerable.Range(0, merged.Data.Length), i => Assert.Equal(flat.Data[i], merged.Data[i], 1e-5f));
    }

    [Fact]
    public void Apply_NeutralLookOnDarkenedModel_LumaDriftWithinHalfPercent()
    {
        // Arrange: the fake model is 4 % darker than the source.
        PlanarImage source = SyntheticTexture.Source(64, 64);
        PlanarImage model = SyntheticTexture.FakeModel(source, 4);
        PlanarImage lanczos = ImageOps.Resize(source, model.Width, model.Height, ResizeFilter.Lanczos3);

        // Act
        PlanarImage merged = FrequencyMerge.Apply(model, lanczos, source.Width, source.Height, 1.0, 1.0);

        // Assert
        double shift = 100 * ((SyntheticTexture.Mean(SyntheticTexture.Luma(merged)) / SyntheticTexture.Mean(SyntheticTexture.Luma(source))) - 1);
        Assert.InRange(shift, -0.5, 0.5);
    }

    [Fact]
    public void Apply_AnchorZeroStrengthOne_ReturnsModelOutput()
    {
        // Arrange
        PlanarImage source = SyntheticTexture.Source(32, 32);
        PlanarImage model = SyntheticTexture.FakeModel(source, 4);
        PlanarImage lanczos = ImageOps.Resize(source, model.Width, model.Height, ResizeFilter.Lanczos3);

        // Act
        PlanarImage merged = FrequencyMerge.Apply(model, lanczos, source.Width, source.Height, 0.0, 1.0);

        // Assert
        Assert.Equal(model.Data, merged.Data);
    }

    [Fact]
    public void Apply_AnchorOneStrengthZero_ReturnsLanczos()
    {
        // Arrange
        PlanarImage source = SyntheticTexture.Source(32, 32);
        PlanarImage model = SyntheticTexture.FakeModel(source, 4);
        PlanarImage lanczos = ImageOps.Resize(source, model.Width, model.Height, ResizeFilter.Lanczos3);

        // Act
        PlanarImage merged = FrequencyMerge.Apply(model, lanczos, source.Width, source.Height, 1.0, 0.0);

        // Assert
        Assert.All(Enumerable.Range(0, merged.Data.Length), i => Assert.Equal(lanczos.Data[i], merged.Data[i], 1e-6f));
    }

    [Fact]
    public void Apply_NeutralLook_KeepsModelDetailAboveSourceNyquist()
    {
        // Arrange: a flat source, and a model output that adds a checkerboard at the output Nyquist (4× the source Nyquist).
        PlanarImage lanczos = ImagingTestData.Planar(3, 64, 64, (_, _, _) => 0.5f);
        PlanarImage model = ImagingTestData.Planar(3, 64, 64, (_, x, y) => 0.45f + (((x + y) % 2 == 0) ? 0.05f : -0.05f));

        // Act: the model's band below the source Nyquist (its −0.05 offset) is replaced, its checkerboard is kept.
        PlanarImage merged = FrequencyMerge.Apply(model, lanczos, 16, 16, 1.0, 1.0);

        // Assert
        Assert.All(Enumerable.Range(0, merged.Data.Length), i => Assert.Equal(model.Data[i] + 0.05f, merged.Data[i], 1e-5f));
    }

    [Fact]
    public void Apply_NormalMapChannels_LeavesLaterChannelsUntouched()
    {
        // Arrange
        PlanarImage source = SyntheticTexture.Source(16, 16);
        PlanarImage model = SyntheticTexture.FakeModel(source, 4);
        PlanarImage lanczos = ImageOps.Resize(source, model.Width, model.Height, ResizeFilter.Lanczos3);
        int plane = model.Width * model.Height;

        // Act
        PlanarImage merged = FrequencyMerge.Apply(model, lanczos, 16, 16, 1.0, 1.0, channels: 2);

        // Assert
        Assert.Equal(model.Data.AsSpan(2 * plane).ToArray(), merged.Data.AsSpan(2 * plane).ToArray());
    }

    [Theory]
    [InlineData(0.0, 1.0)]
    [InlineData(0.7, 1.0)]
    [InlineData(0.9, 0.5)]
    [InlineData(1.1, 0.0)]
    [InlineData(1.5, 0.0)]
    public void Response_RaisedCosine_MatchesDefinition(double r, double expected)
    {
        // Act
        double response = FrequencyMerge.Response(r);

        // Assert
        Assert.Equal(expected, response, 1e-12);
    }

    [Theory]
    [InlineData(64, 4, 1.0, 1.0)]
    [InlineData(48, 2, 0.7, 0.4)]
    [InlineData(32, 3, 1.0, 0.0)]
    public void Apply_PolyphaseMethod_MatchesFftWithinTolerance(int sourceSize, int scale, double anchor, double strength)
    {
        // Arrange
        PlanarImage source = SyntheticTexture.Source(sourceSize, sourceSize);
        PlanarImage model = SyntheticTexture.FakeModel(source, scale);
        PlanarImage lanczos = ImageOps.Resize(source, model.Width, model.Height, ResizeFilter.Lanczos3);

        // Act
        PlanarImage fft = FrequencyMerge.Apply(model, lanczos, sourceSize, sourceSize, anchor, strength, null, FrequencyMergeMethod.Fft);
        PlanarImage polyphase = FrequencyMerge.Apply(model, lanczos, sourceSize, sourceSize, anchor, strength, null, FrequencyMergeMethod.Polyphase);

        // Assert: away from the edges (the FFT wraps, the polyphase filter mirrors), the RMS difference is well under one 8-bit step.
        Assert.InRange(Rms(fft, polyphase, 8 * scale), 0.0, 0.25 / 255);
    }

    [Theory]
    [InlineData(64, 4, 1.0, 1.0)]
    [InlineData(40, 2, 0.5, 0.5)]
    [InlineData(30, 3, 1.0, 1.0)]
    public void ApplyFromSource_IntegerScale_MatchesApplyWithLanczos(int sourceSize, int scale, double anchor, double strength)
    {
        // Arrange
        PlanarImage source = SyntheticTexture.Source(sourceSize, sourceSize);
        PlanarImage model = SyntheticTexture.FakeModel(source, scale);
        PlanarImage lanczos = ImageOps.Resize(source, model.Width, model.Height, ResizeFilter.Lanczos3);

        // Act
        PlanarImage reference = FrequencyMerge.Apply(model, lanczos, sourceSize, sourceSize, anchor, strength, null, FrequencyMergeMethod.Fft);
        PlanarImage fromSource = FrequencyMerge.ApplyFromSource(model, source, anchor, strength);

        // Assert: away from the edges.
        Assert.InRange(Rms(reference, fromSource, 8 * scale), 0.0, 0.25 / 255);
    }

    [Fact]
    public void ApplyFromSource_NonIntegerScale_MatchesApplyWithLanczos()
    {
        // Arrange: 30 → 75 is 2.5×, which takes the FFT path.
        PlanarImage source = SyntheticTexture.Source(30, 30);
        PlanarImage model = ImageOps.Resize(SyntheticTexture.FakeModel(source, 4), 75, 75, ResizeFilter.Lanczos3);
        PlanarImage lanczos = ImageOps.Resize(source, 75, 75, ResizeFilter.Lanczos3);

        // Act
        PlanarImage reference = FrequencyMerge.Apply(model, lanczos, 30, 30, 1.0, 1.0);
        PlanarImage fromSource = FrequencyMerge.ApplyFromSource(model, source, 1.0, 1.0);

        // Assert
        Assert.Equal(reference.Data, fromSource.Data);
    }

    [Theory]
    [InlineData(-0.1, 1.0)]
    [InlineData(0.5, 1.1)]
    [InlineData(double.NaN, 1.0)]
    public void Apply_WeightOutOfRange_Throws(double anchor, double strength)
    {
        // Arrange
        PlanarImage flat = ImagingTestData.Planar(3, 8, 8, (_, _, _) => 0.5f);

        // Act + Assert
        Assert.Throws<ArgumentOutOfRangeException>(() => FrequencyMerge.Apply(flat, flat, 2, 2, anchor, strength));
    }

    [Fact]
    public void ApplyFromSource_InPlace_WritesIntoTheModelBufferWithTheSameResult()
    {
        // Arrange
        PlanarImage source = SyntheticTexture.Source(32, 32);
        PlanarImage model = SyntheticTexture.FakeModel(source, 4);
        PlanarImage expected = FrequencyMerge.ApplyFromSource(model, source, 1.0, 1.0);

        // Act
        PlanarImage merged = FrequencyMerge.ApplyFromSource(model, source, 1.0, 1.0, inPlace: true);

        // Assert
        Assert.True(ReferenceEquals(model, merged) && expected.Data.AsSpan().SequenceEqual(merged.Data));
    }

    [Fact]
    public void Apply_FftAndPolyphase_AgreeAtTheEdgesToo()
    {
        // Arrange: both paths mirror the edges, so the whole image (margin 0) agrees, not just the interior.
        PlanarImage source = SyntheticTexture.Source(32, 32);
        PlanarImage model = SyntheticTexture.FakeModel(source, 4);
        PlanarImage lanczos = ImageOps.Resize(source, model.Width, model.Height, ResizeFilter.Lanczos3);

        // Act
        PlanarImage fft = FrequencyMerge.Apply(model, lanczos, 32, 32, 1.0, 1.0, null, FrequencyMergeMethod.Fft);
        PlanarImage polyphase = FrequencyMerge.Apply(model, lanczos, 32, 32, 1.0, 1.0, null, FrequencyMergeMethod.Polyphase);

        // Assert
        Assert.InRange(Rms(fft, polyphase, 0), 0.0, 0.5 / 255);
    }

    /// <summary>Run by hand: <c>AetheriumForge.Core.Tests.exe -method *Benchmark* -explicit only -showLiveOutput</c>.</summary>
    [Fact(Explicit = true)]
    public void Benchmark_MergeMethods_PrintsTimings()
    {
        foreach (int sourceSize in new[] { 512, 1024, 2048 })
        {
            PlanarImage source = SyntheticTexture.Source(sourceSize, sourceSize);
            int size = sourceSize * 4;
            var clock = Stopwatch.StartNew();
            PlanarImage lanczos = ImageOps.Resize(source, size, size, ResizeFilter.Lanczos3);
            double lanczosSeconds = clock.Elapsed.TotalSeconds;
            PlanarImage model = new(3, size, size, (float[])lanczos.Data.Clone());

            foreach (FrequencyMergeMethod method in new[] { FrequencyMergeMethod.Fft, FrequencyMergeMethod.Polyphase })
            {
                FrequencyMerge.Apply(model, lanczos, sourceSize, sourceSize, 1.0, 1.0, null, method);
                clock.Restart();
                FrequencyMerge.Apply(model, lanczos, sourceSize, sourceSize, 1.0, 1.0, null, method);
                Write($"{sourceSize} -> {size}: {method} with L given {clock.Elapsed.TotalSeconds:F3} s (+ Lanczos upscale {lanczosSeconds:F3} s)");
            }

            FrequencyMerge.ApplyFromSource(model, source, 1.0, 1.0);
            clock.Restart();
            FrequencyMerge.ApplyFromSource(model, source, 1.0, 1.0);
            Write($"{sourceSize} -> {size}: from source, s = 1: {clock.Elapsed.TotalSeconds:F3} s");
            clock.Restart();
            FrequencyMerge.ApplyFromSource(model, source, 1.0, 0.5);
            Write($"{sourceSize} -> {size}: from source, s = 0.5: {clock.Elapsed.TotalSeconds:F3} s");
        }
    }

    private static void Write(string line) => TestContext.Current.TestOutputHelper?.WriteLine(line);

    private static double Rms(PlanarImage a, PlanarImage b, int margin)
    {
        double sum = 0;
        long count = 0;
        for (int c = 0; c < a.Channels; c++)
        {
            for (int y = margin; y < a.Height - margin; y++)
            {
                for (int x = margin; x < a.Width - margin; x++)
                {
                    int i = a.IndexOf(c, x, y);
                    double d = a.Data[i] - b.Data[i];
                    sum += d * d;
                    count++;
                }
            }
        }

        return Math.Sqrt(sum / count);
    }
}
