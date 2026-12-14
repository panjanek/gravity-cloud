using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using SDL;
using static SDL.SDL3;

namespace GravityCloud;

static unsafe class Program
{
    static int Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        SDL_Window* window = null;
        try
        {
            if (args.Contains("--help")) { Console.WriteLine(Options.Usage); return 0; }
            var options = Options.Parse(args);
            if (options.Benchmark > 0 && !options.UseGpu && options.Web == null) { Benchmark(options); return 0; }
            Renderer.Check(SDL_Init(SDL_InitFlags.SDL_INIT_VIDEO));
            if (options.Steps.Length == 0 && options.CompareSteps.Length == 0 && options.Benchmark == 0)
            {
                window = SDL_CreateWindow("Gravity Cloud", options.Width, options.Height,
                    SDL_WindowFlags.SDL_WINDOW_RESIZABLE | SDL_WindowFlags.SDL_WINDOW_HIGH_PIXEL_DENSITY);
                Renderer.Check(window != null);
                SDL_SetWindowMinimumSize(window, 640, 400);
            }
            using var renderer = new Renderer(window, options);
            Console.WriteLine($"Gravity Cloud / {renderer.Backend} / {options.Web?.Count ?? options.Model.N} bodies");
            if (options.Benchmark > 0 && options.Web != null) BenchmarkWeb(options, renderer);
            else if (options.Benchmark > 0) Benchmark(options, renderer.Compute);
            else if (options.CompareSteps.Length > 0) AccuracyCheck.Run(options, renderer);
            else if (window == null && options.Web != null) CaptureWeb(options, renderer);
            else if (window == null) Capture(options, renderer);
            else new Viewer(options, renderer, window).Run();
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            if (window != null)
                SDL_ShowSimpleMessageBox(SDL_MessageBoxFlags.SDL_MESSAGEBOX_ERROR, "Gravity Cloud", error.Message, window);
            return 1;
        }
        finally
        {
            if (window != null) SDL_DestroyWindow(window);
            SDL_Quit();
        }
    }

    static void CaptureWeb(Options o, Renderer renderer)
    {
        using var web = renderer.CreateWeb(o.Web!);
        var camera = o.WebCamera();
        int action = 0;
        foreach (int target in o.Steps)
        {
            web.AdvanceTo(target, cacheDensity: camera.View == WebView.Shell && camera.Shell.Emphasis > 0);
            while (action < o.Actions.Length && o.Actions[action].Step <= target)
                camera.Apply(o.Actions[action++], (float)o.Width / o.Height, []);
            SaveWeb(renderer, o.Output, $"step-{target:D6}", web, camera, o.Depth, o.Exposure, o.Hud);
        }
    }

    public static void SaveWeb(Renderer renderer, string output, string name, WebMesh web,
                               Camera camera, float depth, float exposure, bool caption = false)
    {
        Directory.CreateDirectory(output);
        string prefix = Path.Combine(output, name);
        var size = renderer.DrawWeb(web, 0, camera, depth, exposure, prefix + ".png", caption);
        if (size.Width == 0) return;
        var meta = new { mode = web.Settings.Galaxy == null ? "web" : "galaxy", web.Settings, web.Settings.Mesh, web.Step,
            web.ExactStep, web.HaloPosition, web.RotationActive, web.DiskActive,
            logScaleFactor = web.Settings.LogScale(web.ExactStep),
            scaleFactor = double.IsFinite(web.Settings.Scale(web.ExactStep)) ? web.Settings.Scale(web.ExactStep) : (double?)null,
            redshift = web.Settings.Redshift(web.ExactStep),
            camera, depth, exposure, renderer.Backend, size.Width, size.Height, hud = caption };
        File.WriteAllText(prefix + ".json", JsonSerializer.Serialize(meta, Options.Json));
        Console.WriteLine($"{prefix}.png   step {web.Step}   a={web.Settings.ScaleLabel(web.Step)}");
    }

    static void Capture(Options o, Renderer renderer)
    {
        var sim = new Simulation(o.Model, o.UseGpu ? renderer.Compute : null);
        var state = new Snapshot(o.Model.N);
        var camera = new Camera();
        int action = 0;
        float aspect = (float)o.Width / o.Height;
        foreach (int target in o.Steps)
        {
            while (action < o.Actions.Length && o.Actions[action].Step <= target)
            {
                CameraAction move = o.Actions[action++];
                while (sim.Stats.Step < move.Step) Advance(sim, o.Output);
                state.Fill(sim);
                camera.Apply(move, aspect, state.Bodies);
            }
            while (sim.Stats.Step < target) Advance(sim, o.Output);
            state.Fill(sim);
            Save(renderer, o.Output, $"step-{target:D6}", o.Model, state, camera, o.Color, o.Exposure,
                o.ParticleSize, o.Hud);
        }
    }

    public static void Advance(Simulation sim, string output, double? stepSize = null)
    {
        try { sim.Advance(stepSize); }
        catch (ArithmeticException)
        {
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output, $"failure-{sim.Stats.Step + 1:D6}.json"),
                JsonSerializer.Serialize(new { sim.Model, sim.Stats, sim.X, sim.V, sim.A }, Options.Json));
            throw;
        }
    }

    public static void Save(Renderer renderer, string output, string name, Model model, Snapshot state,
        Camera camera, int color, float exposure, float particleSize, bool caption = false)
    {
        Directory.CreateDirectory(output);
        string prefix = Path.Combine(output, name);
        var size = renderer.Draw(state, camera, color, exposure, particleSize, prefix + ".png",
            caption: caption ? model : null);
        if (size.Width == 0) return;
        var meta = new { model, state.Stats, state.Compute, camera, renderer.Backend, size.Width, size.Height, color, exposure,
            particleSize, hud = caption, estimatedEnergy = model.Solver == "tree" };
        File.WriteAllText(prefix + ".json", JsonSerializer.Serialize(meta, Options.Json));
        Console.WriteLine($"{prefix}.png   t={state.Stats.Time:F4}   relative dE={state.Stats.RelativeEnergyError:P4}");
    }

    static void BenchmarkWeb(Options o, Renderer renderer)
    {
        using var web = renderer.CreateWeb(o.Web!);
        var camera = o.WebCamera();
        renderer.DrawWeb(web, 1, camera, o.Depth, o.Exposure);
        web.Rewind();
        renderer.WaitIdle();
        var times = new double[o.Benchmark];
        for (int i = 0; i < times.Length; ++i)
        {
            long start = Stopwatch.GetTimestamp();
            renderer.DrawWeb(web, 1, camera, o.Depth, o.Exposure);
            renderer.WaitIdle();
            times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        Array.Sort(times);
        Console.WriteLine($"Web physics + projection, {times.Length} steps / mean {times.Average():F2} ms " +
            $"median {times[times.Length/2]:F2} ms p95 {times[(int)Math.Ceiling(times.Length * 0.95)-1]:F2} ms " +
            $"({1000 / times.Average():F1} steps/s)");
    }

    static void Benchmark(Options o, GpuWalk? gpu = null)
    {
        var sim = new Simulation(o.Model, gpu);
        for (int i = 0; i < 5; i++) Advance(sim, o.Output);
        var times = new double[o.Benchmark];
        double build = 0, walk = 0;
        for (int i = 0; i < times.Length; ++i)
        {
            long start = Stopwatch.GetTimestamp();
            Advance(sim, o.Output);
            times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (sim.Gravity is Octree tree) { build += tree.BuildMs; walk += tree.WalkMs; }
        }
        Array.Sort(times);
        Console.WriteLine($"{sim.Model} / {(gpu == null ? "CPU" : "GPU")}\n{times.Length} steps / mean {times.Average():F2} ms " +
            $"median {times[times.Length/2]:F2} ms p95 {times[(int)Math.Ceiling(times.Length * 0.95)-1]:F2} ms " +
            $"({1000 / times.Average():F1} steps/s)");
        if (sim.Gravity is Octree)
            Console.WriteLine($"Mean build {build/times.Length:F2} ms, walk {walk/times.Length:F2} ms");
    }
}
