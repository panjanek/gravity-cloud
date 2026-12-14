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
    public void DiskOptionsRoundTripAndCanBeOverridden()
    {
        string file = Path.GetTempFileName();
        try
        {
            var job = Request("--halo","3","--anchor","0.1,0.5,0.7","--birth-step","800",
                "--disk-spin","-1.1","--disk-radius","4","--disk-thickness","0.04",
                "--disk-light","1.5","--web-light","0.2","--tracers","32768","--follow","off");
            File.WriteAllText(file,job.Config.Serialize());
            var second = RenderRequest.Parse(["render","--config",file,"--disk-tilt","68","--refine","off"]);
            var g = second.Options.Web!.Galaxy!;
            Assert.That(g.Halo, Is.EqualTo(3));
            Assert.That(g.Anchor, Is.EqualTo(new[]{.1f,.5f,.7f}));
            Assert.That(g.Tilt, Is.EqualTo(68));
            Assert.That(g.Refine || g.Follow, Is.False);
            Assert.That(g.Spin, Is.EqualTo(-1.1f));
            Assert.That(g.Tracers, Is.EqualTo(32768));
            Assert.That(g.Birth(512), Is.EqualTo(800));
        }
        finally { File.Delete(file); }
    }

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
        }
        finally { SDL.SDL3.SDL_Quit(); }
    }
}
