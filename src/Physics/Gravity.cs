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
    // Preorder internal nodes only. Gaps in the visited ranges are direct interactions.
    // An opened node advances one entry. An accepted one skips the whole subtree.
    internal struct Node
    {
        public Vec Center;
        public double Side2;
        public int Start, End, Skip;
    }

    sealed class Branch
    {
        public Node[] Nodes = new Node[64];
        public int Used;
        public Vec Sum;
    }

    readonly Branch[] branches = Enumerable.Range(0, 8).Select(_ => new Branch()).ToArray();
    readonly Branch root = new();
    readonly byte[] octants = new byte[count];
    readonly int[] ids = new int[count], scratch = new int[count];
    readonly Vec[] sorted = new Vec[count];
    readonly double[] potentials = new double[count];
    readonly ParallelOptions parallel = new() { MaxDegreeOfParallelism = workers };
    readonly double eps2 = epsilon * epsilon;
    double requestedTheta = theta, theta2;
    public double Theta
    {
        get => Volatile.Read(ref requestedTheta);
        set => Volatile.Write(ref requestedTheta, value);
    }
    public double BuildMs { get; private set; }
    public double WalkMs { get; private set; }
    public bool UsedGpu { get; private set; }
    // Read once per force evaluation. Switching devices leaves leapfrog's state intact.
    public volatile GpuWalk? Accelerator;
    public volatile string? FallbackReason;
    public bool AllowFallback { get; init; }

    public double Compute(Vec[] x, Vec[] a)
    {
        // All workers and the GPU use a single opening angle for this evaluation.
        double opening = Theta;
        theta2 = opening * opening;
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
        root.Used = 0;
        if (ids.Length >= 8192 && parallel.MaxDegreeOfParallelism > 1)
            BuildParallel(x, half);
        else Build(root, x, 0, ids.Length, default, half, 0);
        long built = Stopwatch.GetTimestamp();
        BuildMs = Stopwatch.GetElapsedTime(start, built).TotalMilliseconds;
        if (Accelerator is { } gpu)
        {
            try
            {
                double potential = gpu.Evaluate(root.Nodes.AsSpan(0, root.Used), sorted, ids, a, theta2, eps2);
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

    static Vec Child(Vec center, double half, int k) => new(
        center.X + ((k & 1) == 0 ? -half : half),
        center.Y + ((k & 2) == 0 ? -half : half),
        center.Z + ((k & 4) == 0 ? -half : half));

    // Stable counting sort. The end offsets are also the next level's range boundaries.
    void Partition(Vec[] x, int start, int end, Vec center, Span<int> offsets)
    {
        offsets.Clear();
        for (int i = start; i < end; ++i)
        {
            int key = Octant(x[ids[i]], center);
            octants[i] = (byte)key;
            offsets[key]++;
        }
        int offset = start;
        for (int k = 0; k < 8; ++k)
        {
            int size = offsets[k];
            offsets[k] = offset;
            offset += size;
        }
        for (int i = start; i < end; ++i) scratch[offsets[octants[i]]++] = ids[i];
        Array.Copy(scratch, start, ids, start, end - start);
    }

    readonly int[] ends = new int[8];

    void BuildParallel(Vec[] x, double half)
    {
        Partition(x, 0, ids.Length, default, ends);
        Parallel.For(0, 8, parallel, k =>
        {
            int start = k == 0 ? 0 : ends[k - 1];
            Branch branch = branches[k];
            branch.Used = 0;
            branch.Sum = ends[k] == start ? default
                : Build(branch, x, start, ends[k], Child(default, half * 0.5, k), half * 0.5, 1);
        });
        // Relative skips let workers emit independent subtrees without fixing up links.
        // Join in octant order to retain the serial summation order and particle IDs.
        int size = 1;
        foreach (var b in branches) size += b.Used;
        if (root.Nodes.Length < size) Array.Resize(ref root.Nodes, size * 2);
        root.Used = 1;
        Vec sum = default;
        foreach (var b in branches)
        {
            Array.Copy(b.Nodes, 0, root.Nodes, root.Used, b.Used);
            root.Used += b.Used;
            sum += b.Sum;
        }
        root.Nodes[0] = new Node { End = ids.Length, Skip = size,
            Center = sum * (1.0 / ids.Length), Side2 = 4 * half * half };
    }

    Vec Build(Branch b, Vec[] x, int start, int end, Vec center, double half, int depth)
    {
        Vec sum = default;
        if (end - start <= 8 || depth >= 32)
        {
            for (int i = start; i < end; ++i)
            {
                sorted[i] = x[ids[i]];
                sum += sorted[i];
            }
            return sum;
        }
        if (b.Used == b.Nodes.Length) Array.Resize(ref b.Nodes, b.Used * 2);
        int index = b.Used++;
        Span<int> offsets = stackalloc int[8];
        Partition(x, start, end, center, offsets);
        int from = start;
        for (int k = 0; k < 8; ++k)
        {
            if (offsets[k] == from) continue;
            sum += Build(b, x, from, offsets[k], Child(center, half * 0.5, k), half * 0.5, depth + 1);
            from = offsets[k];
        }
        b.Nodes[index] = new Node { Start = start, End = end, Skip = b.Used - index,
            Center = sum * (1.0 / (end - start)), Side2 = 4 * half * half };
        return sum;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    void Walk(int i, Vec[] acceleration)
    {
        Vec target = sorted[i], acc = default;
        double potential = 0;
        int cursor = 0, k = 0;
        while (true)
        {
            int stop = k == root.Used ? sorted.Length : root.Nodes[k].Start;
            for (int j = cursor; j < stop; ++j)
            {
                if (i == j) continue;
                Vec delta = sorted[j] - target;
                double s = delta.Norm2 + eps2;
                double f = 1.0 / Math.Sqrt(s);
                potential += f;
                acc += delta * (f / s);
            }
            if (k == root.Used) break;
            ref readonly Node node = ref root.Nodes[k];

            // Index ranges give an exact membership test even on cell boundaries.
            Vec d = node.Center - target;
            double r2 = d.Norm2;
            if ((i >= node.Start && i < node.End) || node.Side2 >= theta2 * r2)
            {
                cursor = node.Start;
                ++k;
                continue;
            }
            double distance2 = r2 + eps2;
            double factor = (node.End - node.Start) / Math.Sqrt(distance2);
            potential += factor;
            acc += d * (factor / distance2);
            cursor = node.End;
            k += node.Skip;
        }
        acceleration[ids[i]] = acc * (1.0 / ids.Length);
        potentials[i] = potential;
    }
}
