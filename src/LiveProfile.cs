using System.Diagnostics;
using System.Text.Json;

namespace GravityCloud;

// One writer per list. Join the physics thread before analyzing either stream.
sealed class LiveProfile(int target)
{
    public int Target => target;
    readonly record struct Sample(int Step, double EndMs, double WorkMs, double BuildMs, double WalkMs,
                                  double Potential, double EnergyDrift);
    readonly List<Sample> samples = [];
    readonly List<long> frames = [];
    long start;
    (uint Width, uint Height) size;

    public void Start() => start = Stopwatch.GetTimestamp();

    public void Step(Simulation sim, long begin, long end)
    {
        var tree = sim.Gravity as Octree;
        samples.Add(new(sim.Stats.Step, Milliseconds(end), Stopwatch.GetElapsedTime(begin, end).TotalMilliseconds,
            tree?.BuildMs ?? 0, tree?.WalkMs ?? 0, sim.PotentialEnergy, sim.Stats.RelativeEnergyError));
    }

    public void Frame((uint Width, uint Height) dimensions)
    {
        frames.Add(Stopwatch.GetTimestamp());
        size = dimensions;
    }

    double Milliseconds(long tick) => Stopwatch.GetElapsedTime(start, tick).TotalMilliseconds;

    public void Save(Options options, string backend, GpuWalk? gpu)
    {
        var frameMs = frames.Select(Milliseconds).ToArray();
        var peak = samples.MinBy(s => s.Potential);
        object Interval(int begin, int end)
        {
            double from = begin == 0 ? 0 : samples[begin-1].EndMs, to = samples[end-1].EndMs;
            double seconds = (to - from) * 0.001;
            var work = samples.GetRange(begin, end - begin);
            int presented = frameMs.Count(ms => ms > from && ms <= to);
            double p95 = work.Select(s => s.WorkMs).Order().ElementAt((int)Math.Ceiling(0.95 * work.Count) - 1);
            return new
            {
                first = begin + 1, last = end, seconds, frames = presented,
                fps = presented / seconds, stepsPerSecond = work.Count / seconds,
                meanMs = work.Average(s => s.WorkMs), p95Ms = p95, maxMs = work.Max(s => s.WorkMs),
                overBudget = work.Count(s => s.WorkMs > 1000.0/60),
                buildMs = work.Average(s => s.BuildMs), walkMs = work.Average(s => s.WalkMs)
            };
        }

        int window = Math.Min(240, Target);
        int left = Math.Clamp(peak.Step - window / 2, 0, Target - window);
        var summary = new
        {
            options.Model, compute = options.UseGpu ? "gpu" : "cpu", backend, gpu?.Traversal, size.Width, size.Height,
            peakStep = peak.Step, peak.Potential, maxEnergyDrift = samples.Max(s => Math.Abs(s.EnergyDrift)),
            overall = Interval(0, Target), collapse = Interval(left, left + window)
        };
        Directory.CreateDirectory(options.Output);
        var report = new { summary, samples, frameMs };
        File.WriteAllText(Path.Combine(options.Output, "profile.json"), JsonSerializer.Serialize(report, Options.Json));
        Console.WriteLine(JsonSerializer.Serialize(summary, Options.Json));
    }
}
