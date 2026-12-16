using System.Numerics;
using System.Runtime.InteropServices;

namespace GravityCloud;

// The first three words of a constant-buffer register. Offsets are local
// to this range even when the total state exceeds 4 GiB.
[StructLayout(LayoutKind.Sequential)]
readonly record struct ParticleRange(int First, int Length, uint Stride = 16)
{
    public uint Bytes => checked((uint)Length * Stride);
}

sealed record WebSettings(int Count, int Seed, double Contrast = WebSettings.DefaultContrast,
                          int Resolution = 512, bool Glass = true, int Mesh = WebSettings.DefaultMesh,
                          int Field = WebSettings.DefaultField, GalaxySettings? Galaxy = null)
{
    public const double DefaultContrast = 0.060;
    public const int DefaultCount = 8_000_000, DefaultField = 64, DefaultMesh = 128;
    public const int GlassMesh = 128;
    public static readonly int[] Meshes = [128, 256];
    public static readonly int[] Fields = [64, 128, 256];
    public static readonly int[] LatticeCounts = [262144, 1000000, 2097152, 4096000, 8000000];
    public const int Billion = 1_000_000_000;
    public static readonly int[] Counts = [.. LatticeCounts, 16_000_000, 32_000_000, 64_000_000, 128_000_000, 256_000_000, 512_000_000, Billion];
    public static readonly int[] Resolutions = [256, 512, 1024, 2048];
    // At 1B, keep all six float components but cache light on the mesh.
    // Internal overrides let small GPU tests exercise the production layout.
    internal bool? CompactOverride { get; init; }
    internal bool Compact => CompactOverride ?? (Count >= Billion);
    internal uint Stride => Compact ? 12u : 16u;
    public int UploadCount => Count > 8_000_000 || Compact ? Math.Min(500_000, Count) : Count;
    public bool StreamGlass => Glass && UploadCount < Count;
    public long StateBytes => (long)Count * 2 * Stride;
    public long InitialBytes => StateBytes + UploadCount * 2L * Stride + (ScratchWords + DensityWords) * 4L;
    // Keep individual dispatches short on integrated GPUs. Existing single-pair
    // presets keep their layout. Recompute the size when the UI changes Count.
    internal int? BufferLimit { get; init; }
    internal int ParticlesPerBuffer => BufferLimit ?? (Count > 256_000_000 ? 64_000_000 : 256_000_000);

    internal IEnumerable<ParticleRange> ParticleRanges()
    {
        // Rotation reduces groups of 128 in global particle order.
        int limit = ParticlesPerBuffer;
        if (limit <= 0 || limit % 128 != 0 || limit > uint.MaxValue / Stride)
            throw new ArgumentOutOfRangeException(nameof(BufferLimit));
        for (int first = 0; first < Count; first += limit)
            yield return new(first, Math.Min(Count - first, limit), Stride);
    }

    public uint ScratchWords => Math.Max(5u * (uint)(Mesh * Mesh * Mesh),
        Galaxy == null ? 0u : 2048u + 4 * (((uint)Count + 127) / 128));
    // The light grids must survive histogram clears and local mesh solves.
    public uint DensityWords => Compact ? (uint)(Mesh*Mesh*Mesh + (Galaxy?.Refine == true ? 128*128*128 : 0)) : 0;
    // Must match wideSums() in web.comp.hlsl. The FFT already has two words per cell.
    public uint HistogramWordsPerChannel => Count > 128_000_000 ? 2u : 1u;

    // Resolution counts steps from a = 1/40 to a = 1, independent of when playback stops.
    public double StepSize => Math.Log(40) / Resolution;
    public double LogScale(double step) => (step - Resolution) * StepSize;
    public double Scale(double step) => Math.Exp(LogScale(step));
    public double Redshift(double step) => Math.Exp(-LogScale(step)) - 1;
    public string ScaleLabel(double step)
    {
        double log10 = LogScale(step) / Math.Log(10);
        if (log10 < 3) return Scale(step).ToString("0.000");
        if (log10 >= 9999) return $"10^{log10:0.#E0}";
        return $"{Math.Pow(10, log10 % 1):0.#}e{Math.Floor(log10)}";
    }
}

static class WebSeed
{
    internal const int GlassRun = 16_000_000;
    const int Bins = 32, BinWidth = WebSettings.GlassMesh / Bins;
    static int Bin(Vector3 p) => (int)p.X / BinWidth + Bins * ((int)p.Y / BinWidth + Bins * ((int)p.Z / BinWidth));

    // Pre-sort independent runs before all 40 relaxation passes. No whole
    // glass, second GPU download or global permutation is needed afterwards.
    internal static void SortedRandom(Random random, Span<Vector3> input, Span<Vector3> sorted)
    {
        int[] offsets = new int[Bins * Bins * Bins + 1];
        foreach (ref var point in input)
        {
            point = new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle()) * WebSettings.GlassMesh;
            offsets[Bin(point) + 1]++;
        }
        for (int i = 1; i < offsets.Length; i++) offsets[i] += offsets[i - 1];
        foreach (var point in input) sorted[offsets[Bin(point)]++] = point;
    }

    // Each resolution inherits the phases of all modes inside the previous
    // cutoff. Compare the same filaments as shorter waves are introduced.
    static int Id(int x, int y, int z, int size) =>
        (x & (size - 1)) + size * ((y & (size - 1)) + size * (z & (size - 1)));
    static int Freq(int i, int size) => i < size / 2 ? i : i - size;

    static void FFT(Complex[] data, int size, bool inverse)
    {
        // The large initial grids are built once on the CPU. Reuse twiddles
        // across independent rows and keep each worker's scratch line local.
        var reversed = new int[size];
        var roots = new Complex[size];
        for (int i = 1; i < size; i++)
            reversed[i] = (reversed[i >> 1] >> 1) | ((i & 1) * (size >> 1));
        for (int len = 1; len < size; len *= 2)
        {
            Complex twiddle = Complex.FromPolarCoordinates(1, (inverse ? 1 : -1) * Math.PI / len);
            roots[len] = Complex.One;
            for (int k = 1; k < len; k++) roots[len + k] = roots[len + k - 1] * twiddle;
        }
        foreach (int stride in new[] { 1, size, size * size })
        {
            Parallel.For(0, size, block =>
            {
                var line = new Complex[size];
                for (int row = block * size; row < (block + 1) * size; row++)
                {
                    int offset = row % stride + (row / stride) * stride * size;
                    for (int i = 0; i < size; i++)
                        line[reversed[i]] = data[offset + i * stride];
                    for (int len = 1; len < size; len *= 2)
                    {
                        for (int i = 0; i < size; i += len * 2)
                        for (int k = 0; k < len; k++)
                        {
                            Complex left = line[i + k];
                            Complex right = line[i + k + len] * roots[len + k];
                            line[i + k] = left + right;
                            line[i + k + len] = left - right;
                        }
                    }
                    for (int i = 0; i < size; i++)
                        data[offset + i * stride] = inverse ? line[i] / size : line[i];
                }
            });
        }
    }

    static Complex[] Noise(int size, int seed)
    {
        // Keep the original 64³ realization exactly. Higher-frequency shells
        // use independent streams. A real input gives conjugate-symmetric modes.
        int half = size / 2;
        Complex[]? coarse = size == 64 ? null : Noise(half, seed);
        var data = new Complex[size * size * size];
        var random = new Random(size == 64 ? seed : seed ^ (size << 20));
        void Fill(Random source, int start, int end)
        {
            for (int i = start; i < end; i++)
                data[i] = Math.Sqrt(-2 * Math.Log(1 - source.NextDouble())) * Math.Cos(Math.Tau * source.NextDouble());
        }
        if (coarse == null) Fill(random, 0, data.Length);
        else
        {
            int[] seeds = Enumerable.Range(0, size).Select(_ => random.Next()).ToArray();
            Parallel.For(0, size, z => Fill(new Random(seeds[z]), z * size * size, (z + 1) * size * size));
        }
        FFT(data, size, false);
        if (coarse == null) return data;

        // A white-noise FFT has RMS amplitude sqrt(number of grid sites).
        // Correct for the eightfold increase before applying the power spectrum.
        double gain = Math.Sqrt(8);
        int cutoff = half / 2 - 1;
        Parallel.For(0, half, z =>
        {
            int kz = Freq(z, half);
            for (int y = 0; y < half; y++)
            for (int x = 0; x < half; x++)
            {
                int kx = Freq(x, half), ky = Freq(y, half);
                if (kx * kx + ky * ky + kz * kz < cutoff * cutoff)
                    data[Id(kx, ky, kz, size)] = coarse[Id(x, y, z, half)] * gain;
            }
        });
        return data;
    }

    internal static Vector3[] Field(double rms, int seed, int size)
    {
        if (!WebSettings.Fields.Contains(size)) throw new ArgumentOutOfRangeException(nameof(size));
        int count = size * size * size;
        var displacement = new Vector3[count];
        if (rms == 0) return displacement;
        Complex[] modes = Noise(size, seed);
        // Keep the turnover at k=4 in box units. Extend the high-frequency
        // rolloff with resolution. The total density RMS remains user-controlled.
        int cutoff = size / 2 - 1;
        double rolloff = 18.0 * size / 64;
        var powers = new double[size];
        Parallel.For(0, size, z =>
        {
            double power = 0;
            int kz = Freq(z, size);
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                int kx = Freq(x, size), ky = Freq(y, size);
                double k2 = kx * kx + ky * ky + kz * kz;
                int i = x + size * (y + size * z);
                if (k2 == 0 || k2 >= cutoff * cutoff) { modes[i] = 0; continue; }
                Complex d = modes[i] * Math.Sqrt(Math.Sqrt(k2) * Math.Pow(1 + k2 / 16, -1.65) * Math.Exp(-k2 / (rolloff * rolloff)));
                power += d.Real * d.Real + d.Imaginary * d.Imaginary;
                modes[i] = Complex.ImaginaryOne * d / (Math.Tau * k2);
            }
            powers[z] = power;
        });
        double scale = rms * count / Math.Sqrt(powers.Sum());
        var work = new Complex[count];
        for (int axis = 0, stride = 1; axis < 3; axis++, stride *= size)
        {
            Parallel.For(0, size, z =>
            {
                for (int i = z * size * size; i < (z + 1) * size * size; i++)
                    work[i] = modes[i] * (scale * Freq((i / stride) % size, size));
            });
            FFT(work, size, true);
            Parallel.For(0, size, z =>
            {
                for (int i = z * size * size; i < (z + 1) * size * size; i++)
                    displacement[i][axis] = (float)work[i].Real;
            });
        }
        return displacement;
    }

    // Keep neighboring particles close in memory for coherent GPU gathers.
    // Bins only affect ordering. Coordinates stay continuous and periodic.
    internal delegate void ReadBlock(int offset, Span<Vector4> points);
    internal static Vector3[] OrderGlass(int count, Vector4[] scratch, ReadBlock read)
    {
        int[] offsets = new int[Bins * Bins * Bins + 1];
        // Two sequential scans avoid a second full copy of the positions.
        // When the whole glass fits, reuse the first download for both passes.
        var sorted = new Vector3[count];
        for (int pass = 0; pass < 2; pass++)
        {
            if (pass == 1)
                for (int i = 1; i < offsets.Length; i++) offsets[i] += offsets[i - 1];
            for (int first = 0; first < count; first += scratch.Length)
            {
                var block = scratch.AsSpan(0, Math.Min(count - first, scratch.Length));
                if (pass == 0 || count > scratch.Length) read(first, block);
                if (pass == 0)
                    foreach (var p in block) offsets[Bin(p.AsVector3()) + 1]++;
                else
                    foreach (var p in block) sorted[offsets[Bin(p.AsVector3())]++] = p.AsVector3() / WebSettings.GlassMesh;
            }
        }
        return sorted;
    }

    // First half = positions in mesh cells. Second half = dx/d ln(a),
    // staggered half a log-step behind the Zel'dovich displacements.
    public static Vector4[] Bodies(WebSettings settings, Vector3[]? glass = null)
    {
        var bodies = new Vector4[2 * settings.Count];
        Fill(settings, glass, Field(settings.Contrast, settings.Seed, settings.Field), 0, bodies);
        return bodies;
    }

    internal static void Fill(WebSettings settings, Vector3[]? glass, Vector3[] field, int first, Vector4[] bodies,
                              int glassStart = 0)
    {
        int n = settings.Count, side = (int)Math.Round(Math.Cbrt(n));
        int size = settings.Field;
        int stride = bodies.Length / 2;
        int length = Math.Min(n - first, stride);
        if (settings.Glass ? glass == null || glassStart < 0 || glassStart > first || first - glassStart + length > glass.Length
                           : glass != null || side * side * side != n)
            throw new ArgumentException("Initial particle layout does not match the web settings.");
        int mesh = settings.Mesh;
        float velocityScale = mesh * (float)Math.Exp(-settings.StepSize / 2);
        const int block = 8192;
        Parallel.For(0, (length + block - 1) / block, row =>
        {
            for (int j = row * block; j < Math.Min(length, (row + 1) * block); j++)
            {
                int i = first + j;
                var q = glass?[i - glassStart] ?? new Vector3(i % side + 0.5f, (i / side) % side + 0.5f, i / (side * side) + 0.5f) / side;
                Vector3 a = q * size;
                int x = (int)a.X, y = (int)a.Y, z = (int)a.Z;
                Vector3 Plane(int k) => Vector3.Lerp(
                    Vector3.Lerp(field[Id(x, y, k, size)], field[Id(x + 1, y, k, size)], a.X - x),
                    Vector3.Lerp(field[Id(x, y + 1, k, size)], field[Id(x + 1, y + 1, k, size)], a.X - x), a.Y - y);
                var displacement = Vector3.Lerp(Plane(z), Plane(z + 1), a.Z - z);
                var pos = q + displacement;
                pos -= new Vector3(MathF.Floor(pos.X), MathF.Floor(pos.Y), MathF.Floor(pos.Z));
                bodies[j] = new Vector4(pos * mesh, 1);
                bodies[stride + j] = new Vector4(displacement * velocityScale, 0);
            }
        });
    }
}
