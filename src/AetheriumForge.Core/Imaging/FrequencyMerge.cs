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
/// needs a single low-pass. <c>H</c> is 1 for <c>r ≤ 0.6</c> and 0 for <c>r ≥ 1</c>, where <c>r = max(|fx|/nx, |fy|/ny)</c> is the
/// frequency normalised to the source Nyquist (<c>nx = sourceWidth / 2</c> cycles per image). <c>r</c> is measured in cycles per image,
/// so the merge gives the same result at the model's output size and at any other size at or above the source size.</para>
/// <para>The low-pass runs as an FFT (the default: exact and faster, see the benchmark in the tests) with periodic edges, which suits
/// tiling textures. A size that is not a power of two is mirror-padded to the next power of two. The result is clamped to 0–1.</para>
/// </remarks>
public static class FrequencyMerge
{
    /// <summary>The normalised frequency up to which <c>H</c> is 1 (the source band is taken whole).</summary>
    public const double PassBand = 0.6;

    /// <summary>The normalised frequency (the source Nyquist) from which <c>H</c> is 0 (only the model contributes).</summary>
    public const double StopBand = 1.0;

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
    /// Merges the model output with the source, building only the parts of the Lanczos upscale the merge needs (the texture processor's
    /// path). The result matches <see cref="Apply(PlanarImage, PlanarImage, int, int, double, double, int?)"/> with
    /// <c>L = Lanczos(source)</c> up to rounding and edge effects.
    /// </summary>
    /// <param name="model">The model output <c>C</c>, at least the source size.</param>
    /// <param name="source">The source RGB the model was fed.</param>
    /// <param name="sourceAnchor"><c>a</c>, 0–1.</param>
    /// <param name="newDetail"><c>s</c>, 0–1.</param>
    /// <param name="channels">How many leading channels to merge, or <see langword="null"/> for all.</param>
    /// <returns>A new image the size of <paramref name="model"/>, clamped to 0–1.</returns>
    /// <exception cref="ArgumentException">The channel counts differ.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A weight or channel count is out of range.</exception>
    public static PlanarImage ApplyFromSource(PlanarImage model, PlanarImage source, double sourceAnchor, double newDetail, int? channels = null)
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
        int factorX = PolyphaseLowPass.IntegerFactor(model.Width, source.Width);
        int factorY = PolyphaseLowPass.IntegerFactor(model.Height, source.Height);
        if (IsModelOnly(sourceAnchor, newDetail) || merged == 0)
        {
            return Copy(model);
        }

        if (factorX == 0 || factorY == 0)
        {
            PlanarImage lanczos = ImageOps.Resize(source, model.Width, model.Height, ResizeFilter.Lanczos3);
            return Apply(model, lanczos, source.Width, source.Height, sourceAnchor, newDetail, channels, FrequencyMergeMethod.Fft);
        }

        PlanarImage? full = newDetail < 1.0 ? ImageOps.Resize(source, model.Width, model.Height, ResizeFilter.Lanczos3) : null;
        PolyphaseLowPass x = PolyphaseLowPass.Get(factorX);
        PolyphaseLowPass y = PolyphaseLowPass.Get(factorY);
        int width = model.Width;
        int height = model.Height;
        int plane = width * height;
        int sourcePlane = source.Width * source.Height;
        var result = Copy(model);
        bool lowPass = sourceAnchor + newDetail - 1.0 != 0.0;
        for (int c = 0; c < merged; c++)
        {
            if (!lowPass)
            {
                Combine(result, c, full, null, x, source.Width, sourceAnchor, newDetail);
                continue;
            }

            // The low band of L − C at the source grid: the source through the Lanczos+decimation kernel, minus the decimated model.
            float[] sourceLow = y.SourceFilterY(x.SourceFilterX(source.Data.AsSpan(c * sourcePlane, sourcePlane).ToArray(), source.Width, source.Height), source.Width, source.Height);
            float[] modelLow = y.DecimateY(x.DecimateX(model.Data.AsSpan(c * plane, plane).ToArray(), width, height), source.Width, height);
            for (int i = 0; i < sourcePlane; i++)
            {
                sourceLow[i] -= modelLow[i];
            }

            Combine(result, c, full, y.InterpolateY(sourceLow, source.Width, source.Height), x, source.Width, sourceAnchor, newDetail);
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
        if (IsModelOnly(sourceAnchor, newDetail) || merged == 0)
        {
            return Copy(model);
        }

        int width = model.Width;
        int height = model.Height;
        int plane = width * height;
        int factorX = PolyphaseLowPass.IntegerFactor(width, sourceWidth);
        int factorY = PolyphaseLowPass.IntegerFactor(height, sourceHeight);
        bool polyphase = method != FrequencyMergeMethod.Fft && factorX > 0 && factorY > 0;
        bool lowPass = sourceAnchor + newDetail - 1.0 != 0.0;
        var result = Copy(model);

        // D = L − C for the merged channels.
        var differences = new float[merged][];
        for (int c = 0; c < merged; c++)
        {
            var d = new float[plane];
            int offset = c * plane;
            Parallel.For(0, height, row =>
            {
                int start = row * width;
                for (int i = start; i < start + width; i++)
                {
                    d[i] = lanczos.Data[offset + i] - model.Data[offset + i];
                }
            });
            differences[c] = d;
        }

        if (polyphase)
        {
            PolyphaseLowPass x = PolyphaseLowPass.Get(factorX);
            PolyphaseLowPass y = PolyphaseLowPass.Get(factorY);
            for (int c = 0; c < merged; c++)
            {
                float[]? low = lowPass ? y.InterpolateY(y.DecimateY(x.DecimateX(differences[c], width, height), sourceWidth, height), sourceWidth, sourceHeight) : null;
                Combine(result, c, lanczos, low, x, sourceWidth, sourceAnchor, newDetail);
            }

            return result;
        }

        float[][]? lowPassed = lowPass ? LowPassFft(differences, width, height, sourceWidth, sourceHeight) : null;
        float detailWeight = (float)(1.0 - newDetail);
        float lowWeight = (float)(sourceAnchor + newDetail - 1.0);
        for (int c = 0; c < merged; c++)
        {
            float[] d = differences[c];
            float[]? low = lowPassed?[c];
            int offset = c * plane;
            float[] data = result.Data;
            Parallel.For(0, height, row =>
            {
                int start = row * width;
                for (int i = start; i < start + width; i++)
                {
                    float value = data[offset + i] + (detailWeight * d[i]);
                    if (low is not null)
                    {
                        value += lowWeight * low[i];
                    }

                    data[offset + i] = Math.Clamp(value, 0f, 1f);
                }
            });
        }

        return result;
    }

    private static int MergedChannels(PlanarImage model, int? channels)
    {
        int merged = channels ?? model.Channels;
        ArgumentOutOfRangeException.ThrowIfLessThan(merged, 0, nameof(channels));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(merged, model.Channels, nameof(channels));
        return merged;
    }

    private static PlanarImage Copy(PlanarImage image) => new(image.Channels, image.Width, image.Height, (float[])image.Data.Clone());

    // out = C + (1−s)·(L − C) + (a+s−1)·low, fused into the x interpolation of the source-rate low band (when there is one).
    // result holds C on entry; lanczos is L (may be null when s = 1); lowRows is the y-interpolated low band (source width × height).
    private static void Combine(PlanarImage result, int channel, PlanarImage? lanczos, float[]? lowRows, PolyphaseLowPass x, int sourceWidth, double sourceAnchor, double newDetail)
    {
        int width = result.Width;
        int offset = channel * width * result.Height;
        float[] data = result.Data;
        float[]? full = lanczos?.Data;
        float detailWeight = (float)(1.0 - newDetail);
        float lowWeight = (float)(sourceAnchor + newDetail - 1.0);

        void Row(int y, ReadOnlySpan<float> low)
        {
            int start = offset + (y * width);
            for (int i = 0; i < width; i++)
            {
                float model = data[start + i];
                float value = model;
                if (full is not null && detailWeight != 0f)
                {
                    value += detailWeight * (full[start + i] - model);
                }

                if (!low.IsEmpty)
                {
                    value += lowWeight * low[i];
                }

                data[start + i] = Math.Clamp(value, 0f, 1f);
            }
        }

        if (lowRows is null)
        {
            Parallel.For(0, result.Height, y => Row(y, ReadOnlySpan<float>.Empty));
        }
        else
        {
            x.InterpolateX(lowRows, sourceWidth, result.Height, (y, row) => Row(y, row));
        }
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

    private static void CheckWeight(double value, string name)
    {
        if (!double.IsFinite(value) || value < 0.0 || value > 1.0)
        {
            throw new ArgumentOutOfRangeException(name, value, "The weight must be between 0 and 1.");
        }
    }

    private static float[][] LowPassFft(float[][] channels, int width, int height, int sourceWidth, int sourceHeight)
    {
        int paddedWidth = Fft.NextPowerOfTwo(width);
        int paddedHeight = Fft.NextPowerOfTwo(height);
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

        List<(int First, int Count)> blocks = Fft.ColumnBlocks(runs);
        var keep = new bool[paddedWidth];
        foreach (var (first, count) in runs)
        {
            Array.Fill(keep, true, first, count);
        }

        var results = new float[channels.Length][];
        float scale = 1f / ((float)paddedWidth * paddedHeight);
        long length = (long)paddedWidth * paddedHeight;
        float[] re = new float[length];
        float[] im = new float[length];

        // Two real channels share one complex transform (re + i·im): H is real and symmetric, so their results separate exactly.
        for (int c = 0; c < channels.Length; c += 2)
        {
            bool pair = c + 1 < channels.Length;
            Pad(channels[c], re, width, height, paddedWidth, paddedHeight);
            if (pair)
            {
                Pad(channels[c + 1], im, width, height, paddedWidth, paddedHeight);
            }
            else
            {
                Array.Clear(im);
            }

            Fft.TransformRows(re, im, paddedWidth, paddedHeight, inverse: false);
            Parallel.ForEach(blocks, block =>
            {
                Fft.TransformColumns(re, im, paddedWidth, paddedHeight, block.First, block.Count, inverse: false);
                for (int y = 0; y < paddedHeight; y++)
                {
                    float hy = responseY[y];
                    int row = y * paddedWidth;
                    for (int x = block.First; x < block.First + block.Count; x++)
                    {
                        float h = Math.Min(hy, responseX[x]) * scale;
                        re[row + x] *= h;
                        im[row + x] *= h;
                    }
                }

                Fft.TransformColumns(re, im, paddedWidth, paddedHeight, block.First, block.Count, inverse: true);
            });

            Parallel.For(0, paddedHeight, y =>
            {
                int row = y * paddedWidth;
                for (int x = 0; x < paddedWidth; x++)
                {
                    if (!keep[x])
                    {
                        re[row + x] = 0f;
                        im[row + x] = 0f;
                    }
                }

                Fft.Transform(re.AsSpan(row, paddedWidth), im.AsSpan(row, paddedWidth), inverse: true);
            });

            results[c] = Crop(re, width, height, paddedWidth);
            if (pair)
            {
                results[c + 1] = Crop(im, width, height, paddedWidth);
            }
        }

        return results;
    }

    // Mirror-pads (without repeating the edge sample) to the transform size; a power-of-two image is copied as is (periodic edges).
    private static void Pad(float[] source, float[] target, int width, int height, int paddedWidth, int paddedHeight)
    {
        Parallel.For(0, paddedHeight, y =>
        {
            int sy = PolyphaseLowPass.Mirror(y, height);
            int sourceRow = sy * width;
            int targetRow = y * paddedWidth;
            Array.Copy(source, sourceRow, target, targetRow, width);
            for (int x = width; x < paddedWidth; x++)
            {
                target[targetRow + x] = source[sourceRow + PolyphaseLowPass.Mirror(x, width)];
            }
        });
    }

    private static float[] Crop(float[] padded, int width, int height, int paddedWidth)
    {
        var result = new float[width * height];
        for (int y = 0; y < height; y++)
        {
            Array.Copy(padded, y * paddedWidth, result, y * width, width);
        }

        return result;
    }
}

/// <summary>
/// The low-pass implementation of <see cref="FrequencyMerge"/>.
/// </summary>
internal enum FrequencyMergeMethod
{
    /// <summary><see cref="Polyphase"/> when the image is an integer multiple of the source on both axes, otherwise <see cref="Fft"/>.</summary>
    Auto,

    /// <summary>Exact response, FFT on the (power-of-two padded) image.</summary>
    Fft,

    /// <summary>Decimate-and-interpolate with <see cref="PolyphaseLowPass"/> (integer scales only; falls back to <see cref="Fft"/>).</summary>
    Polyphase,
}
