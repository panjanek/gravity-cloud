using System.Numerics;
using GravityCloud.Cli;
using NUnit.Framework;

namespace GravityCloud.Tests;

[TestFixture, SetCulture("en-US")]
public class GalaxyTests
{
    static RenderRequest Request(params string[] args) =>
        RenderRequest.Parse(["render","--mode","galaxy","--out","renders/test-galaxy",..args]);

    [Test]
    public void GalaxyDefaultsCoverTheDiskAndKeepTheOriginalEpoch()
    {
        var job = Request();
        Assert.That(job.Config.Simulation.Mode, Is.EqualTo("galaxy"));
        Assert.That(job.Options.View, Is.EqualTo(WebView.Shell));
        var settings = job.Options.Web!;
        var g = settings.Galaxy!;
        Assert.That(g.SelectAt(512), Is.EqualTo(610));
        Assert.That(g.Birth(512), Is.EqualTo(706));
        Assert.That(g.Birth(1024), Is.EqualTo(1412));
        Assert.That(settings.Scale(512), Is.EqualTo(1));
        var t = new Timeline(job);
        Assert.That(t.FirstStep, Is.Zero);
        Assert.That(t.LastStep, Is.GreaterThan(g.Birth(settings.Resolution)));
        Assert.That(Options.Parse(["--mode", "web"]).Web!.Galaxy, Is.Null);
    }

    [Test]
    public void CoolingAndFineLightRoundTripAndRespectOverrides()
    {
        var defaults = Request().Options.Web!.Galaxy!;
        Assert.That(defaults.LocalDamping, Is.Zero);
        Assert.That(defaults.CoolAt(512), Is.EqualTo(738));
        var job = Request("--local-damping","2","--cooling-step","745","--cooling-ramp","21",
            "--limit-density","on","--fine-light","0.2","--highlights","0.45");
        string file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, job.Config.Serialize());
            var second = RenderRequest.Parse(["render","--config",file,"--cooling-step","760","--limit-density","off"]);
            Assert.That(second.Options.Web!.Galaxy, Is.EqualTo(job.Options.Web!.Galaxy! with
                { CoolingStep = 760, LimitDensity = false }));
            Assert.That(second.Options.Web.Galaxy!.FineLight, Is.EqualTo(.2f));
            Assert.That(second.Options.Web.Galaxy.LocalDamping, Is.EqualTo(2));
            Assert.That(second.Options.Web.Galaxy.CoolingRamp, Is.EqualTo(21));
            Assert.That(second.Options.Appearance.Highlights, Is.EqualTo(.45f));
        }
        finally { File.Delete(file); }
    }

    [TestCase(256)]
    [TestCase(512)]
    [TestCase(2048)]
    public void CoolingRampsInExpansionTime(int resolution)
    {
        var g = new GalaxySettings(LocalDamping: 2);
        int start = g.CoolAt(resolution);
        Assert.That(start, Is.EqualTo(738*resolution/512));
        Assert.That(g.CoolingRate(start-1, resolution), Is.Zero);
        Assert.That(g.CoolingRate(start, resolution), Is.Zero);
        Assert.That(g.CoolingRate(start+8*resolution/512, resolution), Is.EqualTo(1));
        Assert.That(g.CoolingRate(start+16*resolution/512, resolution), Is.EqualTo(2));
        Assert.That((g with { CoolingRamp = 0 }).CoolingRate(start, resolution), Is.EqualTo(2));
    }

    [TestCase("--fine-light", "1.1")]
    [TestCase("--highlights", "-1")]
    [TestCase("--local-damping", "NaN")]
    [TestCase("--local-damping", "5")]
    [TestCase("--cooling-step", "705")]
    [TestCase("--cooling-ramp", "-1")]
    [TestCase("--limit-density", "sometimes")]
    public void RejectsInvalidCoolingOrLighting(string key, string value)
    {
        Assert.Throws<ArgumentException>(() => Request(key,value));
    }

    [Test]
    public void DiskOptionsRoundTripAndCanBeOverridden()
    {
        string file = Path.GetTempFileName();
        try
        {
            var job = Request("--halo","3","--anchor","0.1,0.5,0.7","--birth-step","800",
                "--disk-spin","-1.1","--spin-steps","12","--disk-radius","4","--disk-thickness","0.04",
                "--disk-light","1.5","--web-light","0.2","--tracers","32768","--follow","off");
            File.WriteAllText(file,job.Config.Serialize());
            var second = RenderRequest.Parse(["render","--config",file,"--disk-tilt","68","--refine","off"]);
            var g = second.Options.Web!.Galaxy!;
            Assert.That(g.Halo, Is.EqualTo(3));
            Assert.That(g.Anchor, Is.EqualTo(new[]{.1f,.5f,.7f}));
            Assert.That(g.Tilt, Is.EqualTo(68));
            Assert.That(g.Refine || g.Follow, Is.False);
            Assert.That(g.Spin, Is.EqualTo(-1.1f));
            Assert.That(g.SpinSteps, Is.EqualTo(12));
            Assert.That(g.Tracers, Is.EqualTo(32768));
            Assert.That(g.Birth(512), Is.EqualTo(800));
        }
        finally { File.Delete(file); }
    }

    [TestCase(256)]
    [TestCase(512)]
    [TestCase(2048)]
    public void SpinStartsGentlyAndScalesWithResolution(int resolution)
    {
        var g = new GalaxySettings();
        int birth = g.Birth(resolution);
        float At(double elapsed) => g.SpinProgress(birth + elapsed * resolution / 512, resolution);
        Assert.That(At(-1), Is.Zero);
        Assert.That(At(0), Is.Zero);
        Assert.That(At(.1), Is.InRange(0.0001f, 0.001f));
        Assert.That(At(4.5), Is.EqualTo(.5f));
        Assert.That(At(9), Is.EqualTo(1));
        Assert.That(At(12), Is.EqualTo(1));
        Assert.That((g with { SpinSteps = 0 }).SpinProgress(birth+.001, resolution), Is.EqualTo(1));
    }

    [TestCase("--spin-steps -1")]
    [TestCase("--spin-steps 97")]
    [TestCase("--halo 0")]
    [TestCase("--disk-spin NaN")]
    [TestCase("--disk-radius -1")]
    [TestCase("--anchor 1,2,3")]
    [TestCase("--birth-step 50")]
    [TestCase("--web-light 1.01")]
    [TestCase("--tracers 0")]
    [TestCase("--view fixed")]
    [TestCase("--refine high")]
    public void RejectsBadSettings(string args) =>
        Assert.Throws<ArgumentException>(() => Request(args.Split(' ')));

    [Test]
    public void CameraTrackKeepsFractionalFramesContinuousAcrossSamplesAndResets()
    {
        var track = new HaloCameraTrack();
        track.Reset(new(127, 0, 0));
        track.Push(new(128, 1, 0));
        track.Push(new(129, 1, 1));
        var fractional = track.Sample(.9375f);
        var end = track.Sample(1);
        var incoming = end - track.Sample(.99f);
        track.Push(new(130, 0, 0));
        Assert.That(track.Sample(-.0625f), Is.EqualTo(fractional));
        Assert.That(Vector3.Distance(track.Sample(0), end), Is.LessThan(2e-5f));
        Assert.That(Vector3.Distance(track.Sample(.01f) - end, incoming), Is.LessThan(1e-4f));
        track.Reset(new(5, 6, 7));
        Assert.That(track.Sample(-.25f), Is.EqualTo(new Vector3(5, 6, 7)));
        Assert.That(track.Sample(.5f), Is.EqualTo(new Vector3(5, 6, 7)));
    }

    [Test]
    public void CameraTrackFollowsUnwrappedDriftAndRejectsOscillation()
    {
        var track = new HaloCameraTrack();
        track.Reset(new(100, 0, 0));
        for (int i = 1; i <= 80; i++)
            track.Push(new(100 + i, i % 2 == 0 ? 1 : -1, 0));
        for (int i = 0; i <= 10; i++)
        {
            float u = i * .1f;
            var p = track.Sample(u);
            Assert.That(p.X, Is.EqualTo(179 + u).Within(.001));
            Assert.That(MathF.Abs(p.Y), Is.LessThan(.1f));
        }
    }

    [Test]
    public void HaloFinderRespectsRankAndPeriodicBoundaries()
    {
        var points = Enumerable.Repeat(new Vector4(127.9f,10,10,0),100)
            .Concat(Enumerable.Repeat(new Vector4(.1f,10,10,0),100))
            .Concat(Enumerable.Repeat(new Vector4(60,40,40,0),150)).ToArray();
        var peak = Halo.Select(points,128,new());
        var c = Halo.Locate(points,peak,128);
        Assert.That(Halo.Wrap(c-new Vector3(0,10,10),128).Length(), Is.LessThan(.001));
        Assert.That(Halo.Select(points,128,new(Halo:2)).X, Is.EqualTo(60.5f));
        Assert.That(Halo.Select(points,128,new(Anchor:[.46f,.31f,.31f])).X, Is.EqualTo(60.5f));
    }

    [Test]
    public void DiskIsReproducibleAndSpinReversesWithoutChangingTheHalo()
    {
        var settings = new WebSettings(1024,73,Galaxy:new(Tracers:4096,Tilt:0));
        var state = new Vector4[settings.Count*2];
        var original = state.ToArray();
        var a = Halo.Disk(settings, Vector3.Zero, state);
        var b = Halo.Disk(settings with {Galaxy=settings.Galaxy! with {Spin=-1}},Vector3.Zero,state);
        Assert.That(Halo.Disk(settings,Vector3.Zero,state), Is.EqualTo(a));
        Assert.That(state,Is.EqualTo(original));
        var light = a.Take(settings.Galaxy!.Tracers).Select(p => p.W).ToArray();
        Assert.That(light, Has.All.InRange(0f,1f));
        Assert.That(light.Any(v => v is > 0 and < .1f), Is.True);
        Assert.That(light.Any(v => v == 1), Is.True);
        float Momentum(Vector4[] disk)
        {
            float sum = 0;
            for (int i = 0; i < 4096; i++)
            {
                var r = Halo.Wrap(disk[i].AsVector3(),128);
                sum += Vector3.Cross(r,disk[4096+i].AsVector3()).Z;
            }
            return sum;
        }
        Assert.That(Momentum(a), Is.Positive);
        Assert.That(Momentum(b), Is.Negative);
    }

    [Test]
    public void HaloModeDefaultsAndOlderTracerJobs()
    {
        Assert.That(Request().Options.Web!.Galaxy!.RotateHalo, Is.True);
        Assert.That(Options.Parse(["--mode","galaxy","--disk-spin","-1"]).Web!.Galaxy!.RotateHalo, Is.True);
        Assert.That(Request("--tracers","32768").Options.Web!.Galaxy!.RotateHalo, Is.False);
        Assert.That(Request("--rotation-source","tracers").Options.Web!.Galaxy!.RotateHalo, Is.False);
        Assert.That(Request("--rotation-source","halo","--tracers","32768").Options.Web!.Galaxy!.RotateHalo, Is.True);
        var old = System.Text.Json.JsonSerializer.Deserialize<GalaxySettings>("""{"tracers":393216}""", RenderConfig.Json);
        Assert.That(old!.RotateHalo, Is.False);
        Assert.Throws<ArgumentException>(() => Request("--rotation-source","unknown"));
    }

    [TestCase(128)]
    [TestCase(256)]
    public void HaloSpinIsLocalPreservesMomentumAndDoesNotMoveParticles(int mesh)
    {
        const int n = 1024;
        var settings = new WebSettings(n,42,Mesh:mesh,Galaxy:new(RotationSource:"halo",Tilt:0));
        float unit = mesh / 128f;
        var random = new Random(555);
        var state = new Vector4[2*n];
        for (int i = 0; i < n; i++)
        {
            // Asymmetric matter on both sides of the periodic seam plus a distant group.
            state[i] = new(unit * (i < n-200 ? 126+4*random.NextSingle() : 65) % mesh,
                unit * (3*random.NextSingle()),unit*random.NextSingle(), 2);
            state[n+i] = new(1+random.NextSingle(), -.5f*random.NextSingle(), .6f, 0);
        }
        foreach (float spin in new float[] {1, -1, 0})
        {
            var next = state.ToArray();
            Halo.SpinHalo(settings with {Galaxy=settings.Galaxy! with {Spin=spin}},Vector3.Zero,next);
            Assert.That(next.AsSpan(0,n).SequenceEqual(state.AsSpan(0,n)), Is.True);
            Assert.That(next.AsSpan(2*n-200).SequenceEqual(state.AsSpan(2*n-200)), Is.True);
            if (spin == 0) Assert.That(next.AsSpan().SequenceEqual(state), Is.True);
            Vector3 impulse = default;
            float torque = 0, total = 0;
            for (int i = 0; i < n; i++)
            {
                var delta = (next[n+i]-state[n+i]).AsVector3();
                impulse += delta;
                total += delta.Length();
                torque += Vector3.Cross(Halo.Wrap(state[i].AsVector3(),mesh), delta).Z;
            }
            Assert.That(impulse.Length(), Is.LessThanOrEqualTo(1e-5f*total));
            if (spin != 0) Assert.That(torque*spin, Is.Positive);
        }
    }

    [Test, NonParallelizable, Explicit("Requires a working SDL video driver and GPU")]
    public unsafe void GpuGalaxyCoolingIsLocalAndFineLightDoesNotAffectMotion()
    {
        Renderer.Check(SDL.SDL3.SDL_Init(SDL.SDL_InitFlags.SDL_INIT_VIDEO));
        string path = Path.Combine(TestContext.CurrentContext.WorkDirectory, "test-cooling.png");
        try
        {
            var o = Request("--steps-to-one","256","--birth-step","50","--cooling-step","51",
                "--cooling-ramp","0","--disk-spin","0","--n","262144","--layout","lattice",
                "--size","320x180","--backend", Environment.GetEnvironmentVariable("GRAVITY_TEST_BACKEND") ?? "auto").Options;
            using var renderer = new Renderer(null,o,offline:true);
            using var web = renderer.CreateWeb(o.Web!);
            // A small dense core in a uniform lattice. Avoid collapsing the
            // whole box onto one mesh site, which violates the drift limit.
            int n = web.Settings.Count;
            const int core = 128;
            var seed = new Vector4[2*n];
            for (int i = 0; i < n; i++)
            {
                seed[i] = new(1+2*(i%64),1+2*(i/64%64),1+2*(i/4096),1);
                if (i >= core) continue;
                seed[i] = new(64,64,64,1);
                seed[n+i] = new(0,i%2 == 0 ? .02f : -.02f,0,0);
            }
            web.Initialize(seed);
            var g = web.Settings.Galaxy!;
            var camera = o.WebCamera();
            byte[] Frame()
            {
                renderer.DrawWeb(web,0,camera,o.Depth,1f,path);
                return File.ReadAllBytes(path);
            }
            Vector4[] FirstTick()
            {
                web.AdvanceGalaxy(51+web.Tick, default);
                var result = new Vector4[n];
                web.ReadVelocities(result);
                return result;
            }
            web.AdvanceTo(51);
            var lit = Frame();
            Assert.That(web.ChangeGalaxy(g with { FineLight = 0 }), Is.False);
            Assert.That(Frame().SequenceEqual(lit), Is.False);
            var baseline = FirstTick();
            web.Rewind();
            web.AdvanceTo(51);
            var strong = g with { LocalDamping = 2 };
            Assert.That(web.ChangeGalaxy(strong), Is.False);
            Assert.That(Frame().SequenceEqual(lit), Is.True);
            var cooled = FirstTick();
            Assert.That(cooled.AsSpan(3*n/4).SequenceEqual(baseline.AsSpan(3*n/4)), Is.True);
            Assert.That(cooled.AsSpan(0,core).SequenceEqual(baseline.AsSpan(0,core)), Is.False);
            web.Rewind();
            web.AdvanceTo(51);
            Assert.That(FirstTick().AsSpan().SequenceEqual(cooled), Is.True,
                "Rendering the fine mesh must not change any subsequent kick.");
            Assert.That(web.ChangeGalaxy(strong with { LimitDensity = true }), Is.True);
            web.AdvanceTo(51);
            Assert.That(FirstTick().AsSpan(0,core).SequenceEqual(baseline.AsSpan(0,core)), Is.True);
        }
        finally { File.Delete(path); SDL.SDL3.SDL_Quit(); }
    }

    [Test, NonParallelizable, Explicit("Requires a working SDL video driver and GPU")]
    public unsafe void GpuGalaxyHaloChangesMotionOnlyAfterTheSpinStep()
    {
        Renderer.Check(SDL.SDL3.SDL_Init(SDL.SDL_InitFlags.SDL_INIT_VIDEO));
        try
        {
            var o = Request("--rotation-source","halo","--steps-to-one","256","--birth-step","50",
                "--n","262144","--layout","lattice","--size","320x180","--refine","off",
                "--backend",Environment.GetEnvironmentVariable("GRAVITY_TEST_BACKEND") ?? "auto").Options;
            using var renderer = new Renderer(null,o,offline:true);
            using var web = renderer.CreateWeb(o.Web!);
            Vector4[] Sample(int step)
            {
                web.AdvanceTo(step);
                var data = new Vector4[web.Settings.Count];
                web.ReadPositions(data);
                return data;
            }
            var before = Sample(50);
            Assert.That(web.RotationActive,Is.False);
            var first = Sample(52);
            Assert.That(web.RotationActive && !web.DiskActive, Is.True);
            web.Rewind();
            Assert.That(web.RotationActive,Is.False);
            Assert.That(Sample(52).AsSpan().SequenceEqual(first),Is.True);
            Assert.That(web.ChangeGalaxy(web.Settings.Galaxy! with { Spin = 0 }),Is.True);
            Assert.That(Sample(50).AsSpan().SequenceEqual(before),Is.True);
            Assert.That(Sample(52).AsSpan().SequenceEqual(first),Is.False);
        }
        finally { SDL.SDL3.SDL_Quit(); }
    }

    [TestCase(0)]
    [TestCase(9)]
    [NonParallelizable, Explicit("Requires a working SDL video driver and GPU")]
    public unsafe void GpuGalaxyFirstImpulseMatchesCpuAndConservesMomentum(int spinSteps)
    {
        Renderer.Check(SDL.SDL3.SDL_Init(SDL.SDL_InitFlags.SDL_INIT_VIDEO));
        try
        {
            var o = Request("--rotation-source","halo","--steps-to-one","256","--birth-step","50",
                "--spin-steps",spinSteps.ToString(),"--n","262144","--layout","lattice",
                "--size","320x180","--refine","off","--backend",
                Environment.GetEnvironmentVariable("GRAVITY_TEST_BACKEND") ?? "auto").Options;
            using var renderer = new Renderer(null,o,offline:true);
            using var web = renderer.CreateWeb(o.Web!);
            var settings = web.Settings;
            var g = settings.Galaxy!;
            int n = settings.Count;
            web.AdvanceTo(50);
            var state = new Vector4[2*n];
            web.ReadPositions(state.AsSpan(0,n));
            web.ReadVelocities(state.AsSpan(n));
            var reference = state.ToArray();
            Halo.SpinHalo(settings,web.HaloPosition!.Value*settings.Mesh,reference);
            // Cancel gravity by repeating the same first drift with zero spin.
            Vector4[] FirstDrift()
            {
                web.AdvanceGalaxy(50 + web.Tick,default);
                var v = new Vector4[n];
                web.ReadVelocities(v);
                return v;
            }
            float scale = g.SpinProgress(50 + web.Tick,256) * MathF.Exp((float)(-.5*settings.StepSize*web.Tick));
            var actual = FirstDrift();
            web.ChangeGalaxy(g with { Spin = 0 });
            web.AdvanceTo(50);
            var control = FirstDrift();
            double error = 0, power = 0, total = 0;
            Vector4 net = default;
            for (int i = 0; i < n; i++)
            {
                var expected = (reference[n+i] - state[n+i])*scale;
                var delta = actual[i] - control[i];
                error += (delta - expected).LengthSquared();
                power += expected.LengthSquared();
                net += delta;
                total += delta.Length();
            }
            TestContext.WriteLine($"Relative RMS {Math.Sqrt(error/power):G4}, net fraction {net.Length()/total:G4}");
            Assert.That(power, Is.Positive);
            Assert.That(Math.Sqrt(error/power), Is.LessThan(.001));
            Assert.That(net.Length()/total, Is.LessThan(.0001));
        }
        finally { SDL.SDL3.SDL_Quit(); }
    }

    [Test]
    public void ExportPreservesTheCurrentFractionalStep()
    {
        var job = Request();
        var config = job.Config with {Timeline = TimelineConfig.ForExport(722,722.5)};
        var t = new Timeline(job with {Config = config});
        Assert.That(t.Sample(t.Count-1).Step, Is.EqualTo(722.5));
        Assert.That(TimelineConfig.ForExport(722,722).EndStep, Is.EqualTo(722));
        Assert.That(TimelineConfig.ForExport(0,null), Is.EqualTo(new TimelineConfig()));
    }

    [Test]
    public void TimeRemappingIsMonotonicAndSamplesHolds()
    {
        var job = Request();
        Timeline Path(params StepKey[] keys) => new(job with {Config = job.Config with
            {Timeline = new(5,1,StepKeys:keys)}});
        var t = Path(new(0,0),new(2.5,500),new(5,500));
        Assert.That(t.Sample(1).Step, Is.EqualTo(250));
        Assert.That(t.Sample(3).Step, Is.EqualTo(500));
        Assert.Throws<ArgumentException>(() => Path(new(0,2),new(5,0)));
        Assert.Throws<ArgumentException>(() => Path(new(0,0),new(4,5)));
        Assert.Throws<ArgumentException>(() => Path(new(0,0),new(0,1),new(5,5)));
    }

    [TestCase(true)]
    [TestCase(false)]
    [NonParallelizable, Explicit("Requires a working SDL video driver and GPU")]
    public unsafe void GpuGalaxyApproachFadesADistantKnotWithoutRelightingIt(bool offline)
    {
        Renderer.Check(SDL.SDL3.SDL_Init(SDL.SDL_InitFlags.SDL_INIT_VIDEO));
        string path = Path.Combine(TestContext.CurrentContext.WorkDirectory, "test-approach.png");
        try
        {
            var o = Request("--refine","off","--steps-to-one","256","--birth-step","50",
                "--n","262144","--tracers","4096","--layout","lattice","--size","480x300",
                "--filament-emphasis","0","--backend",
                Environment.GetEnvironmentVariable("GRAVITY_TEST_BACKEND") ?? "auto").Options;
            using var renderer = new Renderer(null,o,offline:offline);
            using var web = renderer.CreateWeb(o.Web!);
            // The stationary knots sit half a period apart. The first is the
            // tracked peak. The second lies under the old shell's sweeping far side.
            int n = web.Settings.Count;
            var seed = new Vector4[2*n];
            Array.Fill(seed,new Vector4(64,64,64,1),0,3*n/4);
            Array.Fill(seed,new Vector4(64,64,0,1),3*n/4,n/4);
            web.Initialize(seed);
            var camera = o.WebCamera();
            var rotation = Quaternion.CreateFromYawPitchRoll(.12f,0,0);
            float distance = camera.Distance;
            int x = (int)(240 + 150 * MathF.Sin(.12f) / camera.ViewHeight);
            List<int> light = [];
            for (int step = 26; step <= 50; step += 2)
            {
                web.AdvanceTo(step);
                // Cancel the automatic zoom to keep the probe at one pixel.
                float u = (step - 2) / 48f;
                float zoom = MathF.Pow(7.5f,u*u*(3-2*u));
                camera.SetPose(new(.5f),rotation,distance*zoom,distance);
                renderer.DrawWeb(web,0,camera,o.Depth,.004f,path);
                using var image = SkiaSharp.SKBitmap.Decode(path);
                light.Add(image.GetPixel(x,150).Blue);
            }
            TestContext.WriteLine(string.Join(", ", light));
            Assert.That(light[0],Is.GreaterThan(25));
            Assert.That(light[^1],Is.LessThan(15));
            for (int i = 1; i < light.Count; i++)
                Assert.That(light[i],Is.LessThanOrEqualTo(light[i-1]+2),"Distant knot brightened during zoom.");
        }
        finally { File.Delete(path); SDL.SDL3.SDL_Quit(); }
    }

    [TestCase("halo", false)]
    [TestCase("tracers", false)]
    [TestCase("halo", true)]
    [TestCase("tracers", true)]
    [NonParallelizable, Explicit("Requires a working SDL video driver and GPU")]
    public unsafe void GpuGalaxyPartitioningPreservesMotionTrackingAndLight(string source, bool compact)
    {
        Renderer.Check(SDL.SDL3.SDL_Init(SDL.SDL_InitFlags.SDL_INIT_VIDEO));
        string path = Path.Combine(TestContext.CurrentContext.WorkDirectory, "test-partitions.png");
        try
        {
            var o = Request("--rotation-source",source,"--tracers","8192","--steps-to-one","256",
                "--birth-step","50","--cooling-step","51","--local-damping","2","--cooling-ramp","0",
                "--n","1000000","--layout","glass","--view","shell","--size","345x233","--backend",
                Environment.GetEnvironmentVariable("GRAVITY_TEST_BACKEND") ?? "auto").Options;
            using var renderer = new Renderer(null,o,offline:true);
            // The halo sampling stride (5) does not divide the buffer size.
            // The last buffer ends in a partial workgroup. Exercise glass
            // downloads across boundaries before the renderer caches the glass.
            var settings = o.Web! with { CompactOverride = compact };
            using var split = renderer.CreateWeb(settings with { BufferLimit = 399_872 });
            using var whole = renderer.CreateWeb(settings);
            var a = new Vector4[whole.Settings.Count];
            var b = new Vector4[a.Length];
            void CompareState()
            {
                split.ReadPositions(a);
                whole.ReadPositions(b);
                Assert.That(a.AsSpan().SequenceEqual(b), Is.True, "Positions and parent density");
                split.ReadVelocities(a);
                whole.ReadVelocities(b);
                Assert.That(a.AsSpan().SequenceEqual(b), Is.True, "Velocities and local density");
            }
            byte[] Frame(WebMesh web, double step)
            {
                float rewind = web.AdvanceGalaxy(step,default);
                renderer.DrawWeb(web,0,o.WebCamera(),o.Depth,o.Exposure,path,rewindFraction:rewind);
                return File.ReadAllBytes(path);
            }
            CompareState();
            foreach (double step in new[] { 4.25, 52.125 })
            {
                Assert.That(Frame(split,step).SequenceEqual(Frame(whole,step)), Is.True, $"Frame {step}");
                Assert.That(split.HaloPosition, Is.EqualTo(whole.HaloPosition));
                CompareState();
            }
            split.Rewind();
            whole.Rewind();
            CompareState();
        }
        finally { File.Delete(path); SDL.SDL3.SDL_Quit(); }
    }

    [TestCase(128, "halo", true)]
    [TestCase(128, "tracers", true)]
    [TestCase(256, "halo", false)]
    [NonParallelizable, Explicit("Requires a working SDL video driver and GPU")]
    public unsafe void GpuCompactStorageMatchesCachedParticleLight(int mesh, string source, bool offline)
    {
        Renderer.Check(SDL.SDL3.SDL_Init(SDL.SDL_InitFlags.SDL_INIT_VIDEO));
        string path = Path.Combine(TestContext.CurrentContext.WorkDirectory,"test-compact.png");
        try
        {
            var o = Request("--mesh",mesh.ToString(),"--rotation-source",source,"--tracers","8192",
                "--steps-to-one","256","--birth-step","50","--cooling-step","51","--local-damping","2",
                "--fine-light","0.7","--palette","adaptive","--spin-steps","0","--n","262144",
                "--layout","lattice","--view","shell","--size","345x233","--backend",
                Environment.GetEnvironmentVariable("GRAVITY_TEST_BACKEND") ?? "auto").Options;
            using var renderer = new Renderer(null,o,offline);
            using var regular = renderer.CreateWeb(o.Web!);
            using var compact = renderer.CreateWeb(o.Web! with { CompactOverride = true, BufferLimit = 104_832 });
            byte[] Frame(WebMesh web, double step)
            {
                float rewind = web.AdvanceGalaxy(step,default);
                renderer.DrawWeb(web,0,o.WebCamera(),o.Depth,o.Exposure,path,rewindFraction:rewind);
                using var bitmap = SkiaSharp.SKBitmap.Decode(path);
                return bitmap.Bytes;
            }
            foreach (double step in new[] { 0, 4.25, 50.125, 53.75 })
            {
                var a = Frame(regular,step);
                var b = Frame(compact,step);
                Assert.That(compact.HaloPosition, Is.EqualTo(regular.HaloPosition));
                Assert.That(a.Zip(b,(x,y) => Math.Abs(x-y)).Max(), Is.LessThanOrEqualTo(1), $"Frame {step}");
                Assert.That(Frame(compact,step).SequenceEqual(b), Is.True, "Drawing twice changed the cached grid");
            }
        }
        finally { File.Delete(path); SDL.SDL3.SDL_Quit(); }
    }

    [TestCase(128,true)]
    [TestCase(128,false)]
    [TestCase(256,true)]
    [NonParallelizable, Explicit("Requires a working SDL video driver and GPU")]
    public unsafe void GpuGalaxyRewindMatchesSparseAndContinuousSamples(int mesh, bool refine)
    {
        Renderer.Check(SDL.SDL3.SDL_Init(SDL.SDL_InitFlags.SDL_INIT_VIDEO));
        string path = Path.Combine(TestContext.CurrentContext.WorkDirectory,"test-galaxy.png");
        try
        {
            var o = Request("--mesh",mesh.ToString(),"--refine",refine?"on":"off",
                "--steps-to-one","256","--birth-step","50","--n","262144","--tracers","8192",
                "--layout","lattice","--size","345x233","--backend",
                Environment.GetEnvironmentVariable("GRAVITY_TEST_BACKEND") ?? "auto").Options;
            using var renderer = new Renderer(null,o,offline:true);
            using var web = renderer.CreateWeb(o.Web!);
            var camera = o.WebCamera();
            byte[] Frame(double step)
            {
                float remaining = web.AdvanceGalaxy(step,default);
                renderer.DrawWeb(web,0,camera,o.Depth,o.Exposure,path,rewindFraction:remaining);
                return File.ReadAllBytes(path);
            }
            var reference = Frame(54.375);
            Assert.That(web.DiskActive,Is.True);
            Assert.That(web.HaloPosition,Is.Not.Null);
            var center = web.HaloPosition;
            var state = new Vector4[web.Settings.Count];
            web.ReadPositions(state);
            Assert.That(state.All(v => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z)), Is.True);
            web.Rewind();
            Assert.That(web.DiskActive,Is.False);
            Assert.That(web.HaloPosition,Is.Null);
            Frame(1.7);
            Frame(3.2);
            Frame(49.5);
            Assert.That(web.DiskActive,Is.False);
            Frame(50);
            Assert.That(web.DiskActive,Is.True);
            Assert.That(web.ActiveTracers, Is.Zero);
            Frame(52.25);
            // With six ticks per step, 52.25 is between two drifts.
            Assert.That(web.ActiveTracers, Is.EqualTo(refine ? 4096 : 4323));
            Frame(53.125);
            Assert.That(Frame(54.375).SequenceEqual(reference),Is.True);
            Assert.That(web.HaloPosition,Is.EqualTo(center));
            var changed = web.Settings.Galaxy! with {DiskLight=0};
            Assert.That(web.ChangeGalaxy(changed), Is.False);
            Assert.That(Frame(54.375).SequenceEqual(reference),Is.False);
            Assert.That(web.ChangeGalaxy(changed with {Spin=-1, DiskLight=1}), Is.True);
            Assert.That(web.Step,Is.Zero);
            Assert.That(Frame(54.375).SequenceEqual(reference),Is.False);
            var replay = new Vector4[state.Length];
            web.ReadPositions(replay);
            Assert.That(replay.AsSpan().SequenceEqual(state), Is.True,
                "Changing tracer spin must leave the massive particles untouched.");
            Frame(54.5);
            Assert.That(web.ActiveTracers, Is.EqualTo(8192));
        }
        finally { SDL.SDL3.SDL_Quit(); }
    }
}
