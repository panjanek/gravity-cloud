using System.Globalization;

namespace GravityCloud.Cli;

sealed record RenderRequest(RenderConfig Config, Options Options, bool DryRun,
    bool Overwrite, int[]? Preview)
{
    public const string Usage = """
        GravityCloud.Cli render [--config FILE] [options] --out DIRECTORY
        Command-line options override JSON. Paths are relative to the working directory.
          --mode cloud|web|galaxy --n COUNT --seed 42 --backend auto|direct3d12|vulkan|metal
          --duration 30 --fps 60 --size 1920x1080 --exposure N --hud
          --start-step N --end-step N        Fixed steps in any mode, or set timeline.stepKeys in JSON
          --camera static|orbit|zoom|fly-through  Or set camera.keyframes in JSON
          --interpolation smooth|linear --orbit-degrees N  Constant yaw over the whole movie
        Cosmic Web
          --n up to 1000000000 (above 8M requires glass)
          --palette adaptive|classic|density|velocity|violet (default adaptive)
          --sharpness 0.6 --glow 0.2 --highlights 0.8 --temporal-smoothing 0   Range 0 to 1
          --start-scale 0.32 --end-scale 1.10 --progression linear|logarithmic
          --mesh 128|256 --field 64|128|256 --contrast 0.060 --layout glass|lattice
          --steps-to-one 256|512|1024|2048  (default 512)
          --view fixed|volume|follow|shell --radius 0.8 --slice 0.5 --depth 0.14
          --shell-radius 0.836 --shell-thickness 0.08332 --filament-emphasis 1
          Defaults to mesh 128, field 64, fixed slice and exposure 1.15
        Galaxy (spin the existing halo or add massless tracers)
          --mode galaxy --halo 1 --birth-step 706 --rotation-source halo|tracers
          --tracers 196608 --refine on|off --follow on|off
          --anchor X,Y,Z    Optional halo search center in box widths
          --disk-radius 5.2 --disk-thickness 0.045 --disk-tilt 14 --disk-azimuth 55
          --disk-spin 1 --spin-steps 9 (0–96 reference steps, 0 for instant)
          --disk-light 1 --web-light 0.035
          --fine-light 0.7    Fine-density lighting in tracked, refined Shell view
          --local-damping 0..4 (default 0) --limit-density on|off
          --cooling-step N (spin + 32 reference steps) --cooling-ramp 16 (0–256)
        Isolated cloud
          --start-time 0 --end-time 2 --preset warm|rotating|cold
          --solver tree|direct --compute cpu|gpu --dt N --epsilon N --theta N --workers N
          --color speed|ice|radial --particle-size 1
        Output
          --preview-frames 0,450,900,1799   Original frame numbers, zero-based
          --resume                          Verify completed frames and replay physics
          --overwrite                       Replace existing output for this sequence
          --dry-run                         Validate and print plan without GPU or writes
        """;

    public static RenderRequest Parse(string[] args)
    {
        if (args.Length < 1 || args[0] != "render") throw new ArgumentException("Expected 'render'. See --help.");
        string? configPath = null;
        bool dryRun = false, overwrite = false, resume = false;
        int[]? preview = null;
        var flags = new Dictionary<string, string>();
        for (int i = 1; i < args.Length; i++)
        {
            string key = args[i];
            switch (key)
            {
                case "--dry-run": dryRun = true; continue;
                case "--resume": resume = true; continue;
                case "--overwrite": overwrite = true; continue;
                case "--hud": case "--no-hud": flags.Add(key, ""); continue;
            }
            if (!key.StartsWith("--") || ++i >= args.Length || args[i].StartsWith("--"))
                throw new ArgumentException($"Expected an option and value near {key}.");
            if (key == "--config")
            {
                if (configPath != null) throw new ArgumentException("Specify just one --config.");
                configPath = args[i];
            }
            else flags.Add(key, args[i]);
        }

        var job = configPath == null ? new RenderConfig() : RenderConfig.Load(configPath);
        if (job.Version != 1) throw new ArgumentException("Expected render config version 1.");
        var scene = job.Simulation;
        var image = job.Render;
        if (flags.GetValueOrDefault("--palette") == "classic")
            image = image with { Sharpness = null, Glow = null, Highlights = null };
        var camera = job.Camera;
        if (flags.ContainsKey("--camera")) camera = camera with { Keyframes = null, OrbitDegrees = null };
        var output = job.Output;
        var time = job.Timeline;
        // A view override can replace an exported scene with controls for another projection.
        if (flags.TryGetValue("--view", out string? projection) || flags.TryGetValue("--slice-mode", out projection))
            image = projection == "shell" ? image with { Radius = null }
                : image with { ShellRadius = null, ShellThickness = null, FilamentEmphasis = null };
        if (overwrite && resume) throw new ArgumentException("Choose --resume or --overwrite.");
        if (overwrite || resume) output = output with { Resume = resume };

        // A range supplied in different units replaces the JSON range as a
        // whole. Conflicting units on the command line still fail validation.
        if (flags.Keys.Any(k => k.StartsWith("--start-") || k.StartsWith("--end-")))
            time = time with { StepKeys = null };
        if (flags.ContainsKey("--start-step") || flags.ContainsKey("--end-step"))
            time = time with { StartScale = null, EndScale = null, Progression = null, StartTime = null, EndTime = null };
        if (flags.ContainsKey("--start-scale") || flags.ContainsKey("--end-scale") ||
            flags.ContainsKey("--start-time") || flags.ContainsKey("--end-time"))
            time = time with { StartStep = null, EndStep = null };

        foreach (var (key, v) in flags)
        {
            if (GalaxySettings.IsOption(key))
            {
                scene = scene with { Galaxy = (scene.Galaxy ?? GalaxySettings.Defaults(flags.Keys)).WithOption(key, v) };
                continue;
            }
            switch (key)
            {
                case "--mode": scene = scene with { Mode = v }; break;
                case "--seed": scene = scene with { Seed = int.Parse(v) }; break;
                case "--n": scene = scene with { Particles = int.Parse(v) }; break;
                case "--backend": job = job with { Backend = v }; break;
                case "--layout": scene = scene with { Layout = v }; break;
                case "--mesh": scene = scene with { GravityMesh = int.Parse(v) }; break;
                case "--field": scene = scene with { InitialField = int.Parse(v) }; break;
                case "--contrast": scene = scene with { InitialContrast = double.Parse(v) }; break;
                case "--steps-to-one": case "--resolution": scene = scene with { StepsToOne = int.Parse(v) }; break;
                case "--preset": scene = scene with { Preset = v }; break;
                case "--compute": scene = scene with { Compute = v }; break;
                case "--solver": scene = scene with { Solver = v }; break;
                case "--theta": scene = scene with { Theta = double.Parse(v) }; break;
                case "--dt": scene = scene with { Dt = double.Parse(v) }; break;
                case "--epsilon": scene = scene with { Epsilon = double.Parse(v) }; break;
                case "--workers": scene = scene with { Workers = int.Parse(v) }; break;
                case "--duration": time = time with { Duration = decimal.Parse(v) }; break;
                case "--fps": time = time with { Fps = int.Parse(v) }; break;
                case "--start-scale": time = time with { StartScale = double.Parse(v) }; break;
                case "--end-scale": time = time with { EndScale = double.Parse(v) }; break;
                case "--progression": time = time with { Progression = v }; break;
                case "--start-time": time = time with { StartTime = double.Parse(v) }; break;
                case "--end-time": time = time with { EndTime = double.Parse(v) }; break;
                case "--start-step": time = time with { StartStep = int.Parse(v) }; break;
                case "--end-step": time = time with { EndStep = int.Parse(v) }; break;
                case "--size":
                    string[] size = v.Split('x');
                    if (size.Length != 2) throw new ArgumentException("Expected --size WIDTHxHEIGHT.");
                    image = image with { Width = int.Parse(size[0]), Height = int.Parse(size[1]) };
                    break;
                case "--exposure": image = image with { Exposure = float.Parse(v) }; break;
                case "--palette": image = image with { Palette = v }; break;
                case "--sharpness": image = image with { Sharpness = float.Parse(v) }; break;
                case "--glow": image = image with { Glow = float.Parse(v) }; break;
                case "--highlights": image = image with { Highlights = float.Parse(v) }; break;
                case "--temporal-smoothing": image = image with { TemporalSmoothing = float.Parse(v) }; break;
                case "--view": case "--slice-mode": image = image with { View = v }; break;
                case "--radius": image = image with { Radius = float.Parse(v) }; break;
                case "--shell-radius": image = image with { ShellRadius = float.Parse(v) }; break;
                case "--shell-thickness": image = image with { ShellThickness = float.Parse(v) }; break;
                case "--filament-emphasis": image = image with { FilamentEmphasis = float.Parse(v) }; break;
                case "--slice": image = image with { Slice = float.Parse(v) }; break;
                case "--depth": image = image with { Depth = float.Parse(v) }; break;
                case "--color": image = image with { Color = v }; break;
                case "--particle-size": image = image with { ParticleSize = float.Parse(v) }; break;
                case "--hud": case "--no-hud": image = image with { Hud = key == "--hud" }; break;
                case "--camera": camera = camera with { Preset = v }; break;
                case "--orbit-degrees": camera = camera with { OrbitDegrees = float.Parse(v) }; break;
                case "--interpolation": camera = camera with { Interpolation = v }; break;
                case "--out": output = output with { Directory = v }; break;
                case "--preview-frames": preview = v.Split(',').Select(int.Parse).Distinct().Order().ToArray(); break;
                default: throw new ArgumentException($"Unknown option {key}. See --help.");
            }
        }
        if (time.StepKeys != null && job.Timeline.Duration > 0 && time.Duration != job.Timeline.Duration)
            time = time with { StepKeys = time.StepKeys.Select(k => k == null ? throw new ArgumentException("Empty step key.") :
                k with { Time = k.Time / (double)job.Timeline.Duration * (double)time.Duration }).ToArray() };
        if (camera.Keyframes != null && job.Timeline.Duration > 0 && time.Duration != job.Timeline.Duration)
        {
            double oldDuration = (double)job.Timeline.Duration;
            camera = camera with { Keyframes = camera.Keyframes.Select(k =>
                k == null ? throw new ArgumentException("Empty camera keyframe.") :
                k with { Time = k.Time / oldDuration * (double)time.Duration }).ToArray() };
        }
        if (output.Format != "png" || image.Supersampling != 1 || image.MotionBlur != 0)
            throw new ArgumentException("Only PNG, supersampling 1 and motionBlur 0 are supported.");
        if (string.IsNullOrWhiteSpace(output.Directory))
            throw new ArgumentException("Specify --out or output.directory.");
        output = output with { Directory = Path.GetFullPath(output.Directory) };
        if (File.Exists(output.Directory)) throw new ArgumentException("Output must be a directory.");
        if (configPath != null && Path.GetFullPath(configPath).Equals(Path.Combine(output.Directory, "config.json"),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) && !output.Resume)
            throw new ArgumentException("Choose a different output directory to avoid replacing the input config, or use --resume.");

        var options = ValidateScene(scene, image, job.Backend, output.Directory);
        if (options.Web is { Galaxy: { } galaxy } web && time == new TimelineConfig(time.Duration, time.Fps))
            time = time with { EndStep = galaxy.Birth(web.Resolution) + web.Resolution/5 };
        if (options.Web != null && time.StartStep == null && time.EndStep == null && time.StepKeys == null)
        {
            // Use the filament-rich interval for an unspecified range. Preserve
            // the usual physical endpoints for one-sided scale overrides.
            if (time.StartScale == null && time.EndScale == null)
                time = time with { StartScale = 0.32, EndScale = 1.10 };
            time = time with { Progression = time.Progression ?? "linear" };
        }
        var view = options.WebCamera();
        job = job with
        {
            Simulation = SceneConfig.From(options.Model, options.Web, options.UseGpu),
            Timeline = time,
            Render = ImageConfig.From(image.Width, image.Height, options.Exposure, image.Hud,
                options.Web == null ? new Camera() : view, options.Depth, options.Color, options.ParticleSize, options.Appearance),
            Camera = camera, Output = output
        };
        return new(job, options, dryRun, overwrite, preview);
    }

    // Use the same preset defaults and numeric limits as the interactive app.
    static Options ValidateScene(SceneConfig s, ImageConfig r, string backend, string directory)
    {
        List<string> args = ["--mode", s.Mode, "--backend", backend, "--size", $"{r.Width}x{r.Height}", "--out", directory];
        void Add(string name, object? value)
        {
            if (value == null) return;
            string text = Convert.ToString(value, CultureInfo.InvariantCulture)!;
            if (text.StartsWith("--")) throw new ArgumentException($"Invalid value for {name}.");
            args.Add(name);
            args.Add(text);
        }
        Add("--seed", s.Seed);
        Add("--n", s.Particles);
        Add("--exposure", r.Exposure);
        Add("--palette", r.Palette ?? (s.Mode is "web" or "galaxy" ? WebAppearance.Movie.Name : null));
        Add("--sharpness", r.Sharpness);
        Add("--glow", r.Glow);
        Add("--highlights", r.Highlights);
        Add("--temporal-smoothing", r.TemporalSmoothing);
        args.Add(r.Hud ? "--hud" : "--no-hud");
        if (s.Mode is "web" or "galaxy")
        {
            if (s.Preset != null || s.Compute == "cpu" || s.Solver != null || s.Dt != null || s.Theta != null
                || s.Epsilon != null || s.Workers != null || r.ParticleSize != null || r.Color != null)
                throw new ArgumentException("Cloud settings do not apply to Cosmic Web. Web uses GPU mesh gravity.");
            Add("--layout", s.Layout);
            Add("--mesh", s.GravityMesh);
            Add("--field", s.InitialField);
            Add("--contrast", s.InitialContrast);
            Add("--resolution", s.StepsToOne);
            Add("--slice-mode", r.View);
            Add("--radius", r.Radius);
            Add("--shell-radius", r.ShellRadius);
            Add("--shell-thickness", r.ShellThickness);
            Add("--filament-emphasis", r.FilamentEmphasis);
            Add("--slice", r.Slice);
            Add("--depth", r.Depth);
        }
        else
        {
            if (s.Layout != null || s.GravityMesh != null || s.InitialField != null || s.InitialContrast != null
                || s.StepsToOne != null || r.View != null || r.Radius != null || r.Slice != null || r.Depth != null
                || r.ShellRadius != null || r.ShellThickness != null || r.FilamentEmphasis != null)
                throw new ArgumentException("Web settings require --mode web.");
            Add("--preset", s.Preset);
            Add("--solver", s.Solver);
            Add("--theta", s.Theta);
            Add("--dt", s.Dt);
            Add("--epsilon", s.Epsilon);
            Add("--workers", s.Workers);
            Add("--color", r.Color);
            Add("--particle-size", r.ParticleSize);
        }
        Add("--compute", s.Compute);
        return Options.Parse(args.ToArray(), s.Galaxy);
    }
}
