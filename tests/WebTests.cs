using System.Numerics;
using NUnit.Framework;
using SDL;
using static SDL.SDL3;

namespace GravityCloud.Tests;

public class WebTests
{
    [Test]
    public void WebOptionsSeparateTheTwoSimulations()
    {
        Assert.That(Options.Parse([]).Web, Is.Null);
        var web = Options.Parse(["--mode", "web", "--seed", "71"]);
        Assert.That(web.Web, Is.EqualTo(new WebSettings(1_000_000, 71)));
        Assert.That(web.Model.N, Is.EqualTo(16384));
        Assert.That(Options.Parse(["--mode", "web", "--n", "2097152", "--capture-steps", "0,512"]).Web!.Count,
            Is.EqualTo(2097152));
        foreach (var args in new[] { "--compute cpu", "--fast", "--profile-steps 513", "--capture-steps 513",
            "--depth 0", "--slice 1.1", "--contrast NaN", "--n 100", "--compare-steps 0" })
            Assert.Throws<ArgumentException>(() => Options.Parse(("--mode web " + args).Split(' ')));
    }

    [Test]
    public void FastAngleCanChangeBetweenForceEvaluations()
    {
        Assert.That(Options.Parse(["--fast"]).Model.Theta, Is.EqualTo(0.8));
        Assert.That(Options.Parse(["--fast", "--preset", "rotating"]).Model.Theta, Is.EqualTo(0.8));
        Assert.That(Options.Parse(["--fast", "--preset", "cold"]).Model.Theta, Is.EqualTo(0.3));
        var s = new Simulation(Options.Parse(["--fast", "--n", "1024"]).Model);
        var tree = (Octree)s.Gravity;
        double original = s.PotentialEnergy;
        tree.Theta = 0.3;
        Assert.That(tree.Compute(s.X, s.A), Is.Not.EqualTo(original));
        tree.Theta = 0.8;
        Assert.That(tree.Compute(s.X, s.A), Is.EqualTo(original));
        var slider = new SliderScale(0.8, 0.2, 1.2, 20, true);
        Assert.That(slider.FromPosition(slider.Position), Is.EqualTo(0.8));
    }

    [Test]
    public void WebPanningAndZoomKeepTheCursorAnchorOnTheSlice()
    {
        var camera = Camera.Web();
        const float aspect = 1.6f;
        Vector3 Point(float x, float y) => camera.Pivot + camera.ViewHeight *
            ((x - 0.5f) * aspect * camera.Right + (0.5f - y) * camera.Up);
        camera.Apply(new(0, "orbit", Dx: 0.13f, Dy: -0.07f), aspect, []);
        Vector3 anchor = Point(0.3f, 0.4f);
        camera.Apply(new(0, "dolly", 0.3f, 0.4f, Amount: 3), aspect, []);
        Assert.That(Vector3.Distance(anchor, Point(0.3f, 0.4f)), Is.LessThan(1e-6));
        camera.Apply(new(0, "pan", Dx: 0.1f, Dy: 0.25f), aspect, []);
        Assert.That(Vector3.Distance(anchor, Point(0.4f, 0.65f)), Is.LessThan(1e-6));
        camera.Apply(new(0, "focus", 0.4f, 0.65f), aspect, []);
        Assert.That(Vector3.Distance(anchor, camera.Pivot), Is.LessThan(1e-6));
        camera.SetSlice(0.75f);
        Assert.That(Vector3.Distance(anchor + 0.25f * camera.Forward, camera.Pivot), Is.LessThan(1e-6));
        camera.Apply(new(0, "home"), aspect, []);
        Assert.That(camera.Pivot, Is.EqualTo(new Vector3(0.5f)));
        Assert.That(camera.Rotation, Is.EqualTo(Camera.Web().Rotation));
    }

    [Test]
    public void ClockLimitsCatchupAndStopsAtTheRequestedStep()
    {
        var clock = new WebPlayback();
        Assert.That(clock.Next(0, 0), Is.EqualTo(1));
        Assert.That(clock.Next(1, 0.1), Is.EqualTo(1));
        clock.Play(false);
        int step = 0;
        for (int i = 0; i < 120; i++) step += clock.Next(step, i / 120.0);
        Assert.That(step, Is.EqualTo(60));
        clock.Seek(65);
        Assert.That(clock.Next(60, 2), Is.EqualTo(4));
        Assert.That(clock.Next(64, 3), Is.EqualTo(1));
        Assert.That(clock.Next(65, 4), Is.Zero);
        Assert.That(clock.Paused, Is.True);
        Assert.That(clock.Target, Is.Null);
        clock.Play(false);
        clock.Speed = 4;
        Assert.That(clock.Next(511, 5), Is.EqualTo(1));
        Assert.That(clock.Next(512, 6), Is.Zero);
        Assert.That(WebSettings.Scale(0), Is.EqualTo(0.025).Within(1e-12));
        Assert.That(WebSettings.Redshift(512), Is.Zero);
    }

    [Test]
    public void SeedIsPeriodicRepeatableAndHasMatchingGrowingModeVelocities()
    {
        var config = new WebSettings(262144, 42);
        var x = WebSeed.Bodies(config);
        var repeat = WebSeed.Bodies(config);
        var other = WebSeed.Bodies(config with { Seed = 43 });
        Assert.That(x[0], Is.Not.EqualTo(other[0]));
        float stagger = (float)Math.Exp(-WebSettings.StepSize / 2);
        for (int i = 0; i < config.Count; i += 1021)
        {
            Assert.That(x[i], Is.EqualTo(repeat[i]));
            Vector3 p = new(x[i].X, x[i].Y, x[i].Z);
            Assert.That(Vector3.Min(p, Vector3.Zero), Is.EqualTo(Vector3.Zero));
            Assert.That(Math.Max(p.X, Math.Max(p.Y, p.Z)), Is.LessThan(WebSettings.Mesh));
            Vector3 q = 2 * new Vector3(i % 64, (i / 64) % 64, i / 4096) + Vector3.One;
            Vector3 displacement = p - q;
            displacement -= Vector3.Round(displacement / WebSettings.Mesh) * WebSettings.Mesh;
            Vector4 v = x[i + config.Count];
            Assert.That(Vector4.Distance(v, new Vector4(displacement * stagger, 0)), Is.LessThan(2e-5));
        }
    }

    [Test, NonParallelizable, Explicit("Requires a working SDL video driver and GPU")]
    public unsafe void GpuWebRewindAndProjectionAreRepeatable()
    {
        Renderer.Check(SDL_Init(SDL_InitFlags.SDL_INIT_VIDEO));
        string path = Path.Combine(TestContext.CurrentContext.WorkDirectory, "test-web.png");
        try
        {
            string backend = Environment.GetEnvironmentVariable("GRAVITY_TEST_BACKEND") ?? "auto";
            var options = Options.Parse(["--mode", "web", "--n", "262144", "--size", "345x233", "--backend", backend]);
            using var renderer = new Renderer(null, options);
            using var web = renderer.CreateWeb(options.Web!);
            var camera = Camera.Web();
            byte[] Capture()
            {
                renderer.DrawWeb(web, 0, camera, 0.2f, 1, path);
                return File.ReadAllBytes(path);
            }
            byte[] initial = Capture();
            web.AdvanceTo(32);
            byte[] evolved = Capture();
            Assert.That(evolved.SequenceEqual(initial), Is.False);
            camera.Apply(new(0, "orbit", Dx: 0.1f), 1.5f, []);
            Assert.That(Capture().SequenceEqual(evolved), Is.False);
            camera.Apply(new(0, "home"), 1.5f, []);
            web.Rewind();
            Assert.That(web.Step, Is.Zero);
            Assert.That(Capture().SequenceEqual(initial), Is.True);
            web.AdvanceTo(32);
            Assert.That(Capture().SequenceEqual(evolved), Is.True);
        }
        finally { File.Delete(path); SDL_Quit(); }
    }
}
