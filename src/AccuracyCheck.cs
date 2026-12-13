using System.Text.Json;

namespace GravityCloud;

// Run outside the live viewer. Reference evaluations must not affect the timed workload.
static class AccuracyCheck
{
    static double RelativeRms(Vec[] actual, Vec[] reference)
    {
        double error = 0, norm = 0;
        for (int i = 0; i < reference.Length; ++i)
        {
            error += (actual[i] - reference[i]).Norm2;
            norm += reference[i].Norm2;
        }
        return Math.Sqrt(error / Math.Max(norm, 1e-30));
    }

    static object DirectSample(Simulation gpu, Vec[] cpu)
    {
        int n = gpu.X.Length;
        var random = new Random(71);
        int[] sample = random.GetItems(Enumerable.Range(0, n).ToArray(), Math.Min(n, 512));
        double norm = 0, cpuError = 0, gpuError = 0;
        double eps2 = gpu.Model.Epsilon * gpu.Model.Epsilon;
        foreach (int i in sample)
        {
            Vec a = default;
            for (int j = 0; j < n; ++j)
            {
                Vec d = gpu.X[j] - gpu.X[i];
                double s = d.Norm2 + eps2;
                a += d * (1 / (s * Math.Sqrt(s)));
            }
            a *= 1.0 / n;
            norm += a.Norm2;
            cpuError += (cpu[i] - a).Norm2;
            gpuError += (gpu.A[i] - a).Norm2;
        }
        return new { targets = sample.Length, cpuRms = Math.Sqrt(cpuError/norm), gpuRms = Math.Sqrt(gpuError/norm) };
    }

    public static void Run(Options options, Renderer renderer)
    {
        var cpu = new Simulation(options.Model);
        var gpu = new Simulation(options.Model, renderer.Compute);
        var reference = new Vec[options.Model.N];
        var results = new List<object>();
        double cpuPeak = 0, gpuPeak = 0;
        foreach (int target in options.CompareSteps)
        {
            while (cpu.Stats.Step < target)
            {
                Program.Advance(cpu, options.Output);
                Program.Advance(gpu, options.Output);
                cpuPeak = Math.Max(cpuPeak, Math.Abs(cpu.Stats.RelativeEnergyError));
                gpuPeak = Math.Max(gpuPeak, Math.Abs(gpu.Stats.RelativeEnergyError));
            }

            // Rebuilding the tree at GPU coordinates leaves the CPU trajectory's arrays untouched.
            double potential = cpu.Gravity.Compute(gpu.X, reference);
            var row = new
            {
                step = target, cpu = cpu.Stats, gpu = gpu.Stats, cpuPeak, gpuPeak,
                positionRms = RelativeRms(gpu.X, cpu.X), velocityRms = RelativeRms(gpu.V, cpu.V),
                accelerationRms = RelativeRms(gpu.A, reference),
                potentialError = Math.Abs(gpu.PotentialEnergy / potential - 1),
                direct = DirectSample(gpu, reference)
            };
            results.Add(row);
            Console.WriteLine(JsonSerializer.Serialize(row, Options.Json));
        }
        Directory.CreateDirectory(options.Output);
        File.WriteAllText(Path.Combine(options.Output, "comparison.json"),
            JsonSerializer.Serialize(new { options.Model, renderer.Backend, renderer.Compute.Traversal, results }, Options.Json));
    }
}
