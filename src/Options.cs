using System.Text.Json;
using System.Text.Json.Serialization;

namespace GravityCloud;

sealed record Options(Model Model, int Width, int Height, string Backend, bool Hud, bool Paused,
    int Color, float Exposure, int[] Steps, CameraAction[] Actions, string Output, int Benchmark,
    double? ThetaOverride, double? StepOverride, float ParticleSize, bool Fullscreen,
    bool UseGpu, int ProfileSteps, int[] CompareSteps, WebSettings? Web, float Slice, float Depth, bool Fast,
    bool PauseAtOne, WebView View, float Radius, ShellSettings Shell, WebAppearance Appearance)
{
    public Camera WebCamera()
    {
        var camera = Camera.Web(Slice, View, Radius);
        camera.Shell = Shell;
        return camera;
    }

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, IncludeFields = true, WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
    };

    public static readonly string[] Colors = ["ice", "speed", "radial"];

    public const string Usage = """
        Gravity Cloud
          --mode cloud|web|galaxy    Isolated cloud, Cosmic Web or Galaxy
          --mode galaxy --halo 1 --birth-step 706 --rotation-source halo|tracers
          --tracers 196608 --refine on|off --follow on|off
          --anchor X,Y,Z    Optional halo search center in box widths
          --disk-radius 5.2 --disk-thickness 0.045 --disk-tilt 14 --disk-azimuth 55
          --disk-spin 1 --spin-steps 9 (0–96 reference steps, 0 for instant)
          --disk-light 1 --web-light 0.035
          --fine-light 0.7    Fine-density lighting in tracked, refined Shell view
          --local-damping 0..4 (default 0) --limit-density on|off
          --cooling-step N (spin + 32 reference steps) --cooling-ramp 16 (0–256)
          --mode web --n 262144|1000000|2097152|4096000|8000000|16000000|32000000|64000000|128000000|256000000|512000000|1000000000 --mesh 128|256
          --palette classic|adaptive|density|velocity|violet (live default classic)
          --sharpness 0.6 --glow 0.2 --highlights 0.8 --temporal-smoothing 0   Range 0 to 1
          --field 64|128|256 --contrast 0.060    Defaults to mesh 128 and field 64
          --slice-mode fixed|volume|follow|shell --radius 0.8 --slice 0.5 --depth 0.14
          --shell-radius 0.836 --shell-thickness 0.08332 --filament-emphasis 1
          Web defaults to a fixed slice and exposure 1.15
          --layout glass|lattice --resolution 256|512|1024|2048    Steps from a=0.025 to a=1
          --pause-at-one       Pause at a=1 instead of continuing automatically
          --fast    Use theta 0.8 for Warm and Spin, 0.3 for At rest
          --n 16384 --seed 42 --preset warm|cold|rotating --solver tree|direct
          --compute cpu|gpu    Barnes-Hut force calculation (default cpu)
          --theta 0.5 --epsilon 0.02 --dt 0.001953125 --workers 12
          --size 1280x800 --backend auto|vulkan|direct3d12|metal
          --color ice|speed|radial --exposure 1 --particle-size 1
          --paused --fullscreen --no-config    H toggles the controls window
          --hud    Add a caption to automated captures
          --capture-steps 0,64,128 --camera orbit-test.json --out captures
          --benchmark 30     Time cloud physics or web physics plus offscreen projection
          --profile-steps 1280    Run the live viewer at 1x, save timings and exit
          --compare-steps 0,512,768,1280    Compare CPU and GPU trajectories and forces
        Press F1 for controls in the live window.
        """;

    public static Options Parse(string[] args, GalaxySettings? galaxy = null)
    {
        int? count = null;
        int seed = 42, w = 1280, h = 800, benchmark = 0, color = 1;
        string mode = "cloud";
        bool fast = false;
        string layout = "glass";
        WebView view = Camera.DefaultView;
        float radius = Camera.DefaultRadius;
        var shell = ShellSettings.Default;
        bool shellOptions = false;
        var look = WebAppearance.Live;
        bool styleOptions = false;
        int field = WebSettings.DefaultField;
        int resolution = 512, mesh = WebSettings.DefaultMesh;
        bool pauseAtOne = false;
        double contrast = WebSettings.DefaultContrast;
        float slice = 0.5f, depth = Camera.DefaultDepth;
        int workers = Math.Max(Environment.ProcessorCount - 2, 1);
        string backend = "auto", preset = "warm", solver = "tree", output = "captures";
        int[] steps = [], compare = [];
        int profile = 0;
        string compute = "cpu";
        CameraAction[] actions = [];
        bool? hud = null;
        bool paused = false, fullscreen = false;
        double epsilon = 0.02;
        double? theta = null, dt = null;
        float exposure = 1, particleSize = 1;
        for (int i = 0; i < args.Length; ++i)
        {
            string key = args[i];
            string Next() => ++i < args.Length ? args[i] : throw new ArgumentException($"Missing value for {key}");
            if (GalaxySettings.IsOption(key))
            {
                galaxy = (galaxy ?? GalaxySettings.Defaults(args)).WithOption(key, Next());
                continue;
            }
            switch (key)
            {
                case "--mode": mode = Next(); break;
                case "--n": count = int.Parse(Next()); break;
                case "--fast": fast = true; break;
                case "--layout": layout = Next(); break;
                case "--mesh": mesh = int.Parse(Next()); break;
                case "--field": field = int.Parse(Next()); break;
                case "--radius": radius = float.Parse(Next()); break;
                case "--shell-radius": shell = shell with { Radius = float.Parse(Next()) }; shellOptions = true; break;
                case "--palette": look = look with { Palette = WebAppearance.Parse(Next()) }; styleOptions = true; break;
                case "--sharpness": look = look with { Sharpness = float.Parse(Next()) }; styleOptions = true; break;
                case "--glow": look = look with { Glow = float.Parse(Next()) }; styleOptions = true; break;
                case "--highlights": look = look with { Highlights = float.Parse(Next()) }; styleOptions = true; break;
                case "--temporal-smoothing": look = look with { TemporalSmoothing = float.Parse(Next()) }; styleOptions = true; break;
                case "--shell-thickness": shell = shell with { Thickness = float.Parse(Next()) }; shellOptions = true; break;
                case "--filament-emphasis": shell = shell with { Emphasis = float.Parse(Next()) }; shellOptions = true; break;
                case "--slice-mode": view = Next() switch
                {
                    "volume" => WebView.Volume, "fixed" => WebView.Fixed, "follow" => WebView.Follow,
                    "shell" => WebView.Shell,
                    _ => throw new ArgumentException("Choose --slice-mode volume, fixed, follow or shell.")
                }; break;
                case "--resolution": resolution = int.Parse(Next()); break;
                case "--pause-at-one": pauseAtOne = true; break;
                case "--contrast": contrast = double.Parse(Next()); break;
                case "--slice": slice = float.Parse(Next()); break;
                case "--depth": depth = float.Parse(Next()); break;
                case "--seed": seed = int.Parse(Next()); break;
                case "--preset": preset = Next(); break;
                case "--solver": solver = Next(); break;
                case "--compute": compute = Next(); break;
                case "--profile-steps": profile = int.Parse(Next()); break;
                case "--compare-steps": compare = Next().Split(',').Select(int.Parse).Distinct().Order().ToArray(); break;
                case "--theta": theta = double.Parse(Next()); break;
                case "--epsilon": epsilon = double.Parse(Next()); break;
                case "--dt": dt = double.Parse(Next()); break;
                case "--workers": workers = int.Parse(Next()); break;
                case "--backend": backend = Next(); break;
                case "--color": color = Array.IndexOf(Colors, Next()); break;
                case "--exposure": exposure = float.Parse(Next()); break;
                case "--particle-size": particleSize = float.Parse(Next()); break;
                case "--fullscreen": fullscreen = true; break;
                case "--out": output = Next(); break;
                case "--hud": hud = true; break;
                case "--no-config":
                case "--no-hud": hud = false; break;
                case "--paused": paused = true; break;
                case "--benchmark": benchmark = int.Parse(Next()); break;
                case "--size":
                    string[] size = Next().Split('x');
                    if (size.Length != 2) throw new ArgumentException("Expected --size WIDTHxHEIGHT");
                    w = int.Parse(size[0]); h = int.Parse(size[1]);
                    break;
                case "--capture-steps":
                    steps = Next().Split(',').Select(int.Parse).Distinct().Order().ToArray();
                    break;
                case "--camera":
                    actions = JsonSerializer.Deserialize<CameraAction[]>(File.ReadAllText(Next()), Json)
                        ?? throw new ArgumentException("Expected an array of camera actions");
                    break;
                default: throw new ArgumentException($"Unrecognized option {key}");
            }
        }
        WebSettings? web = null;
        if (mode == "galaxy")
        {
            galaxy ??= GalaxySettings.Defaults(args);
            galaxy.Validate(resolution);
            if (!args.Contains("--slice-mode")) view = WebView.Shell;
            if (view is not (WebView.Shell or WebView.Volume))
                throw new ArgumentException("Galaxy requires shell or volume view.");
        }
        else if (galaxy != null) throw new ArgumentException("Disk settings require --mode galaxy.");
        if (mode is "web" or "galaxy")
        {
            if (layout is not ("glass" or "lattice") || !WebSettings.Resolutions.Contains(resolution))
                throw new ArgumentException("Choose --layout glass or lattice and --resolution 256, 512, 1024 or 2048.");
            if (!WebSettings.Meshes.Contains(mesh) || !WebSettings.Fields.Contains(field))
                throw new ArgumentException("Choose --mesh 128 or 256 and --field 64, 128 or 256.");
            if (!(radius is >= 0.1f and <= 1.25f))
                throw new ArgumentException("Choose a volume radius in the range 0.1–1.25.");
            if (!args.Contains("--slice-mode"))
            {
                if (shellOptions) view = WebView.Shell;
                else if (args.Contains("--radius")) view = WebView.Volume;
            }
            if (shellOptions && view != WebView.Shell)
                throw new ArgumentException("Shell parameters require Shell view.");
            if (view == WebView.Shell && args.Contains("--radius"))
                throw new ArgumentException("Use --shell-radius for Shell. The --radius option controls Volume.");
            shell.Validate();
            if (args.Contains("--sharpness") || args.Contains("--glow") || args.Contains("--highlights"))
            {
                if (!args.Contains("--palette")) look = look with { Palette = WebPalette.Adaptive };
                if (look.Palette == WebPalette.Classic)
                    throw new ArgumentException("Sharpness, glow and highlight compression require a non-classic palette.");
            }
            if (!(look.Sharpness is >= 0 and <= 1 && look.Glow is >= 0 and <= 1 &&
                  look.Highlights is >= 0 and <= 1 && look.TemporalSmoothing is >= 0 and <= 1))
                throw new ArgumentException("Sharpness, glow, highlights and temporal smoothing must be between 0 and 1.");
            if (!args.Contains("--exposure")) exposure = Camera.DefaultWebExposure;
            web = new(count ?? WebSettings.DefaultCount, seed, contrast, resolution, layout == "glass", mesh, field, galaxy);
            if (!WebSettings.Counts.Contains(web.Count) || !(contrast is >= 0.025 and <= 0.2)
                || !(slice is >= 0 and <= 1) || !(depth is >= 0.02f and <= 1))
                throw new ArgumentException($"Web requires a particle count from [{string.Join(", ", WebSettings.Counts)}], contrast 0.025–0.2, slice 0–1 and depth 0.02–1.");
            if (!web.Glass && !WebSettings.LatticeCounts.Contains(web.Count))
                throw new ArgumentException("Use glass above 8M. Lattice presets go up to 8M.");
            if (compare.Length > 0
                || solver != "tree" || (args.Contains("--compute") && compute != "gpu") || theta != null || fast || dt != null)
                throw new ArgumentException("Web uses GPU mesh gravity. Use --resolution to set the expansion step.");
        }
        else if (mode != "cloud") throw new ArgumentException("Choose --mode cloud, web or galaxy.");
        else if (args.Contains("--layout") || args.Contains("--resolution") || args.Contains("--mesh")
            || args.Contains("--slice-mode") || args.Contains("--radius") || args.Contains("--field") || shellOptions || pauseAtOne || styleOptions)
            throw new ArgumentException("Web initialization and expansion options require --mode web or galaxy.");
        if (fast && (theta != null || solver != "tree")) throw new ArgumentException("Use --fast with tree gravity and no --theta override.");
        // Keep a separate small cloud ready when the initial mode is web.
        int n = web == null ? count ?? 16384 : 16384;
        double step = dt ?? DefaultStep(preset);
        double opening = theta ?? DefaultTheta(preset, fast);
        if (compute is not ("cpu" or "gpu") || (solver == "direct" && (compute == "gpu" || compare.Length > 0)))
            throw new ArgumentException("Use --compute cpu or gpu. GPU compute requires --solver tree.");
        if (profile < 0 || compare.Any(i => i < 0) || (profile > 0 && paused)
            || new[] { profile, benchmark, steps.Length, compare.Length }.Count(x => x > 0) > 1)
            throw new ArgumentException("Choose one run mode. Live profiling requires unpaused playback.");
        if (n is < 2 or > 4000000 || workers is < 1 or > 1024 || w is < 64 or > 16384 || h is < 64 or > 16384
            || !(opening is > 0 and <= 2 && epsilon is >= 1e-9 and <= 10 && step is > 0 and <= 1)
            || !(exposure is > 0 and <= 100) || color < 0 || benchmark < 0 || steps.Any(s => s < 0)
            || !(particleSize is >= 0.25f and <= 3f)
            || preset is not ("warm" or "cold" or "rotating") || solver is not ("direct" or "tree")
            || backend is not ("auto" or "vulkan" or "direct3d12" or "metal"))
            throw new ArgumentException("Out-of-range or unknown option value. See --help.");
        if (actions.Length > 0 && ((steps.Length == 0 && (web == null || profile == 0)) || actions.Any(a => a.Step < 0)))
            throw new ArgumentException("Use --capture-steps or web profiling and nonnegative camera step numbers for replay.");
        return new(new(n, seed, preset, solver, opening, epsilon, step, workers),
            w, h, backend, hud ?? steps.Length == 0, paused, color, exposure,
            steps, actions.OrderBy(a => a.Step).ToArray(), output, benchmark, theta, dt, particleSize, fullscreen,
            compute == "gpu", profile, compare, web, slice, depth, fast, pauseAtOne, view, radius, shell, look);
    }

    public static double DefaultStep(string preset) => preset == "cold" ? 1.0/2048 : 1.0/512;
    public static double DefaultTheta(string preset, bool fast = false) => preset == "cold" ? 0.3 : fast ? 0.8 : 0.5;
}
