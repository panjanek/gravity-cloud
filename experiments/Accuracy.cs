// Single-threaded scratch experiment for DESIGN.md. Run from the repository root with .NET 10.
// dotnet run --file experiments/Accuracy.cs -c Release
// Pass -- --large to include the 1,048,576-body snapshots and extra time-step checks.
#:property NuGetAudit=false
using System.Globalization;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

const double Epsilon = 0.02;
const int Seed = 42;
double[] angles = [0.4, 0.5, 0.6, 0.7, 0.8, 1.0];

// Compare accelerations on the same frozen positions, independent of integration.
int[] sizes = args.Contains("--large") ? [4096, 32768, 131072, 1048576] : [4096, 32768, 131072];
foreach (int n in sizes)
foreach (bool clumps in new[] { false, true })
{
    var random = new Random(Seed);
    var x = new V[n];
    for (int i = 0; i < n; ++i)
    {
        V u = InSphere(random);
        x[i] = !clumps ? u : i % 2 == 0 ? new V(-0.45, 0, 0) + u * 0.18 : new V(0.45, 0, 0) + u * 0.35;
    }
    int samples = n >= 1_000_000 ? 128 : 512;
    int stride = n / samples;
    int[] targets = Enumerable.Range(0, samples).Select(i => i * stride + random.Next(stride)).ToArray();
    Console.WriteLine($"N={n} shape={(clumps ? "pair" : "uniform")} sampled={samples}");
    CompareForces(x, targets, angles);
}

// Measure integration error with a direct symmetric sum, independent of the tree.
foreach (double q in new[] { 0.25, 0.0 })
foreach (int rate in new[] { 256, 512, 1024, 2048 })
    Evolve(256, q, rate, sampleTree: false);

// Sample the tree on real snapshots of a direct collapse. The tree never affects this trajectory.
Evolve(1024, 0.0, 1024, sampleTree: true);
if (args.Contains("--large"))
{
    Evolve(1024, 0.0, 2048, sampleTree: false);
    Evolve(1024, 0.25, 512, sampleTree: false);
}

static V InSphere(Random random)
{
    V p;
    do
    {
        p = new(2 * random.NextDouble() - 1, 2 * random.NextDouble() - 1, 2 * random.NextDouble() - 1);
    } while (p.Norm2 > 1);
    return p;
}

static void CompareForces(V[] x, int[] targets, double[] angles)
{
    int[] ids = Enumerable.Range(0, x.Length).ToArray();
    double half = 1;
    while (x.Any(p => p.MaxAbs > half)) half *= 2;
    var root = Build(ids, default, half, x, 0);
    var reference = targets.Select(i => Sum(ids, x, i)).ToArray();
    double norm2 = reference.Sum(a => a.Norm2);
    foreach (double theta in angles)
    {
        long terms = 0;
        var errors = new double[targets.Length];
        double err2 = 0;
        for (int t = 0; t < targets.Length; ++t)
        {
            V a = Walk(root, x, targets[t], theta * theta, ref terms);
            double diff = (a - reference[t]).Norm2;
            err2 += diff;
            errors[t] = Math.Sqrt(diff / reference[t].Norm2);
        }
        Array.Sort(errors);
        double mean = (double)terms / targets.Length;
        int p95 = (int)Math.Ceiling(0.95 * targets.Length) - 1;
        Console.WriteLine($"  theta={theta:F1}  normalized RMS={100 * Math.Sqrt(err2 / norm2):F4}%  " +
            $"p95={100 * errors[p95]:F4}%  max={100 * errors[^1]:F4}%  terms={mean:F1}");
    }
}

// Readable reference tree. Rebuild costs and object allocations here do not represent a production solver.
static Node Build(int[] ids, V mid, double half, V[] x, int depth)
{
    V com = default;
    foreach (int i in ids) com += x[i];
    com *= 1.0 / ids.Length;
    if (ids.Length <= 8 || depth >= 32) return new(mid, half, com, ids.Length, ids, []);
    var children = new List<Node>();
    int Octant(int i) => (x[i].X >= mid.X ? 1 : 0) | (x[i].Y >= mid.Y ? 2 : 0) | (x[i].Z >= mid.Z ? 4 : 0);
    foreach (var group in ids.GroupBy(Octant))
    {
        int k = group.Key;
        V offset = new((k & 1) == 0 ? -1 : 1, (k & 2) == 0 ? -1 : 1, (k & 4) == 0 ? -1 : 1);
        children.Add(Build(group.ToArray(), mid + offset * (half * 0.5), half * 0.5, x, depth + 1));
    }
    return new(mid, half, com, ids.Length, [], children.ToArray());
}

static V Walk(Node node, V[] x, int i, double theta2, ref long terms)
{
    if (node.Ids.Length != 0)
    {
        terms += node.Ids.Length - (Array.IndexOf(node.Ids, i) >= 0 ? 1 : 0);
        return Sum(node.Ids, x, i);
    }
    V r = node.Com - x[i];
    bool outside = (x[i] - node.Mid).MaxAbs > node.Half;
    if (outside && 4 * node.Half * node.Half < theta2 * r.Norm2)
    {
        ++terms;
        return Kernel(r) * node.Count;
    }
    V total = default;
    foreach (Node child in node.Children) total += Walk(child, x, i, theta2, ref terms);
    return total;
}

static V Sum(int[] ids, V[] x, int i)
{
    V a = default;
    foreach (int j in ids) if (j != i) a += Kernel(x[j] - x[i]);
    return a;
}

// The common 1/N particle mass cancels in the force error ratios.
static V Kernel(V d)
{
    double s = d.Norm2 + Epsilon * Epsilon;
    return d * (1.0 / (s * Math.Sqrt(s)));
}

static void Evolve(int n, double q, int rate, bool sampleTree)
{
    var random = new Random(Seed);
    V[] Cloud()
    {
        V[] p = Enumerable.Range(0, n).Select(_ => InSphere(random)).ToArray();
        V mean = p.Aggregate((u, v) => u + v) * (1.0 / n);
        for (int i = 0; i < n; ++i) p[i] -= mean;
        return p;
    }

    var x = Cloud();
    var v = Cloud();
    var a = new V[n];
    double h = 1.0 / rate;
    double u0 = Accelerations(x, a);
    double scale = Math.Sqrt(-q * u0 / Kinetic(v));
    for (int i = 0; i < n; ++i) v[i] *= scale;
    double e0 = u0 + Kinetic(v);
    double maxError = 0, maxMove2 = 0;
    double HalfMassRadius() => Math.Sqrt(x.Select(r => r.Norm2).Order().ElementAt(n / 2 - 1));
    for (int step = 1; step <= 2 * rate; ++step)
    {
        for (int i = 0; i < n; ++i)
        {
            v[i] += a[i] * (0.5 * h);
            x[i] += v[i] * h;
            maxMove2 = Math.Max(maxMove2, v[i].Norm2 * h * h);
        }
        double u = Accelerations(x, a);
        for (int i = 0; i < n; ++i) v[i] += a[i] * (0.5 * h);
        double e = u + Kinetic(v);
        maxError = Math.Max(maxError, Math.Abs((e - e0) / e0));
        if (sampleTree && step % (rate / 8) == 0)
        {
            Console.WriteLine($"N={n} cold collapse t={step * h:F3} R50={HalfMassRadius():F4}");
            CompareForces(x, Enumerable.Range(0, n).ToArray(), [0.5]);
        }
    }
    Console.WriteLine($"N={n} Q={q:F2} h=1/{rate} max energy error={100 * maxError:F6}% " +
        $"max drift/eps={Math.Sqrt(maxMove2) / Epsilon:F4} R50(t=2)={HalfMassRadius():F5}");
}

static double Kinetic(V[] v)
{
    double k = 0;
    foreach (V w in v) k += w.Norm2;
    return 0.5 * k / v.Length;
}

// Direct forces and matching potential energy in one pass. Each pair is visited once.
static double Accelerations(V[] x, V[] a)
{
    double m = 1.0 / x.Length;
    double u = 0;
    Array.Clear(a);
    for (int i = 0; i < x.Length; ++i)
    for (int j = i + 1; j < x.Length; ++j)
    {
        V d = x[j] - x[i];
        double s = d.Norm2 + Epsilon * Epsilon;
        double f = m / Math.Sqrt(s);
        u -= m * f;
        V b = d * (f / s);
        a[i] += b;
        a[j] -= b;
    }
    return u;
}

record Node(V Mid, double Half, V Com, int Count, int[] Ids, Node[] Children);
readonly record struct V(double X, double Y, double Z)
{
    public double Norm2 => X * X + Y * Y + Z * Z;
    public double MaxAbs => Math.Max(Math.Abs(X), Math.Max(Math.Abs(Y), Math.Abs(Z)));
    public static V operator +(V a, V b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static V operator -(V a, V b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static V operator *(V a, double b) => new(a.X * b, a.Y * b, a.Z * b);
}
