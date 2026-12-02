namespace AetheriumForge.Core.Imaging.Quality;

/// <summary>
/// The output-quality metrics of IMPLEMENTATION_GUIDE §9a: the finished output <c>T</c> (level 0) against the vanilla texture <c>V</c>
/// (level 0), all on Rec.709 luma (<c>0.2126 R + 0.7152 G + 0.0722 B</c>) of 0–1 values as stored (not linearised).
/// </summary>
/// <remarks>
/// <para>The definitions follow the 2026-12-01 measurement study (Python/SciPy), so the numbers are comparable:</para>
/// <list type="bullet">
/// <item>Resizes are Pillow Lanczos-3 (<see cref="ImageOps.Resize"/>), applied to the luma plane.</item>
/// <item>Box filters and the SSIM Gaussian mirror the edge (SciPy <c>reflect</c>, the edge sample repeated); the Laplacian is the
/// 5-point stencil with wrapped edges (SciPy <c>laplace</c>, <c>mode="wrap"</c>).</item>
/// <item>"Inside 4×4 blocks" keeps the Laplacian samples whose row and column are 1 or 2 modulo 4, so DXT block edges do not count.</item>
/// </list>
/// <para>Every method is pure and thread-safe. The images may be any size; <c>T</c> is normally an integer multiple of <c>V</c>.</para>
/// </remarks>
public static class QualityMetrics
{
    /// <summary>The red weight of Rec.709 luma.</summary>
    public const double RedWeight = 0.2126;

    /// <summary>The green weight of Rec.709 luma.</summary>
    public const double GreenWeight = 0.7152;

    /// <summary>The blue weight of Rec.709 luma.</summary>
    public const double BlueWeight = 0.0722;

    /// <summary>The local-contrast window (pixels per side).</summary>
    public const int LocalContrastWindow = 7;

    /// <summary>The SSIM Gaussian sigma in pixels.</summary>
    public const double SsimSigma = 1.5;

    /// <summary>
    /// Computes every metric for one texture.
    /// </summary>
    /// <param name="vanilla">The vanilla level 0 (RGBA; alpha is ignored).</param>
    /// <param name="output">The output level 0.</param>
    /// <returns>The report.</returns>
    public static QualityReport Measure(RgbaImage vanilla, RgbaImage output)
    {
        ArgumentNullException.ThrowIfNull(vanilla);
        ArgumentNullException.ThrowIfNull(output);
        return Measure(Luma(vanilla), Luma(output));
    }

    /// <summary>
    /// Computes every metric from luma planes.
    /// </summary>
    /// <param name="vanilla">The vanilla luma (one channel).</param>
    /// <param name="output">The output luma (one channel).</param>
    /// <returns>The report.</returns>
    public static QualityReport Measure(PlanarImage vanilla, PlanarImage output)
    {
        CheckLuma(vanilla, nameof(vanilla));
        CheckLuma(output, nameof(output));
        PlanarImage downsized = ResizeTo(output, vanilla.Width, vanilla.Height);
        PlanarImage roundTrip = ResizeTo(ResizeTo(vanilla, output.Width, output.Height), vanilla.Width, vanilla.Height);
        double vanillaStd = MeanLocalStd(vanilla);
        return new QualityReport(
            LumaShiftPercent: LumaShift(vanilla, output),
            LocalContrast: MeanLocalStd(downsized) / vanillaStd,
            DetailVsLanczos: LaplacianVariance(downsized, blockInteriorOnly: true) / LaplacianVariance(roundTrip, blockInteriorOnly: true),
            AtDistance: AtDistance(vanilla, output),
            Ssim: Ssim(downsized, vanilla),
            BlockGrid: BlockGrid(vanilla, output),
            NewDetail: NewDetail(vanilla, output))
        {
            LanczosLocalContrast = MeanLocalStd(roundTrip) / vanillaStd,
            LanczosSsim = Ssim(roundTrip, vanilla),
        };
    }

    /// <summary>Gets the luma plane of an RGBA image.</summary>
    /// <param name="image">The image.</param>
    /// <returns>A one-channel plane, 0–1.</returns>
    public static PlanarImage Luma(RgbaImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        return Luma(ImageOps.ToPlanarRgb(image));
    }

    /// <summary>Gets the luma plane of a three-channel planar image.</summary>
    /// <param name="rgb">The image (at least 3 channels; R, G, B first).</param>
    /// <returns>A one-channel plane.</returns>
    /// <exception cref="ArgumentException"><paramref name="rgb"/> has fewer than 3 channels.</exception>
    public static PlanarImage Luma(PlanarImage rgb)
    {
        ArgumentNullException.ThrowIfNull(rgb);
        if (rgb.Channels < 3)
        {
            throw new ArgumentException("Luma needs R, G and B planes.", nameof(rgb));
        }

        int plane = rgb.Width * rgb.Height;
        var luma = new PlanarImage(1, rgb.Width, rgb.Height);
        float[] source = rgb.Data;
        Parallel.For(0, rgb.Height, y =>
        {
            for (int i = y * rgb.Width; i < (y + 1) * rgb.Width; i++)
            {
                luma.Data[i] = (float)((RedWeight * source[i]) + (GreenWeight * source[plane + i]) + (BlueWeight * source[(2 * plane) + i]));
            }
        });
        return luma;
    }

    /// <summary>Luma shift in percent: <c>100 × (mean(T) / mean(V) − 1)</c>. Target: within ±0.5.</summary>
    /// <param name="vanilla">The vanilla luma.</param>
    /// <param name="output">The output luma.</param>
    /// <returns>The shift in percent (negative = darker).</returns>
    public static double LumaShift(PlanarImage vanilla, PlanarImage output)
    {
        CheckLuma(vanilla, nameof(vanilla));
        CheckLuma(output, nameof(output));
        return 100.0 * ((Mean(output.Data) / Mean(vanilla.Data)) - 1.0);
    }

    /// <summary>
    /// Local contrast: <c>T</c> resized to the vanilla size, mean 7×7 local std ÷ the same for <c>V</c>. Target: at least the plain-Lanczos
    /// ceiling − 0.01 (<see cref="QualityReport.LanczosLocalContrast"/>).
    /// </summary>
    /// <param name="vanilla">The vanilla luma.</param>
    /// <param name="output">The output luma.</param>
    /// <returns>The ratio.</returns>
    public static double LocalContrast(PlanarImage vanilla, PlanarImage output)
    {
        CheckLuma(vanilla, nameof(vanilla));
        CheckLuma(output, nameof(output));
        return MeanLocalStd(ResizeTo(output, vanilla.Width, vanilla.Height)) / MeanLocalStd(vanilla);
    }

    /// <summary>
    /// Detail ÷ Lanczos: the in-block Laplacian variance of <c>T</c> at the vanilla size ÷ that of a plain Lanczos upscale (to the output
    /// size) and downscale of <c>V</c>. Target: ≥ 0.95.
    /// </summary>
    /// <param name="vanilla">The vanilla luma.</param>
    /// <param name="output">The output luma.</param>
    /// <returns>The ratio.</returns>
    public static double DetailVsLanczos(PlanarImage vanilla, PlanarImage output)
    {
        CheckLuma(vanilla, nameof(vanilla));
        CheckLuma(output, nameof(output));
        return DetailVsLanczosCore(vanilla, output, ResizeTo(output, vanilla.Width, vanilla.Height));
    }

    /// <summary>
    /// At distance: <c>T</c> box-halved down to the vanilla size (mip emulation; a remaining non-power-of-two step is a Lanczos resize),
    /// its Laplacian variance ÷ that of <c>V</c>.
    /// Target: ≥ 0.98 after Q3.
    /// </summary>
    /// <param name="vanilla">The vanilla luma.</param>
    /// <param name="output">The output luma.</param>
    /// <returns>The ratio.</returns>
    public static double AtDistance(PlanarImage vanilla, PlanarImage output)
    {
        CheckLuma(vanilla, nameof(vanilla));
        CheckLuma(output, nameof(output));
        // Box-halve while the next level is still at least the vanilla size, then Lanczos the rest of the way (non-power-of-two ratios).
        PlanarImage mip = output;
        while (mip.Width / 2 >= vanilla.Width && mip.Height / 2 >= vanilla.Height)
        {
            mip = BoxHalve(mip);
        }

        mip = ResizeTo(mip, vanilla.Width, vanilla.Height);
        return LaplacianVariance(mip, blockInteriorOnly: false) / LaplacianVariance(vanilla, blockInteriorOnly: false);
    }

    /// <summary>
    /// SSIM with a Gaussian window (σ 1.5), averaged over the image. <paramref name="a"/> and <paramref name="b"/> have the same size.
    /// Target (T at the vanilla size against V): at least the plain-Lanczos ceiling − 0.01 (<see cref="QualityReport.LanczosSsim"/>).
    /// </summary>
    /// <param name="a">The first luma plane.</param>
    /// <param name="b">The second luma plane.</param>
    /// <returns>The mean SSIM, at most 1.</returns>
    /// <exception cref="ArgumentException">The planes differ in size.</exception>
    public static double Ssim(PlanarImage a, PlanarImage b)
    {
        CheckLuma(a, nameof(a));
        CheckLuma(b, nameof(b));
        if (a.Width != b.Width || a.Height != b.Height)
        {
            throw new ArgumentException("SSIM needs two planes of the same size.", nameof(b));
        }

        const double C1 = 0.01 * 0.01;
        const double C2 = 0.03 * 0.03;
        int length = a.Data.Length;
        var aa = new float[length];
        var bb = new float[length];
        var ab = new float[length];
        for (int i = 0; i < length; i++)
        {
            aa[i] = a.Data[i] * a.Data[i];
            bb[i] = b.Data[i] * b.Data[i];
            ab[i] = a.Data[i] * b.Data[i];
        }

        double[] kernel = GaussianKernel(SsimSigma);
        int width = a.Width;
        int height = a.Height;
        double[] muA = Separable(a.Data, width, height, kernel);
        double[] muB = Separable(b.Data, width, height, kernel);
        double[] sAA = Separable(aa, width, height, kernel);
        double[] sBB = Separable(bb, width, height, kernel);
        double[] sAB = Separable(ab, width, height, kernel);
        double sum = 0.0;
        for (int i = 0; i < length; i++)
        {
            double varA = sAA[i] - (muA[i] * muA[i]);
            double varB = sBB[i] - (muB[i] * muB[i]);
            double cov = sAB[i] - (muA[i] * muB[i]);
            sum += ((2 * muA[i] * muB[i]) + C1) * ((2 * cov) + C2) / (((muA[i] * muA[i]) + (muB[i] * muB[i]) + C1) * (varA + varB + C2));
        }

        return sum / length;
    }

    /// <summary>
    /// Block grid: on <c>T</c>, the mean horizontal gradient across source 4×4 block boundaries ÷ the gradient one source pixel inside
    /// the blocks. Target: ≤ 1.2; higher means DXT staircase artefacts were sharpened.
    /// </summary>
    /// <param name="vanilla">The vanilla luma (sets the source pixel size).</param>
    /// <param name="output">The output luma.</param>
    /// <returns>The ratio.</returns>
    public static double BlockGrid(PlanarImage vanilla, PlanarImage output)
    {
        CheckLuma(vanilla, nameof(vanilla));
        CheckLuma(output, nameof(output));
        // Each output column belongs to source column floor(x · w_V / w_T); a gradient between two output columns from different source
        // columns crosses a source pixel boundary: a block edge when it leaves column 3 of a 4-column block (period 4 · w_T / w_V output
        // pixels), "inside" when it leaves column 0 or 2. Works for non-integer ratios.
        double ratio = (double)vanilla.Width / output.Width;
        double edge = 0.0;
        double near = 0.0;
        long edgeCount = 0;
        long nearCount = 0;
        int width = output.Width;
        for (int y = 0; y < output.Height; y++)
        {
            int row = y * width;
            for (int x = 0; x < width - 1; x++)
            {
                long source = (long)Math.Floor(x * ratio);
                long next = (long)Math.Floor((x + 1) * ratio);
                if (next == source)
                {
                    continue;
                }

                double gradient = Math.Abs(output.Data[row + x + 1] - output.Data[row + x]);
                long column = source % 4;
                if (column == 3)
                {
                    edge += gradient;
                    edgeCount++;
                }
                else if (column is 0 or 2)
                {
                    near += gradient;
                    nearCount++;
                }
            }
        }

        return edgeCount == 0 || nearCount == 0 ? double.NaN : (edge / edgeCount) / (near / nearCount);
    }

    /// <summary>
    /// New detail: the share of the (mean-removed) spectral power of <c>T</c> above the source Nyquist,
    /// <c>max(|fx| / (w_V / 2), |fy| / (h_V / 2)) &gt; 1</c> with frequencies in cycles per image. Reported, no target.
    /// </summary>
    /// <remarks>A size that is not a power of two is tapered at its border (Tukey window, 1/16 of the size per side) and zero-padded (after
    /// removing the mean) for the transform.</remarks>
    /// <param name="vanilla">The vanilla luma (sets the Nyquist).</param>
    /// <param name="output">The output luma.</param>
    /// <returns>The share, 0–1.</returns>
    public static double NewDetail(PlanarImage vanilla, PlanarImage output)
    {
        CheckLuma(vanilla, nameof(vanilla));
        CheckLuma(output, nameof(output));
        int width = output.Width;
        int height = output.Height;
        int paddedWidth = Fft.NextPowerOfTwo(width);
        int paddedHeight = Fft.NextPowerOfTwo(height);
        float mean = (float)Mean(output.Data);
        var re = new float[(long)paddedWidth * paddedHeight];
        var im = new float[re.Length];

        // A size that needs zero padding is tapered to 0 over its border first (a Tukey window), so the step into the padding does not
        // show up as high-frequency power. Power-of-two sizes are not padded and not windowed (periodic, as in the study).
        float[] taperX = Taper(width, paddedWidth != width);
        float[] taperY = Taper(height, paddedHeight != height);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                re[(y * paddedWidth) + x] = (output.Data[(y * width) + x] - mean) * taperX[x] * taperY[y];
            }
        }

        Fft.TransformRows(re, im, paddedWidth, paddedHeight, inverse: false);
        var all = new (int First, int Count)[] { (0, paddedWidth) };
        Parallel.ForEach(Fft.ColumnBlocks(all), block => Fft.TransformColumns(re, im, paddedWidth, paddedHeight, block.First, block.Count, inverse: false));

        double[] rx = AxisFrequencies(paddedWidth, width, vanilla.Width);
        double[] ry = AxisFrequencies(paddedHeight, height, vanilla.Height);
        double total = 0.0;
        double above = 0.0;
        var gate = new Lock();
        Parallel.For(0, paddedHeight, () => (Total: 0.0, Above: 0.0), (y, _, acc) =>
        {
            int row = y * paddedWidth;
            for (int x = 0; x < paddedWidth; x++)
            {
                double power = ((double)re[row + x] * re[row + x]) + ((double)im[row + x] * im[row + x]);
                acc.Total += power;
                if (Math.Max(rx[x], ry[y]) > 1.0)
                {
                    acc.Above += power;
                }
            }

            return acc;
        }, acc =>
        {
            lock (gate)
            {
                total += acc.Total;
                above += acc.Above;
            }
        });

        return total == 0.0 ? 0.0 : above / total;
    }

    /// <summary>Gets the mean 7×7 local standard deviation, <c>sqrt(max(E[g²] − E[g]², 0))</c> with mirrored edges.</summary>
    /// <param name="luma">The luma plane.</param>
    /// <param name="window">The box size.</param>
    /// <returns>The mean local std.</returns>
    public static double MeanLocalStd(PlanarImage luma, int window = LocalContrastWindow)
    {
        CheckLuma(luma, nameof(luma));
        ArgumentOutOfRangeException.ThrowIfLessThan(window, 1);
        var kernel = Enumerable.Repeat(1.0 / window, window).ToArray();
        var squares = new float[luma.Data.Length];
        for (int i = 0; i < squares.Length; i++)
        {
            squares[i] = luma.Data[i] * luma.Data[i];
        }

        double[] mean = Separable(luma.Data, luma.Width, luma.Height, kernel);
        double[] meanSquare = Separable(squares, luma.Width, luma.Height, kernel);
        double sum = 0.0;
        for (int i = 0; i < mean.Length; i++)
        {
            sum += Math.Sqrt(Math.Max(meanSquare[i] - (mean[i] * mean[i]), 0.0));
        }

        return sum / mean.Length;
    }

    /// <summary>Gets the variance of the 5-point Laplacian with wrapped edges.</summary>
    /// <param name="luma">The luma plane.</param>
    /// <param name="blockInteriorOnly"><see langword="true"/> to keep only samples whose row and column are 1 or 2 modulo 4.</param>
    /// <returns>The variance.</returns>
    public static double LaplacianVariance(PlanarImage luma, bool blockInteriorOnly)
    {
        CheckLuma(luma, nameof(luma));
        int width = luma.Width;
        int height = luma.Height;
        float[] g = luma.Data;
        double sum = 0.0;
        double sumSquares = 0.0;
        long count = 0;
        for (int y = 0; y < height; y++)
        {
            if (blockInteriorOnly && (y % 4) is not (1 or 2))
            {
                continue;
            }

            int up = ((y - 1 + height) % height) * width;
            int down = ((y + 1) % height) * width;
            int row = y * width;
            for (int x = 0; x < width; x++)
            {
                if (blockInteriorOnly && (x % 4) is not (1 or 2))
                {
                    continue;
                }

                int left = (x - 1 + width) % width;
                int right = (x + 1) % width;
                double laplacian = (double)g[up + x] + g[down + x] + g[row + left] + g[row + right] - (4.0 * g[row + x]);
                sum += laplacian;
                sumSquares += laplacian * laplacian;
                count++;
            }
        }

        if (count == 0)
        {
            return 0.0;
        }

        double mean = sum / count;
        return Math.Max((sumSquares / count) - (mean * mean), 0.0);
    }

    /// <summary>Halves a plane with a 2×2 box (a mip step); an odd last row or column is dropped.</summary>
    /// <param name="luma">The plane, at least 2×2.</param>
    /// <returns>The halved plane.</returns>
    public static PlanarImage BoxHalve(PlanarImage luma)
    {
        CheckLuma(luma, nameof(luma));
        int width = luma.Width / 2;
        int height = luma.Height / 2;
        var result = new PlanarImage(1, Math.Max(1, width), Math.Max(1, height));
        for (int y = 0; y < result.Height; y++)
        {
            for (int x = 0; x < result.Width; x++)
            {
                int top = (2 * y * luma.Width) + (2 * x);
                int bottom = top + luma.Width;
                result.Data[(y * result.Width) + x] = 0.25f * (luma.Data[top] + luma.Data[top + 1] + luma.Data[bottom] + luma.Data[bottom + 1]);
            }
        }

        return result;
    }

    private static double DetailVsLanczosCore(PlanarImage vanilla, PlanarImage output, PlanarImage downsized)
    {
        PlanarImage roundTrip = ResizeTo(ResizeTo(vanilla, output.Width, output.Height), vanilla.Width, vanilla.Height);
        return LaplacianVariance(downsized, blockInteriorOnly: true) / LaplacianVariance(roundTrip, blockInteriorOnly: true);
    }

    private static PlanarImage ResizeTo(PlanarImage image, int width, int height) =>
        image.Width == width && image.Height == height ? image : ImageOps.Resize(image, width, height, ResizeFilter.Lanczos3);

    private static float[] Taper(int size, bool apply)
    {
        var weights = new float[size];
        Array.Fill(weights, 1f);
        if (!apply)
        {
            return weights;
        }

        int border = Math.Max(1, size / 16);
        for (int i = 0; i < border && i < size; i++)
        {
            float w = (float)(0.5 - (0.5 * Math.Cos(Math.PI * (i + 0.5) / border)));
            weights[i] = Math.Min(weights[i], w);
            weights[size - 1 - i] = Math.Min(weights[size - 1 - i], w);
        }

        return weights;
    }

    private static double[] AxisFrequencies(int padded, int size, int sourceSize)
    {
        var r = new double[padded];
        for (int m = 0; m < padded; m++)
        {
            int signed = m <= padded / 2 ? m : m - padded;
            double cyclesPerImage = Math.Abs(signed) * (double)size / padded;
            r[m] = cyclesPerImage / (sourceSize / 2.0);
        }

        return r;
    }

    private static double Mean(float[] data)
    {
        double sum = 0.0;
        foreach (float value in data)
        {
            sum += value;
        }

        return sum / data.Length;
    }

    // SciPy gaussian_filter: truncate 4.0, radius = int(4·σ + 0.5), normalised.
    private static double[] GaussianKernel(double sigma)
    {
        int radius = (int)((4.0 * sigma) + 0.5);
        var kernel = new double[(2 * radius) + 1];
        for (int i = -radius; i <= radius; i++)
        {
            kernel[i + radius] = Math.Exp(-0.5 * i * i / (sigma * sigma));
        }

        double total = kernel.Sum();
        return kernel.Select(k => k / total).ToArray();
    }

    // Separable correlation with SciPy "reflect" edges (d c b a | a b c d | d c b a); the kernel origin is its centre (left of centre
    // for an even length, as SciPy's uniform_filter).
    private static double[] Separable(float[] data, int width, int height, double[] kernel)
    {
        int origin = kernel.Length / 2;
        var horizontal = new double[data.Length];
        Parallel.For(0, height, y =>
        {
            int row = y * width;
            for (int x = 0; x < width; x++)
            {
                double sum = 0.0;
                for (int t = 0; t < kernel.Length; t++)
                {
                    sum += kernel[t] * data[row + Reflect(x + t - origin, width)];
                }

                horizontal[row + x] = sum;
            }
        });

        var result = new double[data.Length];
        Parallel.For(0, height, y =>
        {
            int row = y * width;
            for (int t = 0; t < kernel.Length; t++)
            {
                int source = Reflect(y + t - origin, height) * width;
                double weight = kernel[t];
                for (int x = 0; x < width; x++)
                {
                    result[row + x] += weight * horizontal[source + x];
                }
            }
        });

        return result;
    }

    private static int Reflect(int index, int size)
    {
        int period = 2 * size;
        int m = index % period;
        if (m < 0)
        {
            m += period;
        }

        return m < size ? m : period - 1 - m;
    }

    private static void CheckLuma(PlanarImage image, string name)
    {
        ArgumentNullException.ThrowIfNull(image, name);
        if (image.Channels != 1)
        {
            throw new ArgumentException($"Expected a one-channel luma plane, got {image.Channels} channels.", name);
        }
    }
}
