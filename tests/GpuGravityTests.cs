using NUnit.Framework;
using SDL;
using static SDL.SDL3;

namespace GravityCloud.Tests;

[TestFixture, NonParallelizable]
public class GpuGravityTests
{
    [Test, Explicit("Requires a working SDL video driver and GPU")]
    public void TreeWalkMatchesCpuWhileSwitchingDevicesAndResizing()
    {
        Renderer.Check(SDL_Init(SDL_InitFlags.SDL_INIT_VIDEO));
        try
        {
            string backend = Environment.GetEnvironmentVariable("GRAVITY_TEST_BACKEND")
                          ?? (OperatingSystem.IsWindows() ? "direct3d12" : OperatingSystem.IsMacOS() ? "metal" : "vulkan");
            using var gpu = new GpuWalk(backend);
            foreach (int n in new[] { 2, 257, 4097, 129 })
            {
                // Force the same opening decisions on both paths for the numerical
                // precision test. The normal grouped walk can open additional cells.
                var sim = new Simulation(new(n, 42, "warm", "tree", 1e-6, 0.02, 1.0/512, 4));
                var tree = (Octree)sim.Gravity;
                sim.Advance();
                var cpu = sim.A.ToArray();
                double u = sim.PotentialEnergy;
                tree.Accelerator = gpu;
                double v = tree.Compute(sim.X, sim.A);
                Assert.That(tree.UsedGpu, Is.True);
                Assert.That(v / u, Is.EqualTo(1).Within(1e-5));
                double error = 0;
                for (int i = 0; i < n; ++i) error += (sim.A[i] - cpu[i]).Norm2;
                Assert.That(Math.Sqrt(error / cpu.Sum(a => a.Norm2)), Is.LessThan(1e-4));
                sim.Advance();
                tree.Accelerator = null;
                sim.Advance();
                Assert.That(tree.UsedGpu, Is.False);
                Assert.That(sim.Stats.Step, Is.EqualTo(3));
                Assert.That(sim.Stats.Time, Is.EqualTo(3.0/512));
            }

            // Compare the actual default opening angle against direct gravity,
            // including the last partial group and a parallel tree build.
            foreach (double theta in new[] { 0.5, 0.3 })
            {
                const int n = 8201;
                var sim = new Simulation(new(n, 42, "warm", "tree", theta, 0.02, 1.0/512, 4), gpu);
                var exact = new Vec[n];
                double potential = new DirectGravity(0.02).Compute(sim.X, exact);
                double error = 0;
                for (int i = 0; i < n; ++i) error += (sim.A[i] - exact[i]).Norm2;
                Assert.That(Math.Sqrt(error / exact.Sum(a => a.Norm2)), Is.LessThan(theta == 0.5 ? 0.01 : 0.003));
                Assert.That(sim.PotentialEnergy / potential, Is.EqualTo(1).Within(0.005));
            }
        }
        finally { SDL_Quit(); }
    }
}
