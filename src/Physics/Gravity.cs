using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace GravityCloud;

readonly record struct Vec(double X, double Y, double Z)
{
    public double Norm2 => X * X + Y * Y + Z * Z;
    public double MaxAbs => Math.Max(Math.Abs(X), Math.Max(Math.Abs(Y), Math.Abs(Z)));
    public static Vec operator +(Vec a, Vec b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec operator -(Vec a, Vec b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vec operator *(Vec a, double s) => new(a.X * s, a.Y * s, a.Z * s);
    public Vec Cross(Vec b) => new(Y*b.Z - Z*b.Y, Z*b.X - X*b.Z, X*b.Y - Y*b.X);
}

interface IGravity
{
    // All particles have mass 1/N. Return the potential energy for this configuration.
    double Compute(Vec[] positions, Vec[] acceleration);
}

sealed class DirectGravity(double epsilon) : IGravity
{
    public double Compute(Vec[] x, Vec[] a)
    {
        double mass = 1.0 / x.Length, eps2 = epsilon * epsilon, potential = 0;
        Array.Clear(a);
        for (int i = 0; i < x.Length; ++i)
        for (int j = i + 1; j < x.Length; ++j)
        {
            Vec d = x[j] - x[i];
            double s = d.Norm2 + eps2;
            double f = mass / Math.Sqrt(s);
            potential -= mass * f;
            Vec b = d * (f / s);
            a[i] += b;
            a[j] -= b;
        }
        return potential;
    }
}

sealed class Octree(int count, double epsilon, double theta, int workers) : IGravity
{
    // Preorder layout. Opening a node advances one entry. Accepting it skips its subtree.
    internal struct Node
    {
        public Vec Center;
        public double Side2;
        public int Start, End, Next;
    }

    readonly int[] ids = new int[count], scratch = new int[count];
    readonly Vec[] sorted = new Vec[count];
    readonly double[] potentials = new double[count];
    readonly ParallelOptions parallel = new() { MaxDegreeOfParallelism = workers };
    readonly double eps2 = epsilon * epsilon, theta2 = theta * theta;
    Node[] nodes = new Node[Math.Max(64, count)];
    int used;
    public double BuildMs { get; private set; }
    public double WalkMs { get; private set; }
    public bool UsedGpu { get; private set; }
    // Read once per force evaluation. Switching devices leaves leapfrog's state intact.
    public volatile GpuWalk? Accelerator;
    public volatile string? FallbackReason;
    public bool AllowFallback { get; init; }

    public double Compute(Vec[] x, Vec[] a)
    {
        long start = Stopwatch.GetTimestamp();
        double extent = 1;
        for (int i = 0; i < ids.Length; i++)
        {
            ids[i] = i;
            extent = Math.Max(extent, x[i].MaxAbs);
        }
        if (!double.IsFinite(extent)) throw new ArithmeticException("Invalid tree bounds");
        double half = 1;
        while (half < extent) half *= 2;
        used = 0;
        Build(x, 0, ids.Length, default, half, 0);
        for (int i = 0; i < ids.Length; i++) sorted[i] = x[ids[i]];
        long built = Stopwatch.GetTimestamp();
        BuildMs = Stopwatch.GetElapsedTime(start, built).TotalMilliseconds;
        if (Accelerator is { } gpu)
        {
            try
            {
                double potential = gpu.Evaluate(nodes.AsSpan(0, used), sorted, ids, a, theta2, eps2);
                UsedGpu = true;
                WalkMs = Stopwatch.GetElapsedTime(built).TotalMilliseconds;
                return potential;
            }
            catch (InvalidOperationException e) when (AllowFallback)
            {
                Accelerator = null;
                FallbackReason = e.Message;
            }
        }
        UsedGpu = false;
        double result = EvaluateCpu(a);
        WalkMs = Stopwatch.GetElapsedTime(built).TotalMilliseconds;
        return result;
    }

    double EvaluateCpu(Vec[] a)
    {
        const int block = 64;
        Parallel.For(0, (ids.Length + block - 1) / block, parallel, group =>
        {
            int end = Math.Min((group + 1) * block, ids.Length);
            for (int i = group * block; i < end; i++) Walk(i, a);
        });
        double sum = 0;
        foreach (double u in potentials) sum += u;
        return -0.5 * sum / ids.Length / ids.Length;
    }

    static int Octant(Vec p, Vec center) =>
        (p.X >= center.X ? 1 : 0) | (p.Y >= center.Y ? 2 : 0) | (p.Z >= center.Z ? 4 : 0);

    Vec Build(Vec[] x, int start, int end, Vec center, double half, int depth)
    {
        if (used == nodes.Length) Array.Resize(ref nodes, used * 2);
        int index = used++;
        Vec sum = default;
        if (end - start <= 8 || depth >= 32)
        {
            for (int i = start; i < end; ++i) sum += x[ids[i]];
        }
        else
        {
            Span<int> offsets = stackalloc int[8];
            offsets.Clear();
            for (int i = start; i < end; ++i) offsets[Octant(x[ids[i]], center)]++;
            int offset = start;
            for (int k = 0; k < 8; ++k)
            {
                int size = offsets[k];
                offsets[k] = offset;
                offset += size;
            }
            for (int i = start; i < end; ++i)
            {
                int id = ids[i];
                scratch[offsets[Octant(x[id], center)]++] = id;
            }
            Array.Copy(scratch, start, ids, start, end - start);
            int from = start;
            for (int k = 0; k < 8; ++k)
            {
                if (offsets[k] == from) continue;
                Vec sign = new((k & 1) == 0 ? -1 : 1, (k & 2) == 0 ? -1 : 1, (k & 4) == 0 ? -1 : 1);
                sum += Build(x, from, offsets[k], center + sign * (half * 0.5), half * 0.5, depth + 1);
                from = offsets[k];
            }
        }
        nodes[index] = new Node { Start = start, End = end, Next = used,
            Center = sum * (1.0 / (end - start)), Side2 = 4 * half * half };
        return sum;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    void Walk(int i, Vec[] acceleration)
    {
        Vec target = sorted[i], acc = default;
        double potential = 0;
        for (int k = 0; k < used;)
        {
            ref readonly Node node = ref nodes[k];
            if (node.Next == k + 1)
            {
                for (int j = node.Start; j < node.End; j++)
                {
                    if (i == j) continue;
                    Vec delta = sorted[j] - target;
                    double s = delta.Norm2 + eps2;
                    double f = 1.0 / Math.Sqrt(s);
                    potential += f;
                    acc += delta * (f / s);
                }
                ++k;
                continue;
            }

            // Index ranges give an exact membership test even on cell boundaries.
            Vec d = node.Center - target;
            double r2 = d.Norm2;
            if ((i >= node.Start && i < node.End) || node.Side2 >= theta2 * r2)
            {
                ++k;
                continue;
            }
            double distance2 = r2 + eps2;
            double factor = (node.End - node.Start) / Math.Sqrt(distance2);
            potential += factor;
            acc += d * (factor / distance2);
            k = node.Next;
        }
        acceleration[ids[i]] = acc * (1.0 / ids.Length);
        potentials[i] = potential;
    }
}
