using GravityCloud.Cli;
using System.Numerics;
using System.Text.Json;
using NUnit.Framework;

namespace GravityCloud.Tests;

[TestFixture]
[SetCulture("en-US")]
public sealed class RenderTests
{
    string root = "";
    string JobPath => Path.Combine(root, "scene.json");
    string Folder => Path.Combine(root, "frames");

    [SetUp]
    public void Start() => root = Directory.CreateTempSubdirectory("gravity-film-").FullName;

    [TearDown]
    public void Clean() => Directory.Delete(root, true);

    RenderRequest Job(params string[] args) => RenderRequest.Parse(["render", "--out", Folder, ..args]);

    [TestCase("web", 512_000_000)]
    [TestCase("galaxy", 512_000_000)]
    [TestCase("web", WebSettings.Billion)]
    [TestCase("galaxy", WebSettings.Billion)]
    public void LargestGlassJobRoundTripsWithBoundedUpload(string mode, int count)
    {
        var job = Job("--mode", mode, "--n", count.ToString(), "--dry-run");
        File.WriteAllText(JobPath, job.Config.Serialize());
        var web = Job("--config", JobPath).Options.Web!;
        Assert.That(web.Count, Is.EqualTo(count));
        Assert.That(web.Glass, Is.True);
        Assert.That(web.UploadCount, Is.EqualTo(500_000));
        Assert.That(web.Galaxy != null, Is.EqualTo(mode == "galaxy"));
        Assert.Throws<ArgumentException>(() => Job("--config", JobPath, "--layout", "lattice"));
        Assert.Throws<ArgumentException>(() => Job("--config", JobPath, "--n", "512000001"));
        Assert.Throws<ArgumentException>(() => Job("--config", JobPath, "--n", "1000000001"));
    }

    [TestCase("web")]
    [TestCase("galaxy")]
    public void WebAppearanceRoundTripsAndSupportsCommandLineOverrides(string mode)
    {
        Assert.That(Job("--mode",mode).Options.Appearance, Is.EqualTo(WebAppearance.Movie));
        Assert.That(Options.Parse(["--mode",mode]).Appearance, Is.EqualTo(WebAppearance.Live));
        var job = Job("--mode",mode, "--palette","density","--glow","0.1",
            "--sharpness","0.76","--temporal-smoothing","0.25");
        Assert.That(job.Options.Appearance, Is.EqualTo(new WebAppearance(WebPalette.Density,.76f,.1f,.25f)));
        File.WriteAllText(JobPath, job.Config.Serialize());
        var copy = Job("--config",JobPath,"--palette","velocity","--glow","0.4");
        Assert.That(copy.Options.Appearance, Is.EqualTo(job.Options.Appearance with { Palette = WebPalette.Velocity, Glow = .4f }));
        var classic = Job("--config",JobPath,"--palette","classic");
        Assert.That(classic.Config.Render.Sharpness, Is.Null);
        Assert.That(classic.Config.Render.Glow, Is.Null);
        Assert.That(classic.Config.Render.Highlights, Is.Null);
        Assert.That(classic.Config.Render.TemporalSmoothing, Is.EqualTo(.25f));
    }

    [Test]
    public void TemporalSmoothingOnlyWarmsUpTheFrameImmediatelyBeforeAGap()
    {
        var indices = new[] {0, 1, 4, 5, 9};
        Assert.That(Cli.Program.Samples(indices, true), Is.EqualTo(new[] {
            (0,true), (1,true), (3,false), (4,true), (5,true), (8,false), (9,true) }));
        Assert.That(Cli.Program.Samples([6], true), Is.EqualTo(new[] {(5,false), (6,true)}));
        Assert.That(Cli.Program.Samples(indices, false), Is.EqualTo(indices.Select(i => (i,true))));
    }

    [Test]
    public void WebDefaultsMatchViewerAndUseLinearFilamentInterval()
    {
        var job = Job("--mode", "web", "--duration", "1", "--fps", "3");
        var web = job.Options.Web!;
        Assert.That(web, Is.EqualTo(new WebSettings(8000000, 42, 0.060, 512, true, 128, 64)));
        Assert.That(job.Config.Render.View, Is.EqualTo("fixed"));
        Assert.That(job.Config.Render.Depth, Is.EqualTo(0.14f));
        Assert.That(job.Config.Render.Exposure, Is.EqualTo(1.15f));
        Assert.That(Job().Config.Render.Exposure, Is.EqualTo(1f));
        var t = new Timeline(job);
        Assert.That(web.Scale(t.FirstStep), Is.EqualTo(0.32).Within(1e-10));
        Assert.That(web.Scale(t.Sample(1).Step), Is.EqualTo(0.71).Within(1e-10));
        Assert.That(web.Scale(t.LastStep), Is.EqualTo(1.10).Within(1e-10));

        File.WriteAllText(JobPath, """{"simulation":{"mode":"web"},"render":{"exposure":1,"view":"volume"}}""");
        var custom = Job("--config", JobPath, "--end-step", "42");
        Assert.That(custom.Config.Render.Exposure, Is.EqualTo(1f));
        Assert.That(custom.Options.View, Is.EqualTo(WebView.Volume));
        Assert.That(new Timeline(custom).LastStep, Is.EqualTo(42));
    }

    [Test]
    public void WebTimingUsesBothEndpointsAndFractionalFrames()
    {
        var job = Job("--mode", "web", "--preview-frames", "1799,0,1,1", "--steps-to-one", "2048",
            "--start-scale", "0.025", "--end-scale", "1", "--progression", "logarithmic");
        Assert.That(job.Preview, Is.EqualTo(new[] { 0,1,1799 }));
        var t = new Timeline(job);
        Assert.That(t.Count, Is.EqualTo(1800));
        Assert.That(t.Sample(0), Is.EqualTo((0d, 0d)));
        Assert.That(t.Sample(1).Step, Is.EqualTo(2048.0/1799).Within(1e-10));
        Assert.That(t.Sample(1799), Is.EqualTo((30d, 2048d)));

        var linear = new Timeline(Job("--mode", "web", "--start-scale", "0.5",
            "--end-scale", "1.5", "--duration", "1", "--fps", "3", "--progression", "linear"));
        Assert.That(linear.Sample(1).Step, Is.EqualTo(512));
        Assert.That(linear.Sample(2).Step, Is.GreaterThan(512));
        var still = new Timeline(Job("--mode", "web", "--start-scale", "1"));
        Assert.That(still.Sample(123).Step, Is.EqualTo(still.Sample(0).Step));
    }

    [Test]
    public void JsonOverridesAndDryRunRequireNoGraphicsOrFiles()
    {
        File.WriteAllText(JobPath, """
        {"simulation":{"preset":"rotating","particles":1024,"dt":0.001},
         "timeline":{"duration":2,"fps":10,"startTime":0.1,"endTime":0.8},
         "render":{"width":1280,"height":720},
         "camera":{"keyframes":[{"time":0},{"time":2,"target":[0,1,0],"zoom":2,"yaw":90,"exposure":2}]}}
        """);
        var shorter = Job("--duration", "1", "--config", JobPath, "--end-step", "42");
        Assert.That(new Timeline(shorter).LastStep, Is.EqualTo(42));
        Assert.That(new CameraPath(shorter, 1).Apply(1), Is.EqualTo(2));
        var job = Job("--size", "1920x1080", "--fps", "5", "--config", JobPath, "--dry-run");
        Assert.That(job.Options.Width, Is.EqualTo(1920));
        Assert.That(job.Options.Model.Preset, Is.EqualTo("rotating"));
        var t = new Timeline(job);
        Assert.That(t.Count, Is.EqualTo(10));
        Assert.That(t.Sample(0).Step, Is.EqualTo(100));
        Assert.That(t.Sample(9).Step, Is.EqualTo(800));
        var camera = new CameraPath(job, t.Duration);
        Assert.That(camera.Apply(1), Is.EqualTo(1.5));
        Assert.That(camera.Camera.Pivot.Y, Is.EqualTo(0.5));
        Assert.That(camera.Camera.Forward.X, Is.EqualTo(-Math.Sqrt(0.5)).Within(1e-5));
        camera.Apply(2);
        Assert.That(camera.Camera.Distance, Is.EqualTo(1.55f));
        Cli.Program.Run(job, default);
        Assert.That(Directory.Exists(Folder), Is.False);
    }

    [Test]
    public void ConstantOrbitContinuesAcrossSmoothKeysAndSupportsSparsePreviews()
    {
        File.WriteAllText(JobPath, """
        {"simulation":{"mode":"web"},"timeline":{"duration":8},
         "camera":{"orbitDegrees":-360,"keyframes":[
           {"time":0,"yaw":80,"pitch":-3,"exposure":1},
           {"time":4,"yaw":80,"pitch":-3,"exposure":2,"zoom":2},
           {"time":8,"yaw":80,"pitch":-3,"exposure":1}]}}
        """);
        var path = new CameraPath(Job("--config", JobPath), 8);
        foreach (float time in new[] { 0, 3.9f, 4, 4.1f, 8, 1, 4 })
        {
            path.Apply(time);
            var pose = Camera.Web().Rotation *
                Quaternion.CreateFromYawPitchRoll((80 - 45*time) * MathF.PI/180, -3 * MathF.PI/180, 0);
            var expected = Vector3.Transform(-Vector3.UnitZ, pose);
            Assert.That(Vector3.Distance(path.Camera.Forward, expected), Is.LessThan(1e-5f));
        }
        Assert.That(path.Apply(1), Is.EqualTo(1.15625f));
        path.Apply(4);
        Assert.That(path.Camera.Distance, Is.EqualTo(Camera.Web().Distance/2).Within(1e-6f));
        Assert.That(Job("--config", JobPath, "--camera", "static").Config.Camera.OrbitDegrees, Is.Null);
        var custom = new CameraPath(Job("--orbit-degrees", "-180", "--camera", "orbit"), 8);
        custom.Apply(4);
        Assert.That(custom.Camera.Forward.X, Is.EqualTo(1).Within(1e-6));
        Assert.Throws<ArgumentException>(() => new CameraPath(Job("--orbit-degrees", "NaN"), 8));
    }

    [TestCase((int)WebView.Fixed)]
    [TestCase((int)WebView.Volume)]
    [TestCase((int)WebView.Follow)]
    [TestCase((int)WebView.Shell)]
    public void ExportRecoversCameraIncludingPannedFixedPlane(int view)
    {
        var c = Camera.Web(0.65f, (WebView)view, 0.9f);
        c.Shell = new(0.61f, 0.12f, 0.37f);
        c.Apply(new(0,"orbit",Dx:0.21f,Dy:0.08f),1.6f,[]);
        c.Apply(new(0,"pan",Dx:0.1f),1.6f,[]);
        c.Apply(new(0,"dolly",Amount:2),1.6f,[]);
        var opts = Options.Parse(["--mode", "web"]);
        var config = new RenderConfig
        {
            Camera = CameraConfig.From(c),
            Simulation = SceneConfig.From(opts.Model, opts.Web, false),
            Render = ImageConfig.From(1024, 640, 1.3f, false, c, 0.3f, 0, 1)
        };
        File.WriteAllText(JobPath, config.Serialize());
        var job = Job("--config", JobPath);
        var path = new CameraPath(job, 30);
        Assert.That(path.Apply(15), Is.EqualTo(1.3f));
        Assert.That(path.Camera.Pivot, Is.EqualTo(c.Pivot));
        Assert.That(path.Camera.Distance, Is.EqualTo(c.Distance));
        if (c.View == WebView.Shell) Assert.That(path.Camera.Shell, Is.EqualTo(c.Shell));
        else Assert.That(path.Camera.Radius, Is.EqualTo(c.Radius));
        Assert.That(Vector3.Distance(path.Camera.Forward, c.Forward), Is.LessThan(1e-6));
        Assert.That(path.Camera.PlaneOffset, Is.EqualTo(c.PlaneOffset).Within(1e-6));
        Assert.That(path.Camera.View, Is.EqualTo(c.View));
        if (c.View is WebView.Fixed or WebView.Follow)
            Assert.That(Vector3.Distance(path.Camera.SliceNormal, c.SliceNormal), Is.LessThan(1e-6));
    }

    [Test]
    public void ShellControlsRoundTripAndAnimateIndependently()
    {
        var defaults = Job("--mode", "web", "--view", "shell");
        Assert.That(defaults.Options.Shell, Is.EqualTo(ShellSettings.Default));
        var args = new[] { "--mode", "web", "--shell-radius", "0.72", "--shell-thickness", "0.1",
            "--filament-emphasis", "0.4" };
        var viewer = Options.Parse(args);
        var job = Job(args);
        Assert.That(viewer.View, Is.EqualTo(WebView.Shell));
        Assert.That(job.Options.WebCamera().Shell, Is.EqualTo(viewer.WebCamera().Shell));
        Assert.That(job.Config.Render.ShellRadius, Is.EqualTo(0.72f));
        Assert.That(job.Config.Render.ShellThickness, Is.EqualTo(0.1f));
        Assert.That(job.Config.Render.FilamentEmphasis, Is.EqualTo(0.4f));
        File.WriteAllText(JobPath, (job.Config with
        {
            Camera = new(Keyframes: [new(0), new(30, Yaw: 90, ShellRadius: 1, ShellThickness: 0.2f, FilamentEmphasis: 0)])
        }).Serialize());
        var path = new CameraPath(Job("--config", JobPath, "--shell-radius", "0.6"), 30);
        path.Apply(15);
        Assert.That(path.Camera.Shell, Is.EqualTo(new ShellSettings(0.8f, 0.15f, 0.2f)));
        path.Apply(30);
        Assert.That(path.Camera.Shell, Is.EqualTo(new ShellSettings(1, 0.2f, 0)));
        File.WriteAllText(JobPath, defaults.Config.Serialize());
        Assert.That(Job("--config", JobPath, "--view", "fixed").Options.View, Is.EqualTo(WebView.Fixed));
    }

    [TestCase("--palette adaptive")]
    [TestCase("--mode web --palette unknown")]
    [TestCase("--mode web --sharpness NaN")]
    [TestCase("--mode galaxy --glow 1.01")]
    [TestCase("--mode galaxy --palette classic --sharpness 0.3")]
    [TestCase("--mode web --temporal-smoothing -0.01")]
    [TestCase("--mode web --view shell --shell-radius NaN")]
    [TestCase("--mode web --shell-radius 1.26")]
    [TestCase("--mode web --shell-thickness 0")]
    [TestCase("--mode web --shell-thickness 0.31")]
    [TestCase("--mode web --filament-emphasis -1")]
    [TestCase("--mode web --filament-emphasis 1.01")]
    [TestCase("--mode web --view follow --shell-radius 0.8")]
    [TestCase("--mode web --view shell --radius 0.8")]
    [TestCase("--shell-radius 0.8")]
    [TestCase("--mode web --start-time 1")]
    [TestCase("--mode web --start-scale 0.01")]
    [TestCase("--mode web --compute cpu")]
    [TestCase("--start-step 10 --end-step 5")]
    [TestCase("--preview-frames 1800")]
    [TestCase("--end-step 1 --end-time 0.5")]
    [TestCase("--camera unknown")]
    [TestCase("--overwrite --resume")]
    [TestCase("--fps 0")]
    [TestCase("--duration -1")]
    public void RejectsBadArguments(string args)
    {
        Assert.Throws<ArgumentException>(() => Cli.Program.Run(Job(["--dry-run", ..args.Split(' ')]), default));
        Assert.That(Directory.Exists(Folder), Is.False);
    }

    [Test]
    public void StrictConfigAndCameraValidation()
    {
        File.WriteAllText(JobPath, """{"render":{"hight":720}}""");
        Assert.Throws<JsonException>(() => Job("--config", JobPath));
        File.WriteAllText(JobPath, """{"camera":{"keyframes":[{"time":2},{"time":1}]}}""");
        Assert.Throws<ArgumentException>(() => new CameraPath(Job("--config", JobPath), 3));
        File.WriteAllText(JobPath, """{"camera":{"keyframes":[{"time":0,"shellThickness":0.2}]}}""");
        Assert.Throws<ArgumentException>(() => new CameraPath(Job("--config", JobPath), 3));
        File.WriteAllText(JobPath, """{"camera":{"keyframes":[{"time":0,"shellRadius":0}]}}""");
        Assert.Throws<ArgumentException>(() => new CameraPath(Job("--config", JobPath, "--mode", "web", "--view", "shell"), 3));
    }

    [Test]
    public void LargeGlassResumeRejectsEarlierParticleOrdering()
    {
        var job = Job("--mode","web","--n","16000000","--duration","1","--fps","2");
        var timeline = new Timeline(job);
        using (var files = new Sequence(job,timeline,"direct3d12")) files.Save("preview");
        var resume = Job("--config",Path.Combine(Folder,"config.json"),"--resume");
        using (var files = new Sequence(resume,timeline,"direct3d12")) files.Save("preview");
        string path = Path.Combine(Folder,"manifest.json");
        var manifest = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
        var old = (job.Config with { Output = new(), Backend = "direct3d12" }).Serialize();
        manifest["fingerprint"] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(old)));
        File.WriteAllText(path,manifest.ToJsonString());
        Assert.Throws<IOException>(() => new Sequence(resume,timeline,"direct3d12"));
    }

    [Test]
    public void ResumeVerifiesContentSettingsAndAtomicPublication()
    {
        var job = Job("--duration", "1", "--fps", "3", "--preview-frames", "1");
        var t = new Timeline(job);
        using (var files = new Sequence(job, t, "vulkan"))
        {
            files.Write(1, file => File.WriteAllText(file, "good"));
            Assert.Throws<IOException>(() => files.Write(2, file =>
            {
                File.WriteAllText(file, "partial");
                throw new IOException("test");
            }));
            files.Save("cancelled");
        }
        Assert.That(Directory.GetFiles(Folder, "*.tmp"), Is.Empty);
        Assert.That(File.Exists(Path.Combine(Folder,"frame-000002.png")), Is.False);
        Assert.Throws<IOException>(() => new Sequence(job, t, "vulkan"));
        var resumed = Job("--config", Path.Combine(Folder, "config.json"), "--resume");
        Assert.Throws<IOException>(() => new Sequence(resumed, t, "direct3d12"));
        Assert.Throws<IOException>(() => new Sequence(Job("--seed", "4", "--resume"), t, "vulkan"));
        using var run = new Sequence(resumed, t, "vulkan");
        Assert.That(run.Verified(1), Is.True);
        Assert.That(run.Verified(0), Is.False);
        File.WriteAllText(Path.Combine(Folder, "frame-000001.png"), "changed");
        Assert.That(run.Verified(1), Is.False);
    }

    [TestCase("cloud", null)]
    [TestCase("web", "fixed")]
    [TestCase("web", "shell")]
    [TestCase("web", "shell", "1")]
    [NonParallelizable, Explicit("Requires a working SDL video driver and GPU")]
    public void GpuRenderReplayReproducesFractionalSamples(string mode, string? view, string? smoothing = null)
    {
        string[] scene = view != null
            ? ["--n","262144","--mesh","128","--field","64","--layout","lattice","--steps-to-one","256","--view",view]
            : ["--n","1024","--dt","0.01"];
        string[] args = ["--mode",mode, ..scene, "--size","345x233", "--duration","1","--fps","7",
            "--end-step","3","--backend",Environment.GetEnvironmentVariable("GRAVITY_TEST_BACKEND") ?? "auto"];
        if (smoothing != null) args = [..args,"--temporal-smoothing",smoothing];
        Cli.Program.Run(Job(args), default);
        string file = Path.Combine(Folder,"frame-000003.png");
        using var original = SkiaSharp.SKBitmap.Decode(file);
        int Difference(string other)
        {
            using var bitmap = SkiaSharp.SKBitmap.Decode(other);
            Assert.That(bitmap.Info, Is.EqualTo(original.Info));
            return original.Bytes.Zip(bitmap.Bytes, (a,b) => Math.Abs(a-b)).Max();
        }
        int tolerance = mode == "web" ? 0 : 1;
        // The intermediate sample must differ from *both* neighboring solves.
        Assert.That(Difference(Path.Combine(Folder,"frame-000002.png")), Is.GreaterThan(tolerance));
        Assert.That(Difference(Path.Combine(Folder,"frame-000004.png")), Is.GreaterThan(tolerance));
        File.WriteAllText(file,"truncated");
        Cli.Program.Run(Job([..args, "--resume"]), default);
        // The cloud blends into a floating-point target. GPU replays can differ
        // by one quantization level. Web histogram accumulation uses integers.
        Assert.That(Difference(file), Is.LessThanOrEqualTo(tolerance));
        Assert.That(Directory.GetFiles(Folder, "*.png"), Has.Length.EqualTo(7));
    }

    [Test, NonParallelizable, Explicit("Requires a working SDL video driver and GPU")]
    public unsafe void GpuRenderAppearanceAndTemporalHistoryAreIndependentOfDynamics()
    {
        var job = Job("--mode","web","--n","262144","--layout","lattice","--view","shell",
            "--size","345x233","--backend",Environment.GetEnvironmentVariable("GRAVITY_TEST_BACKEND") ?? "auto");
        Renderer.Check(SDL.SDL3.SDL_Init(SDL.SDL_InitFlags.SDL_INIT_VIDEO));
        try
        {
            using var renderer = new Renderer(null, job.Options, offline:true);
            using var web = renderer.CreateWeb(job.Options.Web!);
            var camera = job.Options.WebCamera();
            string path = Path.Combine(root,"look.png");
            byte[] Frame(WebAppearance look, float exposure)
            {
                web.Appearance = look;
                renderer.DrawWeb(web,0,camera,.2f,exposure,path);
                using var image = SkiaSharp.SKBitmap.Decode(path);
                return image.Bytes;
            }
            var movie = WebAppearance.Movie;
            var dark = Frame(movie,.25f);
            foreach (var palette in Enum.GetValues<WebPalette>().Except([WebPalette.Adaptive]))
                Assert.That(Frame(new(palette),.25f).SequenceEqual(dark), Is.False, palette.ToString());
            Assert.That(Frame(movie with { Sharpness = 1 },.25f).SequenceEqual(dark), Is.False);
            Assert.That(Frame(movie with { Glow = 0 },.25f).SequenceEqual(dark), Is.False);
            Assert.That(Frame(movie with { Highlights = 0 },32).SequenceEqual(Frame(movie,32)), Is.False);
            var bright = Frame(movie,3);
            var blend = movie with { TemporalSmoothing = 1 };
            Assert.That(Frame(blend,.25f).SequenceEqual(dark), Is.True);
            var mixed = Frame(blend,3);
            int maxError = 0;
            for (int i = 0; i < mixed.Length; i++)
                maxError = Math.Max(maxError, Math.Abs(2*mixed[i] - bright[i] - dark[i]));
            Assert.That(maxError, Is.LessThanOrEqualTo(2));
            Assert.That(web.Step, Is.Zero);
            web.Rewind();
            Assert.That(Frame(blend,.25f).SequenceEqual(dark), Is.True);
        }
        finally { SDL.SDL3.SDL_Quit(); }
    }

    [Test, NonParallelizable, Explicit("Requires a working SDL video driver and GPU")]
    public unsafe void GpuRenderDriftInterpolatesAcrossPeriodicBoundary()
    {
        var job = Job("--mode","web","--n","262144","--mesh","128","--field","64","--layout","lattice",
            "--size","480x300","--backend",Environment.GetEnvironmentVariable("GRAVITY_TEST_BACKEND") ?? "auto");
        Renderer.Check(SDL.SDL3.SDL_Init(SDL.SDL_InitFlags.SDL_INIT_VIDEO));
        try
        {
            using var renderer = new Renderer(null, job.Options, offline: true);
            using var web = renderer.CreateWeb(job.Options.Web!);
            int n = web.Settings.Count;
            // End at x=8 after drifting 16 cells from x=120 through the seam.
            var data = new Vector4[2*n];
            Array.Fill(data, new Vector4(8,64,64,1), 0, n);
            Array.Fill(data, new Vector4(16/(float)web.Settings.StepSize,0,0,0), n, n);
            web.Initialize(data);
            var cam = Camera.Web(view: WebView.Volume);
            cam.SetPose(new(1,0.5f,0.5f), Quaternion.Identity, cam.Distance, cam.ReferenceDistance);
            string path = Path.Combine(root,"seam.png");
            renderer.DrawWeb(web,0,cam,0.2f,1,path,rewindFraction:0.5f);
            using var bitmap = SkiaSharp.SKBitmap.Decode(path);
            Assert.That(bitmap.GetPixel(240,150).Red, Is.GreaterThan(200));
            Assert.That(bitmap.GetPixel(265,150).Red, Is.LessThan(20));
        }
        finally { SDL.SDL3.SDL_Quit(); }
    }
}
