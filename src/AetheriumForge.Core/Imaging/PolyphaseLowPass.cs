using System.Collections.Concurrent;
using System.Numerics;

namespace AetheriumForge.Core.Imaging;

/// <summary>
/// The spatial form of the frequency-merge low-pass for an image that is an integer multiple <c>k</c> of the source size: the image is
/// decimated to the source grid with a <c>√H</c> filter and interpolated back with a <c>√H</c> filter, separably per axis. The cost is
/// about 4 × (taps ÷ k) multiply-adds per pixel and channel, a fraction of a direct convolution or an FFT at the full size.
/// </summary>
/// <remarks>
/// <para>Each axis applies <c>√H</c> twice, so the pair has the response <c>H(rx)·H(ry)</c>, the separable form of
/// <c>H(max(rx, ry))</c>. The two differ only where both axes are inside the transition band; the tests bound the difference against the
/// exact FFT form. Both filters are zero above the source Nyquist, so decimation does not alias and interpolation leaves no images.</para>
/// <para>The decimated grid has its samples on the source pixel centres (fine coordinate <c>k·j + (k − 1)/2</c>), so the source-rate
/// stage can also be fed from the source directly: <see cref="SourceKernel"/> is the decimation of a Pillow Lanczos-3 upscale, so
/// <c>Decimate(Lanczos(S)) = SourceKernel ∗ S</c> away from the edges, without building the full-size Lanczos image.</para>
/// <para>Edges are mirrored at both rates.</para>
/// </remarks>
internal sealed class PolyphaseLowPass
{
    /// <summary>The filter half-width in transition bandwidths (support = this ÷ transition width, in fine pixels).</summary>
    internal const double HalfWidthInTransitions = 2.5;

    private static readonly ConcurrentDictionary<int, PolyphaseLowPass> Cache = new();

    private PolyphaseLowPass(int factor, float[] down, float[][] up, int[] upFirst, float[] sourceKernel)
    {
        Factor = factor;
        Down = down;
        Up = up;
        UpFirst = upFirst;
        SourceKernel = sourceKernel;
    }

    /// <summary>Gets the integer scale <c>k</c> between the image and the source.</summary>
    public int Factor { get; }

    /// <summary>Gets the decimation taps: output <c>j</c> reads fine samples <c>k·j + (k − M)/2 + m</c>, <c>m = 0..M−1</c>.</summary>
    public float[] Down { get; }

    /// <summary>Gets the interpolation taps per phase <c>φ</c>, in ascending source order.</summary>
    public float[][] Up { get; }

    /// <summary>Gets, per phase, the source index of the first interpolation tap relative to <c>q</c> for fine sample <c>k·q + φ</c>.</summary>
    public int[] UpFirst { get; }

    /// <summary>Gets the source-rate kernel (odd length, centred) equal to the decimation of a Lanczos-3 upscale.</summary>
    public float[] SourceKernel { get; }

    private int DownOffset => (Factor - Down.Length) / 2;

    /// <summary>Gets the kernels for scale <paramref name="factor"/> (cached).</summary>
    /// <param name="factor">The integer scale, at least 1.</param>
    /// <returns>The kernels.</returns>
    public static PolyphaseLowPass Get(int factor)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(factor, 1);
        return Cache.GetOrAdd(factor, Build);
    }

    /// <summary>Gets the integer scale between <paramref name="size"/> and <paramref name="sourceSize"/>, or 0 when it is not one.</summary>
    /// <param name="size">The image size along an axis.</param>
    /// <param name="sourceSize">The source size along that axis.</param>
    /// <returns>The scale, or 0.</returns>
    public static int IntegerFactor(int size, int sourceSize) => sourceSize > 0 && size >= sourceSize && size % sourceSize == 0 ? size / sourceSize : 0;

    /// <summary>Decimates the rows (x axis) of a plane by <see cref="Factor"/>.</summary>
    /// <param name="source">The plane, <paramref name="width"/> × <paramref name="height"/>.</param>
    /// <param name="width">The width; a multiple of <see cref="Factor"/>.</param>
    /// <param name="height">The height.</param>
    /// <returns>The plane, (<paramref name="width"/> ÷ k) × <paramref name="height"/>.</returns>
    public float[] DecimateX(float[] source, int width, int height)
    {
        int outWidth = width / Factor;
        int margin = Down.Length + Factor;
        var result = new float[outWidth * height];
        float[] taps = Down;
        int offset = DownOffset;
        Parallel.For(0, height, () => new float[width + (2 * margin)], (y, _, padded) =>
        {
            MirrorRow(source.AsSpan(y * width, width), padded, margin);
            Span<float> output = result.AsSpan(y * outWidth, outWidth);
            for (int j = 0; j < outWidth; j++)
            {
                output[j] = Dot(taps, padded.AsSpan((Factor * j) + offset + margin, taps.Length));
            }

            return padded;
        }, _ => { });
        return result;
    }

    /// <summary>Decimates the columns (y axis) of a plane by <see cref="Factor"/>.</summary>
    /// <param name="source">The plane.</param>
    /// <param name="width">The width.</param>
    /// <param name="height">The height; a multiple of <see cref="Factor"/>.</param>
    /// <returns>The plane, <paramref name="width"/> × (<paramref name="height"/> ÷ k).</returns>
    public float[] DecimateY(float[] source, int width, int height)
    {
        int outHeight = height / Factor;
        var result = new float[width * outHeight];
        float[] taps = Down;
        int offset = DownOffset;
        Parallel.For(0, outHeight, j =>
        {
            Span<float> output = result.AsSpan(j * width, width);
            for (int m = 0; m < taps.Length; m++)
            {
                int y = Mirror((Factor * j) + offset + m, height);
                AddScaled(output, source.AsSpan(y * width, width), taps[m]);
            }
        });
        return result;
    }

    /// <summary>Interpolates the columns (y axis) of a source-rate plane by <see cref="Factor"/>.</summary>
    /// <param name="source">The plane.</param>
    /// <param name="width">The width.</param>
    /// <param name="height">The source-rate height.</param>
    /// <returns>The plane, <paramref name="width"/> × (<paramref name="height"/> × k).</returns>
    public float[] InterpolateY(float[] source, int width, int height)
    {
        int outHeight = height * Factor;
        var result = new float[width * outHeight];
        Parallel.For(0, outHeight, i =>
        {
            int q = i / Factor;
            int phase = i - (q * Factor);
            float[] taps = Up[phase];
            int first = q + UpFirst[phase];
            Span<float> output = result.AsSpan(i * width, width);
            for (int t = 0; t < taps.Length; t++)
            {
                int y = Mirror(first + t, height);
                AddScaled(output, source.AsSpan(y * width, width), taps[t]);
            }
        });
        return result;
    }

    /// <summary>
    /// Interpolates the rows (x axis) of a source-rate plane by <see cref="Factor"/> and hands each finished fine row to
    /// <paramref name="consume"/> (so the caller can fuse its own per-pixel work without another full-size buffer).
    /// </summary>
    /// <param name="source">The plane.</param>
    /// <param name="width">The source-rate width.</param>
    /// <param name="height">The height.</param>
    /// <param name="consume">Receives the row index and the interpolated row (width × k); the span is reused after the call.</param>
    public void InterpolateX(float[] source, int width, int height, RowAction consume)
    {
        ArgumentNullException.ThrowIfNull(consume);
        int outWidth = width * Factor;
        int margin = MaxUpLength() + Factor;
        Parallel.For(0, height, () => (new float[width + (2 * margin)], new float[outWidth]), (y, _, buffers) =>
        {
            var (padded, row) = buffers;
            MirrorRow(source.AsSpan(y * width, width), padded, margin);
            for (int q = 0; q < width; q++)
            {
                for (int phase = 0; phase < Factor; phase++)
                {
                    float[] taps = Up[phase];
                    row[(q * Factor) + phase] = Dot(taps, padded.AsSpan(q + UpFirst[phase] + margin, taps.Length));
                }
            }

            consume(y, row);
            return buffers;
        }, _ => { });
    }

    /// <summary>Convolves the rows (x axis) of a source-rate plane with <see cref="SourceKernel"/>.</summary>
    /// <param name="source">The plane.</param>
    /// <param name="width">The width.</param>
    /// <param name="height">The height.</param>
    /// <returns>The filtered plane.</returns>
    public float[] SourceFilterX(float[] source, int width, int height)
    {
        float[] kernel = SourceKernel;
        int half = kernel.Length / 2;
        var result = new float[source.Length];
        Parallel.For(0, height, () => new float[width + (2 * half)], (y, _, padded) =>
        {
            MirrorRow(source.AsSpan(y * width, width), padded, half);
            Span<float> output = result.AsSpan(y * width, width);
            for (int x = 0; x < width; x++)
            {
                output[x] = Dot(kernel, padded.AsSpan(x, kernel.Length));
            }

            return padded;
        }, _ => { });
        return result;
    }

    /// <summary>Convolves the columns (y axis) of a source-rate plane with <see cref="SourceKernel"/>.</summary>
    /// <param name="source">The plane.</param>
    /// <param name="width">The width.</param>
    /// <param name="height">The height.</param>
    /// <returns>The filtered plane.</returns>
    public float[] SourceFilterY(float[] source, int width, int height)
    {
        float[] kernel = SourceKernel;
        int half = kernel.Length / 2;
        var result = new float[source.Length];
        Parallel.For(0, height, y =>
        {
            Span<float> output = result.AsSpan(y * width, width);
            for (int t = 0; t < kernel.Length; t++)
            {
                AddScaled(output, source.AsSpan(Mirror(y + t - half, height) * width, width), kernel[t]);
            }
        });
        return result;
    }

    /// <summary>Mirrors <paramref name="index"/> into 0..size−1 without repeating the edge sample.</summary>
    /// <param name="index">The index.</param>
    /// <param name="size">The size.</param>
    /// <returns>The mirrored index.</returns>
    internal static int Mirror(int index, int size)
    {
        if (size == 1)
        {
            return 0;
        }

        int period = 2 * (size - 1);
        int m = index % period;
        if (m < 0)
        {
            m += period;
        }

        return m < size ? m : period - m;
    }

    private int MaxUpLength() => Up.Max(t => t.Length) + UpFirst.Select(Math.Abs).Max();

    private static PolyphaseLowPass Build(int factor)
    {
        // Fine-rate source Nyquist and the √H transition width, in cycles per fine pixel.
        double cutoff = 0.5 / factor;
        double transition = (FrequencyMerge.StopBand - FrequencyMerge.PassBand) * cutoff;
        double half = HalfWidthInTransitions / transition;

        // Decimation: M taps on half-integer offsets for even k (integer for odd k), centred on the source pixel.
        int count = 2 * (int)Math.Ceiling(half);
        if (factor % 2 == 1)
        {
            count++;
        }

        var down = new double[count];
        for (int m = 0; m < count; m++)
        {
            down[m] = Impulse(m - ((count - 1) / 2.0), cutoff, half);
        }

        float[] downTaps = Normalize(down);

        // Interpolation per phase: fine sample k·q + φ reads source samples j with offset τ = k·(q − j) + φ − (k − 1)/2.
        var up = new float[factor][];
        var upFirst = new int[factor];
        for (int phase = 0; phase < factor; phase++)
        {
            double shift = phase - ((factor - 1) / 2.0);
            int dMin = (int)Math.Ceiling((-half - shift) / factor);
            int dMax = (int)Math.Floor((half - shift) / factor);
            var taps = new double[dMax - dMin + 1];
            for (int d = dMax, t = 0; d >= dMin; d--, t++)
            {
                taps[t] = Impulse((factor * d) + shift, cutoff, half);
            }

            up[phase] = Normalize(taps);
            upFirst[phase] = -dMax;
        }

        float[] sourceKernel = BuildSourceKernel(factor, downTaps);
        return new PolyphaseLowPass(factor, downTaps, up, upFirst, sourceKernel);
    }

    // The windowed impulse response of √H at fine offset τ.
    private static double Impulse(double tau, double cutoff, double half)
    {
        if (Math.Abs(tau) > half)
        {
            return 0.0;
        }

        const int Steps = 1024;
        double sum = 0.0;
        for (int i = 0; i < Steps; i++)
        {
            double f = (i + 0.5) / Steps * cutoff;
            sum += Math.Sqrt(FrequencyMerge.Response(f / cutoff)) * Math.Cos(2 * Math.PI * f * tau);
        }

        double window = 0.5 + (0.5 * Math.Cos(Math.PI * tau / (half + 1)));
        return sum * window;
    }

    // Decimation of a Pillow Lanczos-3 upscale by k, as a source-rate kernel: take one source impulse through both.
    private static float[] BuildSourceKernel(int factor, float[] down)
    {
        int reach = ((down.Length + factor) / factor) + 4;
        int sourceLength = (4 * reach) + 16;
        int center = sourceLength / 2;
        ResampleKernel lanczos = ResampleKernel.Create(sourceLength, sourceLength * factor, ResizeFilter.Lanczos3);
        var impulse = new double[sourceLength * factor];
        for (int i = 0; i < impulse.Length; i++)
        {
            int start = lanczos.Starts[i];
            if (center >= start && center < start + lanczos.Counts[i])
            {
                impulse[i] = lanczos.Weights[(i * lanczos.Taps) + (center - start)];
            }
        }

        int offset = (factor - down.Length) / 2;
        var kernel = new double[(2 * reach) + 1];
        for (int d = -reach; d <= reach; d++)
        {
            double sum = 0.0;
            int first = (factor * (center + d)) + offset;
            for (int m = 0; m < down.Length; m++)
            {
                int i = first + m;
                if (i >= 0 && i < impulse.Length)
                {
                    sum += down[m] * impulse[i];
                }
            }

            kernel[d + reach] = sum;
        }

        return Normalize(kernel);
    }

    private static float[] Normalize(double[] taps)
    {
        double total = taps.Sum();
        return taps.Select(t => (float)(t / total)).ToArray();
    }

    private static void MirrorRow(ReadOnlySpan<float> row, float[] padded, int margin)
    {
        row.CopyTo(padded.AsSpan(margin));
        int width = row.Length;
        for (int i = 0; i < margin; i++)
        {
            padded[i] = row[Mirror(i - margin, width)];
            padded[margin + width + i] = row[Mirror(width + i, width)];
        }
    }

    private static float Dot(ReadOnlySpan<float> taps, ReadOnlySpan<float> values)
    {
        int lanes = Vector<float>.Count;
        var acc = Vector<float>.Zero;
        int t = 0;
        for (; t <= taps.Length - lanes; t += lanes)
        {
            acc += new Vector<float>(taps[t..]) * new Vector<float>(values[t..]);
        }

        float sum = Vector.Sum(acc);
        for (; t < taps.Length; t++)
        {
            sum += taps[t] * values[t];
        }

        return sum;
    }

    private static void AddScaled(Span<float> output, ReadOnlySpan<float> input, float weight)
    {
        int lanes = Vector<float>.Count;
        var w = new Vector<float>(weight);
        int x = 0;
        for (; x <= output.Length - lanes; x += lanes)
        {
            (new Vector<float>(output[x..]) + (w * new Vector<float>(input[x..]))).CopyTo(output[x..]);
        }

        for (; x < output.Length; x++)
        {
            output[x] += weight * input[x];
        }
    }

    /// <summary>Receives one finished row.</summary>
    /// <param name="y">The row index.</param>
    /// <param name="row">The row samples.</param>
    internal delegate void RowAction(int y, Span<float> row);
}
