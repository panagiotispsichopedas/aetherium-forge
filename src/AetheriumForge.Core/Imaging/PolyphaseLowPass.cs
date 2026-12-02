using System.Collections.Concurrent;
using System.Numerics;

namespace AetheriumForge.Core.Imaging;

/// <summary>
/// The spatial form of the frequency-merge low-pass for an image that is an integer multiple <c>k</c> of the source size: the image is
/// decimated by <c>m</c> with a <c>√H</c> filter and interpolated back with a <c>√H</c> filter, separably per axis. <c>m</c> is the largest
/// divisor of <c>k</c> whose intermediate grid still holds the whole pass band (<c>k / m ≥</c> <see cref="FrequencyMerge.StopBand"/>), so
/// for the usual 4× model <c>m = 2</c>. The cost is about 4 × (taps ÷ m) multiply-adds per pixel and channel, a fraction of a direct
/// convolution or an FFT at the full size.
/// </summary>
/// <remarks>
/// <para>Each axis applies <c>√H</c> twice, so the pair has the response <c>H(rx)·H(ry)</c>, the separable form of
/// <c>H(max(rx, ry))</c>. The two differ only where both axes are inside the transition band; the tests bound the difference against the
/// exact FFT form. Both filters are zero above <see cref="FrequencyMerge.StopBand"/>, which the intermediate grid can represent, so
/// decimation does not alias and interpolation leaves no images.</para>
/// <para>The intermediate samples sit at fine coordinate <c>m·j + (m − 1)/2</c>. Edges are mirrored at both rates.</para>
/// </remarks>
internal sealed class PolyphaseLowPass
{
    /// <summary>The filter half-width in transition bandwidths (support = this ÷ transition width, in fine pixels).</summary>
    internal const double HalfWidthInTransitions = 2.0;

    private static readonly ConcurrentDictionary<int, PolyphaseLowPass?> Cache = new();

    private PolyphaseLowPass(int factor, float[] down, float[][] up, int[] upFirst)
    {
        Factor = factor;
        Down = down;
        Up = up;
        UpFirst = upFirst;
    }

    /// <summary>Gets the decimation factor <c>m</c> between the image and the intermediate grid.</summary>
    public int Factor { get; }

    /// <summary>Gets the decimation taps: output <c>j</c> reads fine samples <c>m·j + (m − M)/2 + t</c>, <c>t = 0..M−1</c>.</summary>
    public float[] Down { get; }

    /// <summary>Gets the interpolation taps per phase <c>φ</c>, in ascending intermediate order.</summary>
    public float[][] Up { get; }

    /// <summary>Gets, per phase, the intermediate index of the first interpolation tap relative to <c>q</c> for fine sample <c>m·q + φ</c>.</summary>
    public int[] UpFirst { get; }

    private int DownOffset => (Factor - Down.Length) / 2;

    /// <summary>Gets the kernels for an image <paramref name="scale"/> times the source size (cached).</summary>
    /// <param name="scale">The integer scale <c>k</c>, at least 1.</param>
    /// <returns>The kernels, or <see langword="null"/> when no decimation factor keeps the pass band (<c>k</c> below the stop band).</returns>
    public static PolyphaseLowPass? Get(int scale)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(scale, 1);
        return Cache.GetOrAdd(scale, Build);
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
    /// <returns>The plane, (<paramref name="width"/> ÷ m) × <paramref name="height"/>.</returns>
    public float[] DecimateX(float[] source, int width, int height) => DecimateX(source, 0, null, 0, width, height);

    /// <summary>
    /// Decimates the rows (x axis) of <c>minuend − subtrahend</c> by <see cref="Factor"/>, one plane of each, without building
    /// the difference plane.
    /// </summary>
    /// <param name="minuend">The first image's data.</param>
    /// <param name="minuendOffset">The index of the plane's first sample in <paramref name="minuend"/>.</param>
    /// <param name="subtrahend">The second image's data, or <see langword="null"/> to decimate <paramref name="minuend"/> alone.</param>
    /// <param name="subtrahendOffset">The index of the plane's first sample in <paramref name="subtrahend"/>.</param>
    /// <param name="width">The width; a multiple of <see cref="Factor"/>.</param>
    /// <param name="height">The height.</param>
    /// <returns>The plane, (<paramref name="width"/> ÷ m) × <paramref name="height"/>.</returns>
    public float[] DecimateX(float[] minuend, int minuendOffset, float[]? subtrahend, int subtrahendOffset, int width, int height)
    {
        float[] source = minuend;
        int outWidth = width / Factor;
        int factor = Factor;

        // The margin is a multiple of m, so the mirrored row splits into m phase rows: padded[m·i + r] = phases[r][i].
        int margin = factor * (((Down.Length + factor) / factor) + 1);
        int paddedLength = width + (2 * margin);
        int phaseLength = (paddedLength / factor) + Vector<float>.Count + 1;
        var result = new float[outWidth * height];
        float[] taps = Down;
        int tapOffset = DownOffset + margin;
        Parallel.For(0, height, () => (new float[paddedLength], new float[factor * phaseLength], new float[width]), (y, _, buffers) =>
        {
            var (padded, phases, line) = buffers;
            ReadOnlySpan<float> row = source.AsSpan(minuendOffset + (y * width), width);
            if (subtrahend is not null)
            {
                Subtract(row, subtrahend.AsSpan(subtrahendOffset + (y * width), width), line);
                row = line;
            }

            MirrorRow(row, padded, margin);
            for (int i = 0; i < paddedLength; i++)
            {
                phases[((i % factor) * phaseLength) + (i / factor)] = padded[i];
            }

            // output[j] = Σ_t taps[t]·padded[m·j + offset + t]; each tap reads one phase row contiguously, so j runs in SIMD lanes.
            Span<float> output = result.AsSpan(y * outWidth, outWidth);
            output.Clear();
            for (int t = 0; t < taps.Length; t++)
            {
                int u = tapOffset + t;
                AddScaled(output, phases.AsSpan(((u % factor) * phaseLength) + (u / factor), outWidth), taps[t]);
            }

            return buffers;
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

    /// <summary>Interpolates the columns (y axis) of an intermediate plane by <see cref="Factor"/>.</summary>
    /// <param name="source">The plane.</param>
    /// <param name="width">The width.</param>
    /// <param name="height">The intermediate height.</param>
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
    /// Interpolates the rows (x axis) of an intermediate plane by <see cref="Factor"/> and hands each finished fine row to
    /// <paramref name="consume"/> (so the caller can fuse its own per-pixel work without another full-size buffer).
    /// </summary>
    /// <param name="source">The plane.</param>
    /// <param name="width">The intermediate width.</param>
    /// <param name="height">The height.</param>
    /// <param name="consume">Receives the row index and the interpolated row (width × k); the span is reused after the call.</param>
    public void InterpolateX(float[] source, int width, int height, RowAction consume)
    {
        ArgumentNullException.ThrowIfNull(consume);
        int outWidth = width * Factor;
        int margin = MaxUpLength() + Factor;
        Parallel.For(0, height, () => (new float[width + (2 * margin)], new float[outWidth], new float[width]), (y, _, buffers) =>
        {
            var (padded, row, phaseRow) = buffers;
            MirrorRow(source.AsSpan(y * width, width), padded, margin);

            // Per phase φ: row[m·q + φ] = Σ_t taps[t]·padded[q + first + t]; each tap reads contiguously, so q runs in SIMD lanes.
            for (int phase = 0; phase < Factor; phase++)
            {
                float[] taps = Up[phase];
                int first = UpFirst[phase] + margin;
                Span<float> values = phaseRow;
                values.Clear();
                for (int t = 0; t < taps.Length; t++)
                {
                    AddScaled(values, padded.AsSpan(first + t, width), taps[t]);
                }

                for (int q = 0; q < width; q++)
                {
                    row[(q * Factor) + phase] = values[q];
                }
            }

            consume(y, row);
            return buffers;
        }, _ => { });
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

    private static PolyphaseLowPass? Build(int scale)
    {
        // The largest divisor m of k whose grid (Nyquist k/m in source-Nyquist units) still holds the whole pass band.
        int factor = 0;
        for (int m = scale; m >= 1; m--)
        {
            if (scale % m == 0 && (double)scale / m >= FrequencyMerge.StopBand)
            {
                factor = m;
                break;
            }
        }

        if (factor == 0)
        {
            return null;
        }

        // Fine-rate source Nyquist and the √H transition width, in cycles per fine pixel.
        double cutoff = 0.5 / scale;
        double transition = (FrequencyMerge.StopBand - FrequencyMerge.PassBand) * cutoff;
        double half = HalfWidthInTransitions / transition;

        // Decimation: M taps on half-integer offsets for even m (integer for odd m), centred on the intermediate sample.
        int count = 2 * (int)Math.Ceiling(half);
        if (factor % 2 == 1)
        {
            count++;
        }

        var down = new double[count];
        for (int t = 0; t < count; t++)
        {
            down[t] = Impulse(t - ((count - 1) / 2.0), cutoff, half);
        }

        // Interpolation per phase: fine sample m·q + φ reads intermediate samples j with offset τ = m·(q − j) + φ − (m − 1)/2.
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

        return new PolyphaseLowPass(factor, Normalize(down), up, upFirst);
    }

    // The windowed impulse response of √H at fine offset τ.
    private static double Impulse(double tau, double cutoff, double half)
    {
        if (Math.Abs(tau) > half)
        {
            return 0.0;
        }

        const int Steps = 1024;
        double stop = FrequencyMerge.StopBand * cutoff;
        double sum = 0.0;
        for (int i = 0; i < Steps; i++)
        {
            double f = (i + 0.5) / Steps * stop;
            sum += Math.Sqrt(FrequencyMerge.Response(f / cutoff)) * Math.Cos(2 * Math.PI * f * tau);
        }

        double window = 0.5 + (0.5 * Math.Cos(Math.PI * tau / (half + 1)));
        return sum * window;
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

    private static void Subtract(ReadOnlySpan<float> a, ReadOnlySpan<float> b, Span<float> result)
    {
        int lanes = Vector<float>.Count;
        int i = 0;
        for (; i <= a.Length - lanes; i += lanes)
        {
            (new Vector<float>(a[i..]) - new Vector<float>(b[i..])).CopyTo(result[i..]);
        }

        for (; i < a.Length; i++)
        {
            result[i] = a[i] - b[i];
        }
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
