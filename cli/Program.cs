using System.Diagnostics;
using System.Globalization;
using SDL;
using static SDL.SDL3;

namespace GravityCloud.Cli;

static class Program
{
    static int Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        if (args.Length == 0 || args.Contains("--help"))
        {
            Console.WriteLine(RenderRequest.Usage);
            return 0;
        }
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancel.Cancel(); };
        try
        {
            Run(RenderRequest.Parse(args), cancel.Token);
            return 0;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("Cancelled. Run again with --resume to continue.");
            return 130;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"Render failed. {e.Message}");
            return 1;
        }
    }

    internal static unsafe void Run(RenderRequest request, CancellationToken cancel)
    {
        var clock = Stopwatch.StartNew();
        var o = request.Options;
        var t = new Timeline(request);
        var path = new CameraPath(request, t.Duration);
        int selected = request.Preview?.Length ?? t.Count;
        double raw = 4.0 * o.Width * o.Height;
        string plan = $"{(o.Web == null ? "Isolated cloud" : o.Web.Galaxy != null ? "Galaxy" : "Cosmic Web")}  |  " +
            $"{o.Web?.Count ?? o.Model.N:N0} particles  |  {o.Width}x{o.Height}  |  " +
            $"{t.Duration:g} s at {request.Config.Timeline.Fps} FPS\n" +
            $"{selected:N0} of {t.Count:N0} frames  |  steps {t.FirstStep:0.####} to {t.LastStep:0.####}  |  " +
            $"{raw * selected / (1L<<30):0.00} GiB uncompressed (PNG sizes vary)\nOutput  {o.Output}";
        if (o.Web != null) plan += $"\nMesh {o.Web.Mesh}³  |  field {o.Web.Field}³  |  " +
            $"{o.Web.Resolution} steps to a = 1  |  {(5L*o.Web.Mesh*o.Web.Mesh*o.Web.Mesh*4 + (o.Web.Count+o.Web.UploadCount)*32L)/(1<<20)} MiB mesh, particles and upload" +
            $"\nPalette {o.Appearance.Name}" + (o.Appearance.Palette == WebPalette.Classic ? "" :
                $"  |  sharpness {o.Appearance.Sharpness}  |  glow {o.Appearance.Glow}  |  highlights {o.Appearance.Highlights}") +
            $"  |  temporal smoothing {o.Appearance.TemporalSmoothing}";
        if (o.Web?.Galaxy is { } g)
            plan += $"\nHalo {g.Halo} at step {g.SelectAt(o.Web.Resolution)}  |  " +
                (g.RotateHalo ? "Spin existing particles" : $"Add {g.Tracers:N0} tracers") + $" at step {g.Birth(o.Web.Resolution)}" +
                $"  |  spin-up {g.SpinSteps} reference steps  |  refinement {(g.Refine ? "4×" : "off")}" +
                $"  |  fine light {(g.Follow && g.Refine && o.View == WebView.Shell ? g.FineLight : 0)}" +
                (g.LocalDamping == 0 ? "\nLocal damping off" : $"\nLocal damping {g.LocalDamping} from step {g.CoolAt(o.Web.Resolution)}" +
                    $"  |  ramp {g.CoolingRamp} reference steps  |  density limit {(g.LimitDensity ? "on" : "off")}") +
                (t.LastStep <= g.Birth(o.Web.Resolution) ? "\nThis range ends before rotation becomes visible." : "");
        if (request.DryRun)
        {
            Console.WriteLine(plan);
            Console.WriteLine("Dry run. No GPU initialization or files written.");
            return;
        }

        cancel.ThrowIfCancellationRequested();
        // Keep Ctrl+C with the console host. This offscreen loop has no SDL
        // event pump to receive a signal translated into SDL_EVENT_QUIT.
        SDL_SetHint(SDL_HINT_NO_SIGNAL_HANDLERS, "1");
        Renderer.Check(SDL_Init(SDL_InitFlags.SDL_INIT_VIDEO));
        try
        {
            using var renderer = new Renderer(null, o, offline: true);
            using var output = new Sequence(request, t, renderer.Backend);
            try
            {
                output.Report(plan + $"\nBackend  {renderer.Backend}");
                Render(request, renderer, t, path, output, clock, cancel);
                output.Save(output.Completed == t.Count ? "complete" : "preview");
            }
            catch (Exception e)
            {
                string status = e is OperationCanceledException ? "cancelled" : "failed";
                output.Save(status);
                output.Report($"{status} after {output.Completed} saved frames. {e.Message}");
                throw;
            }
        }
        finally { SDL_Quit(); }
    }

    // History stores the raw previous color, never a filtered result. One
    // extra draw after a gap reproduces a continuous render exactly.
    internal static IEnumerable<(int Index, bool Save)> Samples(IEnumerable<int> indices, bool smooth)
    {
        int previous = -1;
        foreach (int i in indices)
        {
            if (smooth && i > previous + 1) yield return (i - 1, false);
            yield return (i, true);
            previous = i;
        }
    }

    static void Render(RenderRequest request, Renderer renderer, Timeline timeline, CameraPath path,
        Sequence output, Stopwatch clock, CancellationToken cancel)
    {
        var o = request.Options;
        int total = request.Preview?.Length ?? timeline.Count;
        IEnumerable<int> indices = request.Preview ?? Enumerable.Range(0, timeline.Count);
        output.Report("Checking output frames...");
        // A fresh job can stream its indices, even on a very long timeline.
        var missing = output.Completed > 0 ? new List<int>() : null;
        if (missing != null)
        {
            foreach (int i in indices)
            {
                cancel.ThrowIfCancellationRequested();
                if (!output.Verified(i)) missing.Add(i);
            }
        }
        int remaining = missing?.Count ?? total;
        cancel.ThrowIfCancellationRequested();
        int skipped = total - remaining;
        if (skipped > 0) output.Report($"Verified {skipped} existing frames.");
        if (remaining == 0) { output.Report("All selected frames are complete."); return; }

        output.Report("Preparing initial conditions...");
        using var web = o.Web == null ? null : renderer.CreateWeb(o.Web, percent =>
        {
            cancel.ThrowIfCancellationRequested();
            if (o.Web.Count > 8_000_000 && percent % 10 == 0) output.Report($"Preparing glass  |  {percent}%");
        });
        // Release the large temporary sorted glass before allocating output
        // frames. A long GPU-only render creates little managed GC pressure.
        if (web != null && web.Settings.UploadCount < web.Settings.Count)
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        var cloud = web == null ? new Simulation(o.Model, o.UseGpu ? renderer.Compute : null) : null;
        var current = new Snapshot(cloud?.Model.N ?? 0);
        var previous = new Snapshot(current.Bodies.Length);
        if (cloud != null) current.Fill(cloud);
        // Keep the apparent particle size proportional to height when the
        // live sprite shader reaches its minimum or maximum scale.
        float scale = o.Height / 850f;
        float size = o.ParticleSize * scale / Math.Clamp(scale, 0.8f, 2f);
        double start = clock.Elapsed.TotalSeconds;
        output.Report($"Ready in {start:F2} s. Rendering...");
        int written = 0;
        bool selectedHalo = false, seeded = false;
        double last = start, lastUpdate = start, firstWritten = 0;
        void Advancing(int frame, long currentStep, int target)
        {
            double elapsed = clock.Elapsed.TotalSeconds;
            if (elapsed - lastUpdate < 2) return;
            output.Report($"Advancing simulation to frame {frame:D6}  |  step {currentStep}/{target}  |  {elapsed:F1} s elapsed");
            lastUpdate = elapsed;
        }
        foreach (var (i, save) in Samples(missing ?? indices, o.Appearance.TemporalSmoothing > 0))
        {
            cancel.ThrowIfCancellationRequested();
            var (time, step) = timeline.Sample(i);
            float exposure = path.Apply(time);
            int next = (int)Math.Ceiling(step);
            float rewind = (float)(next - step);
            if (web?.Settings.Galaxy is { } galaxy)
            {
                while (web.ExactStep + 8 < step)
                {
                    web.AdvanceGalaxy(web.Step + 8, cancel);
                    Advancing(i, web.Step, next);
                }
                rewind = web.AdvanceGalaxy(step, cancel);
                if (!selectedHalo && web.HaloPosition is { } pos)
                {
                    // A preview or resumed frame may skip both events in one advance.
                    output.Report($"Halo acquired at step {galaxy.SelectAt(web.Settings.Resolution)}. " +
                        $"Tracking at {pos} in unwrapped box coordinates at step {web.ExactStep:0.###}.");
                    selectedHalo = true;
                }
                if (!seeded && web.RotationActive)
                {
                    string action = galaxy.RotateHalo ? "Halo spin started" : "Disk initialized";
                    output.Report($"{action} at step {galaxy.Birth(web.Settings.Resolution)}.");
                    seeded = true;
                }
            }
            else if (web != null)
            {
                while (web.Step < next)
                {
                    int target = (int)Math.Min(next, web.Step + 8);
                    // Shell emphasis can be animated from zero between two
                    // samples of the same step. Keep that step's density valid
                    // regardless of which sample is rendered first.
                    bool density = o.View == WebView.Shell || web.NeedsDensity(path.Camera);
                    web.AdvanceTo(target, cancel, cacheDensity: target == next && density);
                    Advancing(i, web.Step, next);
                }
            }
            else if (cloud!.Stats.Step < next)
            {
                while (cloud.Stats.Step < next)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (cloud.Stats.Step == next - 1) previous.Fill(cloud);
                    cloud.Advance();
                    Advancing(i, cloud.Stats.Step, next);
                }
                current.Fill(cloud);
            }
            cancel.ThrowIfCancellationRequested();
            if (!save)
            {
                renderer.DrawWeb(web!, 0, path.Camera, o.Depth, exposure, rewindFraction: rewind);
                continue;
            }
            output.Write(i, file =>
            {
                if (web != null) renderer.DrawWeb(web, 0, path.Camera, o.Depth, exposure, file, o.Hud, rewind);
                else renderer.Draw(current, path.Camera, o.Color, exposure, size, file, previous,
                    o.Hud ? o.Model : null, 1 - rewind);
            });

            written++;
            double now = clock.Elapsed.TotalSeconds;
            if (written == 1) firstWritten = now;
            if (written == 1 || written == 2 || now - last >= 1 || written == remaining)
            {
                // A long initial seek or replay is a one-time cost.
                double rate = written == 1 ? 1 / (now - start) : (written - 1) / (now - firstWritten);
                double eta = (remaining - written) / rate;
                int done = skipped + written;
                string speed = written == 1 && written < remaining
                    ? $"first frame at {now:F2} s" : $"{rate:F2} frames/s  |  ETA {eta:F0} s";
                output.Report($"{100.0*done/total,6:F1}%  {done}/{total}  |  frame {i:D6}  |  step {step:0.###}  |  {speed}");
                last = lastUpdate = now;
            }
        }
        output.Report($"Wrote {written} PNGs in {clock.Elapsed.TotalSeconds:F2} s including setup.");
    }
}
