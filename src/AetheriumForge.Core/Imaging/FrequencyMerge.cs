using System.Numerics;

namespace AetheriumForge.Core.Imaging;

/// <summary>
/// The frequency-split merge (IMPLEMENTATION_GUIDE §9a, Q2): the band the source can represent comes from a plain Lanczos upscale of the
/// source (anchoring colour and tone), the band above the source Nyquist comes from the AI model (new detail).
/// </summary>
/// <remarks>
/// <para>With the model output <c>C</c>, the Lanczos upscale <c>L</c> of the same size, the raised-cosine low-pass <c>H</c> and the look
/// controls <c>a</c> (<c>sourceAnchor</c>) and <c>s</c> (<c>aiStrength</c>, "New detail"):</para>
/// <para><c>out = H·(a·L + (1−a)·C) + (1−H)·(s·C + (1−s)·L)</c></para>
/// <para>Because <c>H</c> is linear, this is computed as <c>out = C + (1−s)·D + (a+s−1)·H(D)</c> with <c>D = L − C</c>, so each channel
/// needs a single low-pass. <c>H</c> is 1 for <c>r ≤ 0.7</c> and 0 for <c>r ≥ 1.1</c>, where <c>r = max(|fx|/nx, |fy|/ny)</c> is the
/// frequency normalised to the source Nyquist (<c>nx = sourceWidth / 2</c> cycles per image). <c>r</c> is measured in cycles per image,
/// so the merge gives the same result at the model's output size and at any other size at or above the source size.</para>
/// <para>For an image an integer multiple (at least 2×) of the source the low-pass is the separable decimate-and-interpolate pair of
/// <see cref="PolyphaseLowPass"/> (faster, see the benchmark in the tests). Other sizes use an exact FFT on the image mirror-padded by
/// the filter's reach, so both paths treat the edges the same way. Channels are merged one at a time. The result is clamped to 0–1.</para>
/// </remarks>
public static class FrequencyMerge
{
    /// <summary>The normalised frequency up to which <c>H</c> is 1 (the source band is taken whole).</summary>
    public const double PassBand = 0.7;

    /// <summary>
    /// The normalised frequency from which <c>H</c> is 0 (only the model contributes). Slightly above the source Nyquist: the crossover
    /// centred on 0.9 keeps more of the source band than 0.6–1.0 did (chosen 2026-12-02 from the reference-texture sweep, §9a).
    /// </summary>
    public const double StopBand = 1.1;

    /// <summary>
    /// Gets the low-pass response <c>H(r)</c>: 1 up to <see cref="PassBand"/>, a raised cosine down to 0 at <see cref="StopBand"/>.
    /// </summary>
    /// <param name="r">The frequency normalised to the source Nyquist (non-negative).</param>
    /// <returns>The response, 0–1.</returns>
    public static double Response(double r)
    {
        if (r <= PassBand)
        {
            return 1.0;
        }

        if (r >= StopBand)
        {
            return 0.0;
        }

        return 0.5 + (0.5 * Math.Cos(Math.PI * (r - PassBand) / (StopBand - PassBand)));
    }

    /// <summary>
    /// Gets whether the merge returns the model output unchanged (<c>sourceAnchor</c> 0 and <c>aiStrength</c> 1).
    /// </summary>
    /// <param name="sourceAnchor">The source anchor, 0–1.</param>
    /// <param name="newDetail">The new-detail strength (<c>aiStrength</c>), 0–1.</param>
    /// <returns><see langword="true"/> when the merge is a no-op.</returns>
    public static bool IsModelOnly(double sourceAnchor, double newDetail) => sourceAnchor == 0.0 && newDetail == 1.0;

    /// <summary>
    /// Merges the model output with the Lanczos upscale of the source. The inputs are not modified.
    /// </summary>
    /// <param name="model">The model output <c>C</c> (or the model output resized to any size at or above the source size).</param>
    /// <param name="lanczos">The Lanczos upscale <c>L</c> of the source to the same size as <paramref name="model"/>.</param>
    /// <param name="sourceWidth">The source width in pixels (sets the Nyquist).</param>
    /// <param name="sourceHeight">The source height in pixels.</param>
    /// <param name="sourceAnchor"><c>a</c>: how much of the source band comes from the source, 0–1.</param>
    /// <param name="newDetail"><c>s</c>: how much of the band above the source Nyquist comes from the model, 0–1.</param>
    /// <param name="channels">How many leading channels to merge (2 for the XY of a normal map); the rest are copied from
    /// <paramref name="model"/>. <see langword="null"/> merges every channel.</param>
    /// <returns>A new image the size of <paramref name="model"/>, clamped to 0–1.</returns>
    /// <exception cref="ArgumentException">The images differ in size or channel count.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A size, weight or channel count is out of range.</exception>
    public static PlanarImage Apply(PlanarImage model, PlanarImage lanczos, int sourceWidth, int sourceHeight, double sourceAnchor, double newDetail, int? channels = null) =>
        Apply(model, lanczos, sourceWidth, sourceHeight, sourceAnchor, newDetail, channels, FrequencyMergeMethod.Auto);

    /// <summary>
    /// Merges the model output with the source (the texture processor's path): <see cref="Apply(PlanarImage, PlanarImage, int, int, double, double, int?)"/>
    /// with <c>L = Lanczos(source)</c>. <c>L</c> is built one channel at a time, so the merge needs about one extra plane of memory.
    /// </summary>
    /// <param name="model">The model output <c>C</c>, at least the source size.</param>
    /// <param name="source">The source RGB the model was fed.</param>
    /// <param name="sourceAnchor"><c>a</c>, 0–1.</param>
    /// <param name="newDetail"><c>s</c>, 0–1.</param>
    /// <param name="channels">How many leading channels to merge, or <see langword="null"/> for all.</param>
    /// <param name="inPlace"><see langword="true"/> to write the result into <paramref name="model"/> (when the caller no longer needs the model
    /// output) instead of a copy.</param>
    /// <returns>The merged image (<paramref name="model"/> itself when <paramref name="inPlace"/>), clamped to 0–1.</returns>
    /// <exception cref="ArgumentException">The channel counts differ.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A weight or channel count is out of range.</exception>
    public static PlanarImage ApplyFromSource(PlanarImage model, PlanarImage source, double sourceAnchor, double newDetail, int? channels = null, bool inPlace = false)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(source);
        CheckWeight(sourceAnchor, nameof(sourceAnchor));
        CheckWeight(newDetail, nameof(newDetail));
        if (model.Channels != source.Channels)
        {
            throw new ArgumentException($"The model output has {model.Channels} channels and the source {source.Channels}.", nameof(source));
        }

        int merged = MergedChannels(model, channels);
        PlanarImage result = inPlace ? model : Copy(model);
        if (IsModelOnly(sourceAnchor, newDetail) || merged == 0)
        {
            return result;
        }

        int sourcePlane = source.Width * source.Height;
        for (int c = 0; c < merged; c++)
        {
            var channel = new PlanarImage(1, source.Width, source.Height, source.Data.AsSpan(c * sourcePlane, sourcePlane).ToArray());
            float[] lanczos = ImageOps.Resize(channel, model.Width, model.Height, ResizeFilter.Lanczos3).Data;
            MergeChannel(result.Data, c * model.Width * model.Height, lanczos, 0, model.Width, model.Height, source.Width, source.Height, sourceAnchor, newDetail, FrequencyMergeMethod.Auto);
        }

        return result;
    }

    /// <summary>
    /// Merges with an explicit low-pass implementation (benchmarks and tests).
    /// </summary>
    /// <param name="model">The model output.</param>
    /// <param name="lanczos">The Lanczos upscale of the source.</param>
    /// <param name="sourceWidth">The source width.</param>
    /// <param name="sourceHeight">The source height.</param>
    /// <param name="sourceAnchor">The source anchor.</param>
    /// <param name="newDetail">The new-detail strength.</param>
    /// <param name="channels">How many leading channels to merge, or <see langword="null"/> for all.</param>
    /// <param name="method">The low-pass implementation.</param>
    /// <returns>The merged image.</returns>
    internal static PlanarImage Apply(PlanarImage model, PlanarImage lanczos, int sourceWidth, int sourceHeight, double sourceAnchor, double newDetail, int? channels, FrequencyMergeMethod method)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(lanczos);
        ArgumentOutOfRangeException.ThrowIfLessThan(sourceWidth, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(sourceHeight, 1);
        CheckWeight(sourceAnchor, nameof(sourceAnchor));
        CheckWeight(newDetail, nameof(newDetail));
        if (model.Width != lanczos.Width || model.Height != lanczos.Height || model.Channels != lanczos.Channels)
        {
            throw new ArgumentException(
                $"The model output ({model.Channels}×{model.Width}×{model.Height}) and the Lanczos upscale ({lanczos.Channels}×{lanczos.Width}×{lanczos.Height}) must match.",
                nameof(lanczos));
        }

        int merged = MergedChannels(model, channels);
        var result = Copy(model);
        if (IsModelOnly(sourceAnchor, newDetail) || merged == 0)
        {
            return result;
        }

        int plane = model.Width * model.Height;
        for (int c = 0; c < merged; c++)
        {
            MergeChannel(result.Data, c * plane, lanczos.Data, c * plane, model.Width, model.Height, sourceWidth, sourceHeight, sourceAnchor, newDetail, method);
        }

        return result;
    }

    /// <summary>
    /// Gets the 1-D response along one axis for each FFT bin of a padded length.
    /// </summary>
    /// <param name="padded">The (power-of-two) transform length.</param>
    /// <param name="size">The image size along the axis.</param>
    /// <param name="sourceSize">The source size along the axis.</param>
    /// <returns>The response per bin.</returns>
    internal static float[] AxisResponse(int padded, int size, int sourceSize)
    {
        var response = new float[padded];
        for (int m = 0; m < padded; m++)
        {
            int signed = m <= padded / 2 ? m : m - padded;
            response[m] = (float)Response(NormalizedFrequency(Math.Abs(signed), padded, size, sourceSize));
        }

        return response;
    }

    /// <summary>
    /// Gets the frequency of bin <paramref name="bin"/> normalised to the source Nyquist.
    /// </summary>
    /// <param name="bin">The (non-negative) bin index.</param>
    /// <param name="padded">The transform length.</param>
    /// <param name="size">The image size along the axis.</param>
    /// <param name="sourceSize">The source size along the axis.</param>
    /// <returns><c>r</c> along the axis.</returns>
    internal static double NormalizedFrequency(int bin, int padded, int size, int sourceSize) => 2.0 * bin * size / ((double)padded * sourceSize);

    /// <summary>
    /// Gets the mirrored border the FFT path adds on each side: about the low-pass's reach, so the transform's wrap-around falls in
    /// the padding, never across the image (the same mirrored edges as the spatial path).
    /// </summary>
    /// <param name="size">The image size along the axis.</param>
    /// <param name="sourceSize">The source size along the axis.</param>
    /// <returns>The margin in pixels.</returns>
    internal static int FftMargin(int size, int sourceSize)
    {
        double transition = (StopBand - PassBand) * 0.5 * sourceSize / size;
        return (int)Math.Ceiling(PolyphaseLowPass.HalfWidthInTransitions / transition) + 4;
    }

    private static int MergedChannels(PlanarImage model, int? channels)
    {
        int merged = channels ?? model.Channels;
        ArgumentOutOfRangeException.ThrowIfLessThan(merged, 0, nameof(channels));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(merged, model.Channels, nameof(channels));
        return merged;
    }

    private static PlanarImage Copy(PlanarImage image) => new(image.Channels, image.Width, image.Height, (float[])image.Data.Clone());

    private static void CheckWeight(double value, string name)
    {
        if (!double.IsFinite(value) || value < 0.0 || value > 1.0)
        {
            throw new ArgumentOutOfRangeException(name, value, "The weight must be between 0 and 1.");
        }
    }

    // One channel: data[offset..] holds C on entry and the merged result on return; lanczos[lanczosOffset..] holds L.
    // out = C + (1−s)·(L − C) + (a+s−1)·H(L − C), clamped to 0–1.
    private static void MergeChannel(
        float[] data, int offset, float[] lanczos, int lanczosOffset, int width, int height, int sourceWidth, int sourceHeight, double sourceAnchor, double newDetail, FrequencyMergeMethod method)
    {
        float detailWeight = (float)(1.0 - newDetail);
        float lowWeight = (float)(sourceAnchor + newDetail - 1.0);

        void Row(int y, ReadOnlySpan<float> low)
        {
            int start = y * width;
            for (int i = 0; i < width; i++)
            {
                float model = data[offset + start + i];
                float value = model;
                if (detailWeight != 0f)
                {
                    value += detailWeight * (lanczos[lanczosOffset + start + i] - model);
                }

                if (!low.IsEmpty)
                {
                    value += lowWeight * low[i];
                }

                data[offset + start + i] = Math.Clamp(value, 0f, 1f);
            }
        }

        if (lowWeight == 0f)
        {
            Parallel.For(0, height, y => Row(y, ReadOnlySpan<float>.Empty));
            return;
        }

        int factorX = PolyphaseLowPass.IntegerFactor(width, sourceWidth);
        int factorY = PolyphaseLowPass.IntegerFactor(height, sourceHeight);
        PolyphaseLowPass? x = method != FrequencyMergeMethod.Fft && factorX > 0 ? PolyphaseLowPass.Get(factorX) : null;
        PolyphaseLowPass? y = method != FrequencyMergeMethod.Fft && factorY > 0 ? PolyphaseLowPass.Get(factorY) : null;
        if (x is not null && y is not null)
        {
            // D = L − C is decimated row by row and never stored at full size; the interpolated rows are combined as they are produced.
            int midWidth = width / x.Factor;
            int midHeight = height / y.Factor;
            float[] decimated = x.DecimateX(lanczos, lanczosOffset, data, offset, width, height);
            float[] lowRows = y.InterpolateY(y.DecimateY(decimated, midWidth, height), midWidth, midHeight);
            x.InterpolateX(lowRows, midWidth, height, (row, low) => Row(row, low));
            return;
        }

        var (low, lowWidth, marginX, marginY) = LowPassFft(data, offset, lanczos, lanczosOffset, width, height, sourceWidth, sourceHeight);
        Parallel.For(0, height, row => Row(row, low.AsSpan(((row + marginY) * lowWidth) + marginX, width)));
    }

    // The exact low-pass of D = L − C: mirror-padded by FftMargin on every side, rounded up to powers of two, transformed, multiplied by
    // H and transformed back. Returns the padded result, its row length and the margins.
    private static (float[] Low, int Width, int MarginX, int MarginY) LowPassFft(
        float[] model, int modelOffset, float[] lanczos, int lanczosOffset, int width, int height, int sourceWidth, int sourceHeight)
    {
        int marginX = FftMargin(width, sourceWidth);
        int marginY = FftMargin(height, sourceHeight);
        int paddedWidth = Fft.NextPowerOfTwo(width + (2 * marginX));
        int paddedHeight = Fft.NextPowerOfTwo(height + (2 * marginY));
        float[] responseX = AxisResponse(paddedWidth, width, sourceWidth);
        float[] responseY = AxisResponse(paddedHeight, height, sourceHeight);

        // Columns whose response is non-zero; every other column of the spectrum is multiplied by 0.
        var runs = new List<(int First, int Count)>();
        int positive = 0;
        while (positive < paddedWidth / 2 && responseX[positive + 1] > 0f)
        {
            positive++;
        }

        if ((2 * positive) + 1 >= paddedWidth)
        {
            runs.Add((0, paddedWidth));
        }
        else
        {
            runs.Add((0, positive + 1));
            if (positive > 0)
            {
                runs.Add((paddedWidth - positive, positive));
            }
        }

        var keep = new bool[paddedWidth];
        foreach (var (first, count) in runs)
        {
            Array.Fill(keep, true, first, count);
        }

        long length = (long)paddedWidth * paddedHeight;
        float[] re = new float[length];
        float[] im = new float[length];
        Parallel.For(0, paddedHeight, py =>
        {
            int sy = PolyphaseLowPass.Mirror(py - marginY, height) * width;
            int row = py * paddedWidth;
            for (int px = 0; px < paddedWidth; px++)
            {
                int i = sy + PolyphaseLowPass.Mirror(px - marginX, width);
                re[row + px] = lanczos[lanczosOffset + i] - model[modelOffset + i];
            }
        });

        float scale = 1f / ((float)paddedWidth * paddedHeight);
        Fft.TransformRows(re, im, paddedWidth, paddedHeight, inverse: false);
        Parallel.ForEach(Fft.ColumnBlocks(runs), block =>
        {
            Fft.TransformColumns(re, im, paddedWidth, paddedHeight, block.First, block.Count, inverse: false);
            for (int py = 0; py < paddedHeight; py++)
            {
                float hy = responseY[py];
                int row = py * paddedWidth;
                for (int px = block.First; px < block.First + block.Count; px++)
                {
                    float h = Math.Min(hy, responseX[px]) * scale;
                    re[row + px] *= h;
                    im[row + px] *= h;
                }
            }

            Fft.TransformColumns(re, im, paddedWidth, paddedHeight, block.First, block.Count, inverse: true);
        });

        Parallel.For(0, paddedHeight, py =>
        {
            int row = py * paddedWidth;
            for (int px = 0; px < paddedWidth; px++)
            {
                if (!keep[px])
                {
                    re[row + px] = 0f;
                    im[row + px] = 0f;
                }
            }

            Fft.Transform(re.AsSpan(row, paddedWidth), im.AsSpan(row, paddedWidth), inverse: true);
        });

        return (re, paddedWidth, marginX, marginY);
    }
}

/// <summary>
/// The low-pass implementation of <see cref="FrequencyMerge"/>.
/// </summary>
internal enum FrequencyMergeMethod
{
    /// <summary><see cref="Polyphase"/> when the image is an integer multiple of the source on both axes, otherwise <see cref="Fft"/>.</summary>
    Auto,

    /// <summary>Exact response, FFT on the mirror-padded image (rounded up to powers of two).</summary>
    Fft,

    /// <summary>Decimate-and-interpolate with <see cref="PolyphaseLowPass"/> (integer scales of at least 2; falls back to <see cref="Fft"/>).</summary>
    Polyphase,
}
