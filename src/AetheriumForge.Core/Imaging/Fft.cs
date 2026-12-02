using System.Collections.Concurrent;
using System.Numerics;

namespace AetheriumForge.Core.Imaging;

/// <summary>
/// A small in-place radix-2 complex FFT on split real/imaginary float arrays, for power-of-two sizes. Rows are transformed one at a
/// time; columns are transformed many at once with <see cref="Vector{T}"/> lanes across adjacent columns, so both passes read memory
/// contiguously. Used by the frequency-split merge (<see cref="FrequencyMerge"/>) and the "new detail" quality metric.
/// </summary>
/// <remarks>The inverse transform is not scaled; callers divide by the element count.</remarks>
internal static class Fft
{
    private static readonly ConcurrentDictionary<int, (float[] Cos, float[] Sin)> TwiddleCache = new();
    private static readonly ConcurrentDictionary<int, int[]> BitReverseCache = new();

    /// <summary>Gets whether <paramref name="n"/> is a power of two (and at least 1).</summary>
    /// <param name="n">The size.</param>
    /// <returns><see langword="true"/> for 1, 2, 4, ...</returns>
    public static bool IsPowerOfTwo(int n) => n > 0 && (n & (n - 1)) == 0;

    /// <summary>Gets the smallest power of two that is at least <paramref name="n"/>.</summary>
    /// <param name="n">The size; at least 1.</param>
    /// <returns>The power of two.</returns>
    public static int NextPowerOfTwo(int n) => (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(1, n));

    /// <summary>
    /// Transforms one sequence in place.
    /// </summary>
    /// <param name="re">Real parts; the length is a power of two.</param>
    /// <param name="im">Imaginary parts; same length.</param>
    /// <param name="inverse"><see langword="true"/> for the (unscaled) inverse transform.</param>
    public static void Transform(Span<float> re, Span<float> im, bool inverse)
    {
        int n = re.Length;
        if (n <= 1)
        {
            return;
        }

        int[] reverse = BitReverse(n);
        for (int i = 0; i < n; i++)
        {
            int j = reverse[i];
            if (j > i)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }

        var (cos, sin) = Twiddles(n);
        float sign = inverse ? 1f : -1f;
        for (int size = 2; size <= n; size <<= 1)
        {
            int half = size >> 1;
            int step = n / size;
            for (int start = 0; start < n; start += size)
            {
                for (int k = 0; k < half; k++)
                {
                    float wr = cos[k * step];
                    float wi = sign * sin[k * step];
                    int a = start + k;
                    int b = a + half;
                    float tr = (re[b] * wr) - (im[b] * wi);
                    float ti = (re[b] * wi) + (im[b] * wr);
                    re[b] = re[a] - tr;
                    im[b] = im[a] - ti;
                    re[a] += tr;
                    im[a] += ti;
                }
            }
        }
    }

    /// <summary>
    /// Transforms every row of a row-major <paramref name="width"/> × <paramref name="height"/> complex image in place (in parallel).
    /// </summary>
    /// <param name="re">Real parts.</param>
    /// <param name="im">Imaginary parts.</param>
    /// <param name="width">Row length; a power of two.</param>
    /// <param name="height">Number of rows.</param>
    /// <param name="inverse"><see langword="true"/> for the inverse transform.</param>
    public static void TransformRows(float[] re, float[] im, int width, int height, bool inverse)
    {
        Parallel.For(0, height, y => Transform(re.AsSpan(y * width, width), im.AsSpan(y * width, width), inverse));
    }

    /// <summary>
    /// Splits runs of columns into blocks of at most <see cref="Vector{T}.Count"/> adjacent columns.
    /// </summary>
    /// <param name="runs">Ascending, non-overlapping runs of columns as (first, count).</param>
    /// <returns>The blocks as (first, count).</returns>
    public static List<(int First, int Count)> ColumnBlocks(IEnumerable<(int First, int Count)> runs)
    {
        int lanes = Vector<float>.Count;
        var blocks = new List<(int First, int Count)>();
        foreach (var (first, count) in runs)
        {
            for (int c = first; c < first + count; c += lanes)
            {
                blocks.Add((c, Math.Min(lanes, first + count - c)));
            }
        }

        return blocks;
    }

    /// <summary>
    /// Transforms <paramref name="count"/> adjacent columns (at most <see cref="Vector{T}.Count"/>) of a row-major complex image in
    /// place: a full block runs in SIMD lanes, a partial block one column at a time.
    /// </summary>
    /// <param name="re">Real parts.</param>
    /// <param name="im">Imaginary parts.</param>
    /// <param name="width">Row length.</param>
    /// <param name="height">Column length; a power of two.</param>
    /// <param name="first">The first column.</param>
    /// <param name="count">The number of columns.</param>
    /// <param name="inverse"><see langword="true"/> for the inverse transform.</param>
    public static void TransformColumns(float[] re, float[] im, int width, int height, int first, int count, bool inverse)
    {
        if (count == Vector<float>.Count)
        {
            TransformColumnBlock(re, im, width, height, first, inverse);
            return;
        }

        float[] colRe = new float[height];
        float[] colIm = new float[height];
        for (int c = first; c < first + count; c++)
        {
            for (int y = 0; y < height; y++)
            {
                colRe[y] = re[(y * width) + c];
                colIm[y] = im[(y * width) + c];
            }

            Transform(colRe, colIm, inverse);
            for (int y = 0; y < height; y++)
            {
                re[(y * width) + c] = colRe[y];
                im[(y * width) + c] = colIm[y];
            }
        }
    }

    private static void TransformColumnBlock(float[] re, float[] im, int width, int height, int column, bool inverse)
    {
        if (height <= 1)
        {
            return;
        }

        int[] reverse = BitReverse(height);
        Span<float> reSpan = re;
        Span<float> imSpan = im;
        for (int i = 0; i < height; i++)
        {
            int j = reverse[i];
            if (j > i)
            {
                int a = (i * width) + column;
                int b = (j * width) + column;
                var ra = new Vector<float>(reSpan[a..]);
                var ia = new Vector<float>(imSpan[a..]);
                new Vector<float>(reSpan[b..]).CopyTo(reSpan[a..]);
                new Vector<float>(imSpan[b..]).CopyTo(imSpan[a..]);
                ra.CopyTo(reSpan[b..]);
                ia.CopyTo(imSpan[b..]);
            }
        }

        var (cos, sin) = Twiddles(height);
        float sign = inverse ? 1f : -1f;
        for (int size = 2; size <= height; size <<= 1)
        {
            int half = size >> 1;
            int step = height / size;
            for (int start = 0; start < height; start += size)
            {
                for (int k = 0; k < half; k++)
                {
                    var wr = new Vector<float>(cos[k * step]);
                    var wi = new Vector<float>(sign * sin[k * step]);
                    int a = ((start + k) * width) + column;
                    int b = ((start + k + half) * width) + column;
                    var br = new Vector<float>(reSpan[b..]);
                    var bi = new Vector<float>(imSpan[b..]);
                    var ar = new Vector<float>(reSpan[a..]);
                    var ai = new Vector<float>(imSpan[a..]);
                    var tr = (br * wr) - (bi * wi);
                    var ti = (br * wi) + (bi * wr);
                    (ar - tr).CopyTo(reSpan[b..]);
                    (ai - ti).CopyTo(imSpan[b..]);
                    (ar + tr).CopyTo(reSpan[a..]);
                    (ai + ti).CopyTo(imSpan[a..]);
                }
            }
        }
    }

    private static (float[] Cos, float[] Sin) Twiddles(int n) => TwiddleCache.GetOrAdd(n, static size =>
    {
        int half = Math.Max(1, size / 2);
        var cos = new float[half];
        var sin = new float[half];
        for (int k = 0; k < half; k++)
        {
            double angle = 2.0 * Math.PI * k / size;
            cos[k] = (float)Math.Cos(angle);
            sin[k] = (float)Math.Sin(angle);
        }

        return (cos, sin);
    });

    private static int[] BitReverse(int n) => BitReverseCache.GetOrAdd(n, static size =>
    {
        int bits = BitOperations.Log2((uint)size);
        var table = new int[size];
        for (int i = 0; i < size; i++)
        {
            int r = 0;
            for (int b = 0; b < bits; b++)
            {
                r |= ((i >> b) & 1) << (bits - 1 - b);
            }

            table[i] = r;
        }

        return table;
    });
}
