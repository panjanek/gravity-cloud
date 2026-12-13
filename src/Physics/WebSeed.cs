using System.Numerics;

namespace GravityCloud;

sealed record WebSettings(int Count, int Seed, double Contrast = WebSettings.DefaultContrast,
                          int Resolution = 512, bool Glass = true, int Mesh = WebSettings.DefaultMesh)
{
    public const double DefaultContrast = 0.115;
    public const int DefaultMesh = 128;
    public static readonly int[] Meshes = [DefaultMesh, 256];
    // Exact cubes keep the regular lattice available at every count.
    public static readonly int[] Counts = [262144, 1000000, 2097152, 4096000, 8000000];
    public static readonly int[] Resolutions = [256, 512, 1024, 2048];

    // Resolution counts steps from a = 1/40 to a = 1, independent of when playback stops.
    public double StepSize => Math.Log(40) / Resolution;
    public double LogScale(long step) => (step - Resolution) * StepSize;
    public double Scale(long step) => Math.Exp(LogScale(step));
    public double Redshift(long step) => Math.Exp(-LogScale(step)) - 1;
    public string ScaleLabel(long step)
    {
        double log10 = LogScale(step) / Math.Log(10);
        if (log10 < 3) return Scale(step).ToString("0.000");
        if (log10 >= 9999) return $"10^{log10:0.#E0}";
        return $"{Math.Pow(10, log10 % 1):0.#}e{Math.Floor(log10)}";
    }
}

static class WebSeed
{
    // A Gaussian density field on a fixed 64^3 lattice. Positions and velocities
    // use one longitudinal displacement field (growing mode of an EdS universe).
    const int L = 64, N = L * L * L;
    static int Id(int x, int y, int z) => (x & (L - 1)) + L * ((y & (L - 1)) + L * (z & (L - 1)));
    static int Freq(int i) => i < L / 2 ? i : i - L;

    static void FFT(Complex[] data, bool inverse)
    {
        var line = new Complex[L];
        for (int s = 1; s < N; s *= L)
        {
            for (int row = 0; row < L * L; row++)
            {
                int offset = row % s + (row / s) * s * L;
                for (int i = 0, j = 0; i < L; i++)
                {
                    line[j] = data[offset + i * s];
                    int b = L / 2;
                    while (b > 0 && (b & j) != 0)
                    {
                        j ^= b;
                        b >>= 1;
                    }
                    j |= b;
                }
                for (int len = 1; len < L; len *= 2)
                {
                    Complex twiddle = Complex.FromPolarCoordinates(1, (inverse ? 1 : -1) * Math.PI / len);
                    for (int i = 0; i < L; i += len * 2)
                    {
                        Complex w = 1;
                        for (int k = 0; k < len; k++)
                        {
                            var left = line[i + k];
                            var right = line[i + k + len] * w;
                            line[i + k] = left + right;
                            line[i + k + len] = left - right;
                            w *= twiddle;
                        }
                    }
                }
                for (int i = 0; i < L; i++) data[offset + i * s] = inverse ? line[i] / L : line[i];
            }
        }
    }

    static Vector3[] Field(double rms, int seed)
    {
        var random = new Random(seed);
        Complex[] d = new Complex[N], work = new Complex[N];
        for (int i = 0; i < N; i++) d[i] = Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(Math.Tau * random.NextDouble());
        FFT(d, false);
        double total = 0;
        var wave = new Vector3[N];
        for (int i = 0; i < N; i++)
        {
            wave[i] = new(Freq(i % L), Freq((i / L) % L), Freq(i / (L * L)));
            double k2 = wave[i].LengthSquared();
            // Illustrative red spectrum with turnover and Gaussian high-k cutoff.
            d[i] *= k2 >= 31 * 31 ? 0 : Math.Sqrt(Math.Sqrt(k2) * Math.Pow(1 + k2 / 16, -1.65) * Math.Exp(-k2 / 324));
            total += d[i].Magnitude * d[i].Magnitude;
        }
        double scale = rms * N / Math.Sqrt(total);
        var displacement = new Vector3[N];
        for (int axis = 0; axis < 3; axis++)
        {
            work[0] = 0;
            for (int i = 1; i < N; i++) work[i] = Complex.ImaginaryOne * d[i] * scale * wave[i][axis] / (Math.Tau * wave[i].LengthSquared());
            FFT(work, true);
            for (int i = 0; i < N; i++) displacement[i][axis] = (float)work[i].Real;
        }
        return displacement;
    }

    // Keep neighboring particles close in memory for coherent GPU gathers.
    // Bins only affect ordering. Coordinates stay continuous and periodic.
    internal static Vector3[] OrderGlass(ReadOnlySpan<Vector4> points)
    {
        const int bins = 32, width = WebSettings.DefaultMesh / bins;
        static int Bin(Vector4 p) => (int)p.X / width + bins * ((int)p.Y / width + bins * ((int)p.Z / width));
        int[] offsets = new int[bins * bins * bins + 1];
        foreach (var p in points) offsets[Bin(p) + 1]++;
        for (int i = 1; i < offsets.Length; i++) offsets[i] += offsets[i - 1];
        var sorted = new Vector3[points.Length];
        foreach (var p in points) sorted[offsets[Bin(p)]++] = new Vector3(p.X, p.Y, p.Z) / WebSettings.DefaultMesh;
        return sorted;
    }

    // First half = positions in mesh cells. Second half = dx/d ln(a),
    // staggered half a log-step behind the Zel'dovich displacements.
    public static Vector4[] Bodies(WebSettings settings, Vector3[]? glass = null)
    {
        int n = settings.Count, side = (int)Math.Round(Math.Cbrt(n));
        if (settings.Glass ? glass?.Length != n : glass != null || side * side * side != n)
            throw new ArgumentException("Initial particle layout does not match the web settings.");
        var field = Field(settings.Contrast, settings.Seed);
        var bodies = new Vector4[2 * n];
        int mesh = settings.Mesh;
        float velocityScale = mesh * (float)Math.Exp(-settings.StepSize / 2);
        Parallel.For(0, side, layer =>
        {
            for (int i = layer * side * side; i < (layer + 1) * side * side; i++)
            {
                var q = glass?[i] ?? new Vector3(i % side + 0.5f, (i / side) % side + 0.5f, layer + 0.5f) / side;
                Vector3 a = q * L;
                int x = (int)a.X, y = (int)a.Y, z = (int)a.Z;
                Vector3 Plane(int k) => Vector3.Lerp(
                    Vector3.Lerp(field[Id(x, y, k)], field[Id(x + 1, y, k)], a.X - x),
                    Vector3.Lerp(field[Id(x, y + 1, k)], field[Id(x + 1, y + 1, k)], a.X - x), a.Y - y);
                var displacement = Vector3.Lerp(Plane(z), Plane(z + 1), a.Z - z);
                var pos = q + displacement;
                pos -= new Vector3(MathF.Floor(pos.X), MathF.Floor(pos.Y), MathF.Floor(pos.Z));
                bodies[i] = new Vector4(pos * mesh, 1);
                bodies[n + i] = new Vector4(displacement * velocityScale, 0);
            }
        });
        return bodies;
    }
}
