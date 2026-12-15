using System.Diagnostics;
using System.Text.Json;

namespace GravityCloud;

// Advance in fixed log(a) increments. Carry fractional steps across display
// frames, but bound the command buffer after a pause or a slow frame.
sealed class WebPlayback
{
    double? previous;
    double credit;
    public bool Paused { get; set; }
    public float Speed { get; set; } = 1;
    public long? Target { get; private set; }
    public bool PauseAtOne { get; set; }

    public void Seek(long step)
    {
        Target = step;
        Paused = true;
        ResetTime();
    }

    public void ResetTime()
    {
        previous = null;
        credit = 0;
    }

    public void Play(bool paused)
    {
        Target = null;
        Paused = paused;
        ResetTime();
    }

    public long StopAt(long step, int resolution, int profileSteps)
    {
        if (profileSteps > 0) return profileSteps;
        // Only intercept a crossing. Resuming at the marker continues to the future.
        return PauseAtOne && step < resolution && Target == null ? resolution : long.MaxValue;
    }

    public int Next(long step, double seconds, long end = long.MaxValue)
    {
        if (Target is long target)
        {
            if (step < target) return (int)Math.Min(target - step, 4);
            Target = null;
        }
        if (Paused || step >= end) return 0;
        if (previous == null) credit = 1;
        else credit += Math.Max(0, seconds - previous.Value) * 60 * Speed;
        previous = seconds;
        // A little tolerance avoids alternating zero- and two-step frames at 60 Hz.
        // Never repay a missed refresh with a double solve at 1x. It would miss
        // the next refresh too and lock the renderer into a 30 Hz feedback loop.
        int limit = Math.Clamp((int)Math.Ceiling(Speed), 1, 4);
        // Event processing can move almost a whole frame between successive
        // intervals. Bank one step across that jitter without raising the limit.
        credit = Math.Min(credit, limit + 1);
        int steps = (int)Math.Min((int)(credit + 0.25), Math.Min(limit, end - step));
        credit -= steps;
        return steps;
    }
}

sealed class WebProfile
{
    readonly Stopwatch clock = new();
    readonly List<(long Step, double Ms)> frames = [];

    public void Start() => clock.Start();
    public void Frame(long step) => frames.Add((step, clock.Elapsed.TotalMilliseconds));

    public void Save(Options options, Renderer renderer, (uint Width, uint Height) size)
    {
        renderer.WaitIdle();
        clock.Stop();
        double elapsed = clock.Elapsed.TotalSeconds;
        var times = frames.Select((f, i) => f.Ms - (i == 0 ? 0 : frames[i - 1].Ms)).ToArray();
        var ordered = times.Order().ToArray();
        // The overall rates include final GPU drain. Also report steady cadence
        // between submissions after the first eight steps to isolate startup.
        int warmup = frames.FindIndex(f => f.Step >= 8);
        double steady = warmup >= 0 ? (frames[^1].Ms - frames[warmup].Ms) / 1000 : 0;
        var summary = new
        {
            mode = options.Web?.Galaxy == null ? "web" : "galaxy",
            options.Web, options.Appearance,
            mesh = options.Web!.Mesh,
            options.View, options.Radius, options.Shell, options.Depth, options.Slice, options.Exposure,
            renderer.Backend,
            size.Width,
            size.Height,
            controls = options.Hud && !options.Fullscreen,
            cameraActions = options.Actions.Length,
            steps = frames[^1].Step,
            frames = frames.Count,
            seconds = elapsed,
            fps = frames.Count / elapsed,
            stepsPerSecond = frames[^1].Step / elapsed,
            steadyFps = steady > 0 ? (frames.Count - 1 - warmup) / steady : (double?)null,
            steadyStepsPerSecond = steady > 0 ? (frames[^1].Step - frames[warmup].Step) / steady : (double?)null,
            p95FrameMs = ordered[(int)Math.Ceiling(ordered.Length * 0.95) - 1],
            maxFrameMs = ordered[^1],
            intervalsOver25Ms = times.Count(ms => ms > 25)
        };
        var report = new { summary, samples = frames.Select((f, i) => new { f.Step, endMs = f.Ms, frameMs = times[i] }) };
        Directory.CreateDirectory(options.Output);
        File.WriteAllText(Path.Combine(options.Output, "profile.json"), JsonSerializer.Serialize(report, Options.Json));
        Console.WriteLine(JsonSerializer.Serialize(summary, Options.Json));
    }
}
