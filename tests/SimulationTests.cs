using System.Numerics;
using NUnit.Framework;

namespace GravityCloud.Tests;

public class SimulationTests
{
    static Model Warm(int n, int seed = 42) => new(n, seed, "warm", "tree", 0.5, 0.02, 1.0/512, 4);

    [Test]
    public void ComputeChoiceAndRunModesAreValidated()
    {
        Assert.That(Options.Parse([]).UseGpu, Is.False);
        var gpu = Options.Parse(["--compute", "gpu", "--profile-steps", "1280"]);
        Assert.That(gpu.UseGpu, Is.True);
        Assert.That(gpu.ProfileSteps, Is.EqualTo(1280));
        var compare = Options.Parse(["--compare-steps", "18,0,9,18"]);
        Assert.That(compare.CompareSteps, Is.EqualTo(new[] { 0, 9, 18 }));
        Assert.Throws<ArgumentException>(() => Options.Parse(["--compute", "bad"]));
        Assert.Throws<ArgumentException>(() => Options.Parse(["--compute", "gpu", "--solver", "direct"]));
        Assert.Throws<ArgumentException>(() => Options.Parse(["--profile-steps", "10", "--paused"]));
        Assert.Throws<ArgumentException>(() => Options.Parse(["--capture-steps", "0", "--compare-steps", "5"]));
    }

    [Test]
    public void ParallelBuildPreservesSerialForcesAcrossStepsAndWorkerCounts()
    {
        var m = Warm(8193);
        Simulation serial = new(m with { Workers = 1 }), parallel = new(m);
        for (int step = 0; step < 3; step++)
        {
            Assert.That(parallel.A, Is.EqualTo(serial.A));
            Assert.That(parallel.Stats, Is.EqualTo(serial.Stats));
            parallel.Advance();
            serial.Advance();
        }
    }

    [Test]
    public void PackedTreeCoversDirectGapsBeforeBetweenAndAfterInternalNodes()
    {
        var x = new Vec[129];
        for (int i = 0; i < x.Length; ++i)
        {
            double y = i * 0.0001;
            x[i] = i switch
            {
                0 => new(-1, -1, -1),
                1 => new(1, 1, 1),
                2 => new(1, 1, -1),
                < 60 => new(0.25, -0.5 + y, -0.25),
                _ => new(-0.25, 0.5 + y, 0.25)
            };
        }
        Vec[] actual = new Vec[x.Length], expected = new Vec[x.Length];
        double tree = new Octree(x.Length, 0.02, 1e-8, 2).Compute(x, actual);
        double direct = new DirectGravity(0.02).Compute(x, expected);
        Assert.That(tree, Is.EqualTo(direct).Within(1e-10));
        for (int i = 0; i < x.Length; ++i)
            Assert.That((actual[i] - expected[i]).Norm2, Is.LessThan(1e-20));
    }

    [Test]
    public void RotationAddsSpinWithoutTranslatingTheCenterOrChangingEnergy()
    {
        var warm = new Simulation(Warm(4096));
        var spin = new Simulation(Options.Parse(["--preset", "rotating", "--n", "4096"]).Model);
        Assert.That(spin.X, Is.EqualTo(warm.X));
        Assert.That(spin.Stats.Momentum.Norm2, Is.LessThan(1e-25));
        Assert.That(spin.Stats.AngularMomentum.Z, Is.GreaterThan(0.06));
        Assert.That(spin.Stats.AngularMomentum.Y, Is.GreaterThan(0.04));
        Assert.That(spin.Stats.Energy, Is.EqualTo(warm.Stats.Energy).Within(1e-12));
        Assert.That(spin.Model.Dt, Is.EqualTo(warm.Model.Dt));
    }

    [Test]
    public void LiveTimeStepDoesNotRewriteHistory()
    {
        var sim = new Simulation(Warm(256));
        sim.Advance();
        sim.Advance(1.0/2048);
        sim.Advance(1.0/4096);
        Assert.That(sim.Stats.Step, Is.EqualTo(3));
        Assert.That(sim.Stats.Time, Is.EqualTo(1.0/512 + 1.0/2048 + 1.0/4096));
    }

    [Test]
    public void TimeStepSliderUsesPowersOfTwoAndClampsTheDrag()
    {
        var scale = new SliderScale(1.0/512, -13, -6, 7);
        Assert.That(scale.FromPosition(-1), Is.EqualTo(1.0/8192));
        Assert.That(scale.FromPosition(2), Is.EqualTo(1.0/64));
        Assert.That(scale.FromPosition(scale.Position), Is.EqualTo(scale.Value));
    }

    [Test]
    public void CaptureOptionsAreOrderedAndRespectPresetDefaults()
    {
        var cold = Options.Parse(["--preset", "cold", "--capture-steps", "12,0,12,4"]);
        Assert.That(cold.Steps, Is.EqualTo(new[] { 0, 4, 12 }));
        Assert.That(cold.Hud, Is.False);
        Assert.That(cold.Model.Dt, Is.EqualTo(1.0/2048));
        Assert.That(cold.Model.Theta, Is.EqualTo(0.3));
        Assert.That(Options.Parse(["--preset", "cold", "--theta", "0.5"]).Model.Theta, Is.EqualTo(0.5));
        Assert.Throws<ArgumentException>(() => Options.Parse(["--epsilon", "NaN"]));
    }

    [TestCase(42)]
    [TestCase(103)]
    [TestCase(179)]
    public void TreeMatchesDirectForces(int seed)
    {
        var sim = new Simulation(Warm(4096, seed));
        var direct = new Vec[sim.X.Length];
        double u = new DirectGravity(sim.Model.Epsilon).Compute(sim.X, direct);
        double norm = 0, error = 0;
        var errors = new double[direct.Length];
        for (int i = 0; i < direct.Length; ++i)
        {
            double diff = (sim.A[i] - direct[i]).Norm2;
            norm += direct[i].Norm2;
            error += diff;
            errors[i] = Math.Sqrt(diff/direct[i].Norm2);
        }
        Array.Sort(errors);
        double rms = Math.Sqrt(error / norm), p95 = errors[(int)(0.95 * errors.Length)];
        TestContext.Out.WriteLine($"Seed {seed} normalized RMS {rms:P3}, p95 {p95:P3}");
        Assert.That(rms, Is.LessThan(0.01));
        Assert.That(p95, Is.LessThan(0.02));
        Assert.That(Math.Abs(sim.Stats.Energy / (0.75 * u) - 1), Is.LessThan(0.01));
    }

    [Test]
    public void TreeHandlesCoincidenceAndEscape()
    {
        var x = new Vec[72];
        x[^1] = new(100000, 0, 0);
        Vec[] actual = new Vec[x.Length], expected = new Vec[x.Length];
        double tree = new Octree(x.Length, 0.02, 0.5, 2).Compute(x, actual);
        double direct = new DirectGravity(0.02).Compute(x, expected);
        Assert.That(tree, Is.EqualTo(direct).Within(1e-10));
        for (int i = 0; i < x.Length; ++i)
            Assert.That((actual[i] - expected[i]).Norm2, Is.LessThan(1e-30));
        Assert.That(actual[^1].X, Is.Negative);
    }

    [Test]
    public void EqualMassBinaryIsStableOverOneOrbit()
    {
        double omega = Math.Pow(1 + 0.02 * 0.02, -0.75);
        var sim = new Simulation(Warm(2) with { Solver = "direct", Dt = 2 * Math.PI / (omega * 2048) });
        sim.X[0] = new(-0.5, 0, 0);
        sim.X[1] = new(0.5, 0, 0);
        sim.V[0] = new(0, -0.5 * omega, 0);
        sim.V[1] = new(0, 0.5 * omega, 0);
        sim.Gravity.Compute(sim.X, sim.A);
        for (int i = 0; i < 2048; ++i) sim.Advance();
        Assert.That((sim.X[1] - new Vec(0.5, 0, 0)).Norm2, Is.LessThan(2e-10));
        Assert.That(sim.Stats.Momentum.Norm2, Is.Zero);
        Assert.That(sim.Stats.AngularMomentum.Z, Is.EqualTo(omega * 0.25).Within(1e-13));
    }

    [Test]
    public void DirectEnergyErrorConvergesWithStepSize()
    {
        static double Run(int rate)
        {
            var sim = new Simulation(Warm(128) with { Solver = "direct", Dt = 1.0/rate });
            double peak = 0;
            for (int i = 0; i < rate; ++i)
            {
                sim.Advance();
                peak = Math.Max(peak, Math.Abs(sim.Stats.RelativeEnergyError));
            }
            return peak;
        }
        Assert.That(Run(512), Is.LessThan(0.4 * Run(256)));
    }

    [Test]
    public void ColdCollapseIsRepeatableAcrossWorkerCounts()
    {
        Model model = Warm(512) with { Preset = "cold", Dt = 1.0/2048 };
        var first = new Simulation(model);
        var second = new Simulation(model with { Workers = 1 });
        Assert.That(first.V.All(v => v.Norm2 == 0), Is.True);
        for (int i = 0; i < 5; i++) { first.Advance(); second.Advance(); }
        Assert.That(first.X, Is.EqualTo(second.X));
        Assert.That(first.V, Is.EqualTo(second.V));
        Assert.That(first.Stats.Time, Is.EqualTo(5 * model.Dt));
    }

    [Test]
    public void CameraCanOrbitPanDollyFocusAndFitAroundOutliers()
    {
        var camera = new Camera();
        var bodies = new Body[100];
        bodies[0] = new(new(0, 0, 0.5f, 0), default);
        bodies[^1] = new(new(5000, 0, 0, 0), default);
        camera.Apply(new(0, "focus"), 1, bodies);
        Assert.That(camera.Pivot.Z, Is.EqualTo(0.5f));
        camera.Apply(new(0, "orbit", Dx: 0.2f), 1, bodies);
        Assert.That(camera.Forward.X, Is.Positive);
        Assert.That(camera.Rotation.Length(), Is.EqualTo(1).Within(1e-6));
        camera.Apply(new(0, "pan", Dx: 0.1f), 1, bodies);
        Assert.That(camera.Pivot.X, Is.Negative);
        float before = camera.Distance;
        camera.Apply(new(0, "dolly", Amount: 2), 1, bodies);
        Assert.That(camera.Distance, Is.LessThan(before));
        camera.Apply(new(0, "home"), 1, bodies);
        Assert.That(camera.Distance, Is.LessThan(4));
        Assert.That(camera.Pivot, Is.EqualTo(Vector3.Zero));
    }
}
