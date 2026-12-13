using System.Numerics;

namespace GravityCloud;

record Model(int N, int Seed, string Preset, string Solver, double Theta, double Epsilon, double Dt, int Workers);

readonly record struct Diagnostics(int Step, double Time, double Energy, double RelativeEnergyError,
    double MaxDriftOverEpsilon, Vec CenterOfMass, Vec Momentum, Vec AngularMomentum);

sealed class Simulation
{
    public Model Model { get; }
    public Vec[] X { get; }
    public Vec[] V { get; }
    public Vec[] A { get; }
    public IGravity Gravity { get; }
    public Diagnostics Stats { get; private set; }
    public double PotentialEnergy { get; private set; }
    readonly double initialEnergy;

    public Simulation(Model model, GpuWalk? gpu = null, bool allowFallback = false)
    {
        Model = model;
        Gravity = model.Solver == "tree" ? new Octree(model.N, model.Epsilon, model.Theta, model.Workers)
                                         { Accelerator = gpu, AllowFallback = allowFallback }
                                         : new DirectGravity(model.Epsilon);
        var random = new Random(model.Seed);
        X = Sphere(random, model.N);
        V = model.Preset == "cold" ? new Vec[model.N] : Sphere(random, model.N);
        A = new Vec[model.N];
        double u = Gravity.Compute(X, A);
        if (model.Preset is "warm" or "rotating")
        {
            if (model.Preset == "rotating")
            {
                // Add coherent spin about a tilted axis. Centered positions keep net momentum zero.
                // Normalize afterwards so warm and rotating starts have the same energy budget.
                var omega = new Vec(0, 0.24, 0.32);
                for (int i = 0; i < V.Length; ++i) V[i] += omega.Cross(X[i]);
            }
            double k = 0.5 * V.Sum(b => b.Norm2) / V.Length;
            double scale = Math.Sqrt(-0.25 * u / k);
            for (int i = 0; i < V.Length; ++i) V[i] *= scale;
        }
        initialEnergy = u + 0.5 * V.Sum(b => b.Norm2) / V.Length;
        Stats = Measure(0, 0, u, 0, model.Dt);
    }

    static Vec[] Sphere(Random random, int n)
    {
        Vec[] p = new Vec[n];
        Vec mean = default;
        for (int i = 0; i < n; i++)
        {
            do p[i] = new(random.NextDouble()*2-1, random.NextDouble()*2-1, random.NextDouble()*2-1);
            while (p[i].Norm2 > 1);
            mean += p[i];
        }
        for (int i = 0; i < n; i++) p[i] -= mean * (1.0 / n);
        return p;
    }

    public void Advance(double? stepSize = null)
    {
        double h = stepSize ?? Model.Dt, distance2 = 0;
        for (int i = 0; i < X.Length; ++i)
        {
            V[i] += A[i] * (0.5 * h);
            X[i] += V[i] * h;
            distance2 = Math.Max(distance2, V[i].Norm2 * h * h);
        }
        double u = Gravity.Compute(X, A);
        for (int i = 0; i < X.Length; ++i) V[i] += A[i] * (0.5 * h);
        Stats = Measure(Stats.Step + 1, Stats.Time + h, u, Math.Sqrt(distance2) / Model.Epsilon, h);
    }

    Diagnostics Measure(int step, double time, double u, double drift, double h)
    {
        PotentialEnergy = u;
        double k = 0, mass = 1.0 / X.Length;
        Vec center = default, momentum = default, angular = default;
        for (int i = 0; i < X.Length; i++)
        {
            k += V[i].Norm2;
            momentum += V[i];
            center += X[i];
            angular += X[i].Cross(V[i]);
        }
        double energy = u + k * 0.5 * mass;
        if (!double.IsFinite(energy + center.Norm2 + angular.Norm2 + drift))
            throw new ArithmeticException($"Nonfinite state at step {step}. Retry with --dt {h/2}.");
        return new(step, time, energy, (energy - initialEnergy) / Math.Abs(initialEnergy),
            drift, center * mass, momentum * mass, angular * mass);
    }
}

// Matches the two float4s used by cloud.vert.hlsl. Brightness stays attached to particle identity.
readonly record struct Body(Vector4 Position, Vector4 Velocity)
{
    public Vector3 Point => new(Position.X, Position.Y, Position.Z);
}

sealed class Snapshot(int n)
{
    public readonly Body[] Bodies = new Body[n];
    public Diagnostics Stats;
    public string Compute = "cpu";
    public long PublishedAt;
    public void Fill(Simulation sim)
    {
        Stats = sim.Stats;
        Compute = sim.Gravity is Octree { UsedGpu: true } ? "gpu" : "cpu";
        for (int i = 0; i < Bodies.Length; ++i)
        {
            Vec x = sim.X[i], v = sim.V[i];
            float seed = unchecked((uint)i * 2654435761u) / (float)uint.MaxValue;
            Bodies[i] = new(new((float)x.X, (float)x.Y, (float)x.Z, seed),
                            new((float)v.X, (float)v.Y, (float)v.Z, 0));
        }
        PublishedAt = System.Diagnostics.Stopwatch.GetTimestamp();
    }
}
