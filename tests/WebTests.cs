using System.Numerics;
using NUnit.Framework;
using SDL;
using static SDL.SDL3;

namespace GravityCloud.Tests;

public class WebTests
{
    [TestCase(16_000_000)]
    [TestCase(32_000_000)]
    [TestCase(64_000_000)]
    [TestCase(128_000_000)]
    [TestCase(256_000_000)]
    [TestCase(512_000_000)]
    [TestCase(WebSettings.Billion)]
    public void LargeCountsRequireGlass(int n)
    {
        var args = new[] { "--mode", "galaxy", "--n", n.ToString() };
        Assert.That(Options.Parse(args).Web!.Count, Is.EqualTo(n));
        Assert.That(Options.Parse(args).Web!.UploadCount, Is.EqualTo(500_000));
        Assert.Throws<ArgumentException>(() => Options.Parse([..args, "--layout", "lattice"]));
    }

    [TestCase(128_000_000, 2_048_000_000u, 1u)]
    [TestCase(256_000_000, 4_096_000_000u, 2u)]
    public void LargeGlassUsesUnsignedBufferSizesAndMatchingHistogramWidth(int count, uint bytes, uint words)
    {
        var settings = new WebSettings(count, 42);
        Assert.That(settings.HistogramWordsPerChannel, Is.EqualTo(words));
        Assert.That(settings.ParticleRanges().Single().Bytes, Is.EqualTo(bytes));
        Assert.Throws<OverflowException>(() => _ = new ParticleRange(0, 1 << 28).Bytes);
    }

    [Test]
    public void LargeGalaxySplitsStorageAndReservesAllRotationPartials()
    {
        var s = new WebSettings(512_000_000, 42, Galaxy: new());
        var ranges = s.ParticleRanges().ToArray();
        Assert.That(ranges, Is.EqualTo(Enumerable.Range(0,8).Select(i => new ParticleRange(i*64_000_000,64_000_000))));
        Assert.That((s with { Count = 256_000_000 }).ParticleRanges().Count(), Is.EqualTo(1));
        Assert.That(ranges.Sum(r => (long)r.Bytes), Is.EqualTo(8_192_000_000L));
        Assert.That(s.ScratchWords, Is.EqualTo(16_002_048u));
        Assert.That((s with { Mesh = 256 }).ScratchWords, Is.EqualTo(5u*256*256*256));
        Assert.That(s.HistogramWordsPerChannel, Is.EqualTo(2u));
        Assert.Throws<ArgumentOutOfRangeException>(() => (s with { BufferLimit = 129 }).ParticleRanges().ToArray());
    }

    [Test]
    public void BillionKeepsSixFloatsAndReservesBothLightMeshes()
    {
        var s = new WebSettings(WebSettings.Billion, 42, Galaxy: new(Refine: true));
        var ranges = s.ParticleRanges().ToArray();
        Assert.That(ranges, Has.Length.EqualTo(16));
        Assert.That(ranges[^1], Is.EqualTo(new ParticleRange(960_000_000,40_000_000,12)));
        Assert.That(ranges.Sum(r => (long)r.Bytes) * 2, Is.EqualTo(24_000_000_000L));
        Assert.That(s.StateBytes, Is.EqualTo(24_000_000_000L));
        Assert.That(s.ScratchWords, Is.EqualTo(31_252_048u));
        Assert.That(s.DensityWords, Is.EqualTo(2u*128*128*128));
        Assert.That(s.InitialBytes, Is.EqualTo(24_000_000_000L + 12_000_000 + (31_252_048 + 2*128*128*128)*4));
        Assert.That((s with { Mesh = 256, Galaxy = null }).DensityWords, Is.EqualTo(256u*256*256));
        Assert.That((s with { Count = 512_000_000 }).DensityWords, Is.Zero);
        Assert.That(s.HistogramWordsPerChannel, Is.EqualTo(2u));
        Assert.That(s.StreamGlass, Is.True);
    }

    [Test]
    public void SortedRunsKeepAllRandomPointsAndOrderTiesStably()
    {
        var rng = new Random(781);
        var reference = new Random(781);
        var input = new Vector3[80_000];
        var output = new Vector3[input.Length];
        foreach (int n in new[] { input.Length, 1003 })
        {
            WebSeed.SortedRandom(rng, input.AsSpan(0,n), output.AsSpan(0,n));
            var points = Enumerable.Range(0,n).Select(_ => new Vector3(reference.NextSingle()*128,
                reference.NextSingle()*128,reference.NextSingle()*128));
            var ordered = points.OrderBy(p => (int)p.Z/4).ThenBy(p => (int)p.Y/4).ThenBy(p => (int)p.X/4);
            Assert.That(output.Take(n).SequenceEqual(ordered), Is.True);
        }
    }

    [Test]
    public void StreamingSeedMatchesSingleBlockIncludingPartialTail()
    {
        const int n = 30_005;
        var points = new Vector4[n];
        var random = new Random(555);
        for (int i = 0; i < n; i++)
            points[i] = new(random.NextSingle()*128,random.NextSingle()*128,random.NextSingle()*128,1);
        Vector3[] Sorted(int block) => WebSeed.OrderGlass(n, new Vector4[block],
            (first, dest) => points.AsSpan(first, dest.Length).CopyTo(dest));
        var glass = Sorted(5000);
        Assert.That(glass.AsSpan().SequenceEqual(Sorted(n)), Is.True);
        var settings = new WebSettings(n, 321);
        var field = WebSeed.Field(settings.Contrast, settings.Seed, settings.Field);
        var full = WebSeed.Bodies(settings, glass);
        const int size = 10_000;
        var scratch = new Vector4[2*size];
        for (int first = 0; first < n; first += size)
        {
            WebSeed.Fill(settings, glass, field, first, scratch);
            int length = Math.Min(size,n-first);
            Assert.That(scratch.AsSpan(0,length).SequenceEqual(full.AsSpan(first,length)), Is.True);
            Assert.That(scratch.AsSpan(size,length).SequenceEqual(full.AsSpan(n+first,length)), Is.True);
            Array.Clear(scratch);
            WebSeed.Fill(settings, glass.AsSpan(first,length).ToArray(), field, first, scratch, first);
            Assert.That(scratch.AsSpan(0,length).SequenceEqual(full.AsSpan(first,length)), Is.True);
            Assert.That(scratch.AsSpan(size,length).SequenceEqual(full.AsSpan(n+first,length)), Is.True);
        }
    }

    [TestCase(64*64*64+1)]
    [TestCase(64*64*64-1)]
    public void GlassFillsExactlyTheRequestedNumberOfParticles(int n)
    {
        var glass = Enumerable.Repeat(new Vector3(.41f, .32f, .63f), n).ToArray();
        var bodies = WebSeed.Bodies(new WebSettings(n, 42), glass);
        Assert.That(bodies.Length, Is.EqualTo(2*n));
        Assert.That(bodies[n-1], Is.EqualTo(bodies[0]));
        Assert.That(bodies[n-1].W, Is.EqualTo(1));
        Assert.That(bodies[^1], Is.EqualTo(bodies[n]));
        Assert.That(bodies[^1], Is.Not.EqualTo(Vector4.Zero));
    }

    [Test]
    public void WebOptionsSeparateTheTwoSimulations()
    {
        Assert.That(Options.Parse([]).Web, Is.Null);
        var web = Options.Parse(["--mode", "web", "--seed", "71"]);
        Assert.That(web.Web, Is.EqualTo(new WebSettings(WebSettings.DefaultCount, 71)));
        Assert.That(web.Model.N, Is.EqualTo(16384));
        Assert.That(Options.Parse(["--mode", "web", "--n", "2097152", "--capture-steps", "0,512"]).Web!.Count,
            Is.EqualTo(2097152));
        Assert.That(web.Web!.Glass, Is.True);
        Assert.That(web.View, Is.EqualTo(WebView.Fixed));
        Assert.That(Camera.Web().View, Is.EqualTo(web.View));
        Assert.That(web.Depth, Is.EqualTo(0.14f));
        Assert.That(web.Exposure, Is.EqualTo(1.15f));
        Assert.That(Options.Parse([]).Exposure, Is.EqualTo(1));
        Assert.That(Options.Parse(["--mode", "web", "--radius", "0.7"]).View, Is.EqualTo(WebView.Volume));
        Assert.That(Options.Parse(["--mode", "web", "--depth", "0.3"]).View, Is.EqualTo(WebView.Fixed));
        var fine = Options.Parse(["--mode", "web", "--n", "8000000", "--mesh", "256", "--field", "256", "--slice-mode", "follow"]);
        Assert.That(fine.View, Is.EqualTo(WebView.Follow));
        Assert.That(fine.Web!.Mesh, Is.EqualTo(256));
        Assert.That(fine.Web.Field, Is.EqualTo(256));
        Assert.That(fine.Web.Count, Is.EqualTo(8000000));
        Assert.That(Options.Parse(["--mode", "web", "--n", "4096000"]).Web!.Count, Is.EqualTo(4096000));
        Assert.Throws<ArgumentException>(() => Options.Parse(["--mesh", "256"]));
        Assert.That(web.PauseAtOne, Is.False);
        var lattice = Options.Parse(["--mode", "web", "--layout", "lattice", "--pause-at-one",
            "--resolution", "1024", "--capture-steps", "0,1024,1200"]);
        Assert.That(lattice.Web!.Glass, Is.False);
        Assert.That(lattice.PauseAtOne, Is.True);
        Assert.That(lattice.Steps.Last(), Is.EqualTo(1200));
        Assert.That(Options.Parse(["--mode", "web", "--profile-steps", "704"]).ProfileSteps, Is.EqualTo(704));
        foreach (var args in new[] { "--compute cpu", "--fast", "--resolution 999", "--layout noise",
            "--depth 0", "--slice 1.1", "--contrast NaN", "--n 100", "--compare-steps 0", "--mesh 96", "--slice-mode bad",
            "--radius 0", "--radius NaN", "--radius 3", "--field 96" })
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

    [TestCase(false)]
    [TestCase(true)]
    public void WebPanningAndZoomKeepTheCursorAnchorOnTheSlice(bool follow)
    {
        var camera = Camera.Web(view: follow ? WebView.Follow : WebView.Fixed);
        Vector3 normal = camera.Forward;
        Vector3 center = camera.Pivot;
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
        Assert.That(camera.SliceNormal, Is.EqualTo(follow ? camera.Forward : normal));
        if (!follow) Assert.That(camera.PlaneOffset, Is.EqualTo(Vector3.Dot(center - anchor, normal)).Within(1e-6));
        camera.SetSlice(0.75f);
        Assert.That(Vector3.Distance(anchor + 0.25f * camera.SliceNormal, camera.Pivot), Is.LessThan(1e-6));
        camera.SetView(WebView.Follow);
        Vector3 locked = camera.Forward;
        camera.SetView(WebView.Fixed);
        camera.Apply(new(0, "orbit", Dx: -0.07f), aspect, []);
        Assert.That(camera.SliceNormal, Is.EqualTo(locked));
        Assert.That(camera.PlaneOffset, Is.Zero);
        camera.Apply(new(0, "home"), aspect, []);
        Assert.That(camera.Pivot, Is.EqualTo(new Vector3(0.5f)));
        Assert.That(camera.Rotation, Is.EqualTo(Camera.Web().Rotation));
    }

    [Test]
    public void ClockKeepsOneSolvePerRefreshAcrossUnevenEventProcessing()
    {
        var clock = new WebPlayback();
        int step = 0;
        // A 60 Hz presentation cadence with alternating late and early input polls.
        for (int i = 0; i < 120; i++)
        {
            double now = (i + (i % 2 == 0 ? 0 : 0.9)) / 60;
            step += clock.Next(step, now);
            Assert.That(step, Is.EqualTo(i + 1));
        }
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
        Assert.That(clock.Next(511, 5, 512), Is.EqualTo(1));
        Assert.That(clock.Next(512, 6, 512), Is.Zero);
        Assert.That(clock.Next(512, 7), Is.EqualTo(4));
        clock.PauseAtOne = true;
        Assert.That(clock.Next(1022, 8, clock.StopAt(1022, 1024, 0)), Is.EqualTo(2));
        Assert.That(clock.StopAt(1024, 1024, 0), Is.EqualTo(long.MaxValue));
        Assert.That(clock.StopAt(0, 512, 700), Is.EqualTo(700));
        clock.Seek(700);
        Assert.That(clock.StopAt(510, 512, 0), Is.EqualTo(long.MaxValue));
    }

    [TestCase(256)]
    [TestCase(512)]
    [TestCase(1024)]
    [TestCase(2048)]
    public void ResolutionSetsTheReferenceEpochAndSupportsContinuedExpansion(int resolution)
    {
        var web = new WebSettings(262144, 42, Resolution: resolution);
        Assert.That(web.Scale(0), Is.EqualTo(0.025).Within(1e-12));
        Assert.That(web.Scale(resolution / 2), Is.EqualTo(Math.Sqrt(0.025)).Within(1e-12));
        Assert.That(web.Redshift(resolution), Is.Zero);
        Assert.That(web.Scale(2 * resolution), Is.EqualTo(40).Within(1e-12));
        Assert.That(web.Redshift(2 * resolution), Is.Negative);
        Assert.That(web.ScaleLabel(1_000_000), Does.Not.Contain("Infinity"));
        Assert.That(double.IsFinite(web.LogScale(1_000_000)), Is.True);
    }

    [Test]
    public void SeedIsPeriodicRepeatableAndHasMatchingGrowingModeVelocities()
    {
        var config = new WebSettings(262144, 42, Resolution: 1024, Glass: false);
        var x = WebSeed.Bodies(config);
        var repeat = WebSeed.Bodies(config);
        var other = WebSeed.Bodies(config with { Seed = 43 });
        Assert.That(x[0], Is.Not.EqualTo(other[0]));
        float stagger = (float)Math.Exp(-config.StepSize / 2);
        for (int i = 0; i < config.Count; i += 1021)
        {
            Assert.That(x[i], Is.EqualTo(repeat[i]));
            Vector3 p = new(x[i].X, x[i].Y, x[i].Z);
            Assert.That(Vector3.Min(p, Vector3.Zero), Is.EqualTo(Vector3.Zero));
            Assert.That(Math.Max(p.X, Math.Max(p.Y, p.Z)), Is.LessThan(config.Mesh));
            Vector3 q = (new Vector3(i % 64, (i / 64) % 64, i / 4096) + new Vector3(0.5f)) * (config.Mesh / 64f);
            Vector3 displacement = p - q;
            displacement -= Vector3.Round(displacement / config.Mesh) * config.Mesh;
            Vector4 v = x[i + config.Count];
            Assert.That(Vector4.Distance(v, new Vector4(displacement * stagger, 0)), Is.LessThan(2e-5));
        }
    }

    [TestCase(64)]
    [TestCase(128)]
    [TestCase(256, Explicit = true)]
    public void InitialFieldPreservesLargeScalePhasesAndAddsShortWaves(int size)
    {
        // Project displacement along X onto one Fourier mode, averaging Y and Z.
        static Complex Mode(Vector3[] d, int n, int k)
        {
            double[] line = new double[n];
            for (int i = 0; i < d.Length; i++) line[i % n] += d[i].X;
            Complex sum = 0;
            for (int x = 0; x < n; x++)
                sum += line[x] * Complex.FromPolarCoordinates(1, -Math.Tau * k * x / n);
            return sum / d.Length;
        }
        var reference = WebSeed.Field(0.115, 42, 64);
        var field = WebSeed.Field(0.115, 42, size);
        Assert.That(Mode(field, size, 4).Phase, Is.EqualTo(Mode(reference, 64, 4).Phase).Within(1e-5));
        Assert.That(Mode(field, size, 0).Magnitude, Is.LessThan(1e-9));
        Assert.That(Mode(field, size, size / 4).Magnitude, Is.GreaterThan(1e-9));
        Assert.That(Mode(field, size, size / 2 - 1).Magnitude, Is.LessThan(1e-9));
    }

    [TestCase(128)]
    [TestCase(256)]
    [NonParallelizable, Explicit("Requires a working SDL video driver and GPU")]
    public unsafe void GpuWebGlassAndGrowthOnAllThreeAxes(int mesh)
    {
        Renderer.Check(SDL_Init(SDL_InitFlags.SDL_INIT_VIDEO));
        try
        {
            const int m = WebSettings.GlassMesh, n = m * m * m;
            string backend = Environment.GetEnvironmentVariable("GRAVITY_TEST_BACKEND") ?? "auto";
            var options = Options.Parse(["--mode", "web", "--n", n.ToString(), "--resolution", "256",
                "--size", "345x233", "--backend", backend, "--mesh", mesh.ToString()]);
            using var renderer = new Renderer(null, options);
            using var web = renderer.CreateWeb(options.Web! with { Contrast = 0 });
            float spacing = (float)mesh / m;
            var positions = new Vector4[n];
            web.ReadPositions(positions);

            // A lattice gives unit amplitude at its spacing. Independent random
            // particles give an RMS count fluctuation of 1/sqrt(512) per bin.
            int[] bins = new int[16 * 16 * 16];
            Complex[] amplitude = new Complex[3];
            foreach (var point in positions)
            {
                var p = point / spacing;
                bins[(int)p.X / 8 + 16 * ((int)p.Y / 8 + 16 * ((int)p.Z / 8))]++;
                for (int j = 0; j < 3; j++)
                    amplitude[j] += Complex.FromPolarCoordinates(1, Math.Tau * p[j]);
            }
            double rms = Math.Sqrt(bins.Average(b => Math.Pow(b / 512.0 - 1, 2)));
            double peak = amplitude.Max(a => a.Magnitude) / n;
            TestContext.WriteLine($"Glass density RMS {rms:P3}, largest grid amplitude {peak:P3}");

            // Three small longitudinal waves grow in proportion to a. This
            // exercises packing of the real FFT rows and each Poisson axis.
            var seed = new Vector4[2 * n];
            float[] wave = Enumerable.Range(0, m).Select(i => (float)(0.025 * Math.Sin(Math.Tau * (i + 0.5) / m))).ToArray();
            float stagger = (float)Math.Exp(-web.Settings.StepSize / 2);
            Vector4 Center(int i) => new((i % m + 0.5f) * spacing, (i / m % m + 0.5f) * spacing, (i / (m * m) + 0.5f) * spacing, 1);
            for (int i = 0; i < n; i++)
            {
                Vector4 d = new(wave[i % m], wave[i / m % m], wave[i / (m * m)], 0);
                d *= spacing;
                seed[i] = Center(i) + d;
                seed[i + n] = d * stagger;
            }
            web.Initialize(seed);
            // Both arrays must survive upload and rewind, including their last elements.
            web.ReadPositions(positions);
            Assert.That(positions.AsSpan().SequenceEqual(seed.AsSpan(0, n)), Is.True);
            web.ReadVelocities(positions);
            Assert.That(positions.AsSpan().SequenceEqual(seed.AsSpan(n)), Is.True);
            web.AdvanceTo(48);
            web.ReadPositions(positions);
            double expected = Math.Exp(48 * web.Settings.StepSize);
            for (int j = 0; j < 3; j++)
            {
                double signal = 0, power = 0;
                for (int i = 0; i < n; i++)
                {
                    double initial = seed[i][j] - Center(i)[j];
                    signal += initial * (positions[i][j] - Center(i)[j]);
                    power += initial * initial;
                }
                TestContext.WriteLine($"Axis {j} growth {signal / power:F6}, expected {expected:F6}");
                Assert.That(signal / power, Is.EqualTo(expected).Within(0.02 * expected));
            }
            Assert.That(rms, Is.LessThan(0.03));
            Assert.That(peak, Is.LessThan(0.02));
        }
        finally { SDL_Quit(); }
    }

    [Test, NonParallelizable, Explicit("Requires a working SDL video driver and GPU")]
    public unsafe void GpuWebOrbitPreservesAnOffCenterKnotAcrossThePeriodicSeam()
    {
        Renderer.Check(SDL_Init(SDL_InitFlags.SDL_INIT_VIDEO));
        string path = Path.Combine(TestContext.CurrentContext.WorkDirectory, "test-orbit.png");
        try
        {
            string backend = Environment.GetEnvironmentVariable("GRAVITY_TEST_BACKEND") ?? "auto";
            var options = Options.Parse(["--mode", "web", "--n", "262144", "--layout", "lattice",
                "--size", "480x300", "--backend", backend]);
            using var renderer = new Renderer(null, options);
            using var web = renderer.CreateWeb(options.Web!);
            var camera = Camera.Web(view: WebView.Fixed);
            Vector3 delta = 0.55f * camera.Right;
            Vector3 wrapped = camera.Pivot + delta - Vector3.UnitX;
            Assert.That(wrapped.X, Is.InRange(0f, 0.1f));
            var seed = new Vector4[2 * web.Settings.Count];
            Array.Fill(seed, new Vector4(wrapped * web.Settings.Mesh, 1), 0, web.Settings.Count);
            web.Initialize(seed);
            byte KnotBrightness()
            {
                renderer.DrawWeb(web, 0, camera, 0.2f, 1, path);
                using var image = SkiaSharp.SKBitmap.Decode(path);
                int x = (int)(240 + 300 * Vector3.Dot(delta, camera.Right) / camera.ViewHeight);
                return image.GetPixel(x, 150).Red;
            }
            Assert.That(KnotBrightness(), Is.GreaterThan(200));
            camera.Apply(new(0, "orbit", Dx: 0.16f), 1.6f, []);
            Assert.That(KnotBrightness(), Is.GreaterThan(200));
            camera.SetView(WebView.Follow);
            Assert.That(KnotBrightness(), Is.LessThan(20));
            camera.SetView(WebView.Volume);
            Assert.That(KnotBrightness(), Is.GreaterThan(200));

            // A second knot lies behind the old slice, across the Z seam.
            // It should project both head on and after a quarter turn.
            camera.Apply(new(0, "home"), 1.6f, []);
            delta = 0.54f * camera.Forward + 0.1f * camera.Right;
            wrapped = camera.Pivot + delta + Vector3.UnitZ;
            Assert.That(wrapped.Z, Is.InRange(0.9f, 1f));
            Array.Fill(seed, new Vector4(wrapped * web.Settings.Mesh, 1), 0, web.Settings.Count);
            web.Initialize(seed);
            Assert.That(KnotBrightness(), Is.GreaterThan(200));
            for (int i = 0; i < 3; i++)
                camera.Apply(new(0, "orbit", Dx: 0.15625f), 1.6f, []);
            Assert.That(KnotBrightness(), Is.GreaterThan(200));
        }
        finally { File.Delete(path); SDL_Quit(); }
    }

    [TestCase(128)]
    [TestCase(256)]
    [NonParallelizable, Explicit("Requires a working SDL video driver and GPU")]
    public unsafe void GpuWebShellSamplesThePeriodicMeshWithoutMovingParticles(int size)
    {
        Renderer.Check(SDL_Init(SDL_InitFlags.SDL_INIT_VIDEO));
        try
        {
            const int n = 64 * 64 * 64;
            string backend = Environment.GetEnvironmentVariable("GRAVITY_TEST_BACKEND") ?? "auto";
            var o = Options.Parse(["--mode", "web", "--n", n.ToString(), "--mesh", size.ToString(),
                "--layout", "lattice", "--size", "345x233", "--backend", backend]);
            using var renderer = new Renderer(null, o);
            using var web = renderer.CreateWeb(o.Web!);
            var data = new Vector4[2*n];
            // Each particle occupies the center of a distinct cell with eight
            // equal CIC weights. The last cells straddle the periodic boundary.
            int spacing = size / 64;
            for (int i = 0; i < n; i++)
                data[i] = new Vector4(new Vector3(1+i%64, 1+i/64%64, 1+i/4096)*spacing - new Vector3(0.5f), 1);
            web.Initialize(data);
            var camera = Camera.Web(view: WebView.Shell);
            var positions = new Vector4[n];
            void CheckDensity()
            {
                web.ReadPositions(positions);
                foreach (int i in new[] { 0, n/2, n-1 })
                    Assert.That(positions[i].W, Is.EqualTo(spacing*spacing*spacing/8f).Within(1e-5f));
            }
            renderer.DrawWeb(web, 0, camera, o.Depth, o.Exposure);
            CheckDensity();
            Assert.That(web.Step, Is.Zero);
            web.Rewind();
            web.AdvanceTo(1, cacheDensity: true);
            CheckDensity();
            web.Rewind();
            web.AdvanceTo(1);
            web.ReadPositions(data.AsSpan(0, n));
            for (int i = 0; i < n; i += 1021)
            {
                Vector4 expected = data[i];
                expected.W = positions[i].W;
                Assert.That(positions[i], Is.EqualTo(expected));
            }
        }
        finally { SDL_Quit(); }
    }

    [Test, NonParallelizable, Explicit("Requires a working SDL video driver and GPU")]
    public unsafe void GpuCompactWebStreamingRewindsAndReplaysAcrossBufferTails()
    {
        Renderer.Check(SDL_Init(SDL_InitFlags.SDL_INIT_VIDEO));
        string path = Path.Combine(TestContext.CurrentContext.WorkDirectory,"test-compact-web.png");
        try
        {
            string backend = Environment.GetEnvironmentVariable("GRAVITY_TEST_BACKEND") ?? "auto";
            var o = Options.Parse(["--mode","web","--slice-mode","shell","--palette","adaptive",
                "--size","345x233","--backend",backend]);
            using var renderer = new Renderer(null,o,offline:true);
            var settings = o.Web! with { Count = 500_031, CompactOverride = true, BufferLimit = 200_064 };
            using var web = renderer.CreateWeb(settings);
            byte[] Frame()
            {
                renderer.DrawWeb(web,0,o.WebCamera(),o.Depth,o.Exposure,path);
                return File.ReadAllBytes(path);
            }
            byte[] initial = Frame();
            web.AdvanceTo(4, cacheDensity:true);
            byte[] evolved = Frame();
            Assert.That(evolved.SequenceEqual(initial), Is.False);
            web.Rewind();
            web.AdvanceTo(4);
            Assert.That(Frame().SequenceEqual(evolved), Is.True);
        }
        finally { File.Delete(path); SDL_Quit(); }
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

            camera.SetView(WebView.Shell);
            byte[] shell = Capture();
            Assert.That(Capture(), Is.EqualTo(shell));
            foreach (var controls in new[] {
                ShellSettings.Default with { Radius = 0.6f },
                ShellSettings.Default with { Thickness = 0.2f },
                ShellSettings.Default with { Emphasis = 0 } })
            {
                camera.Shell = controls;
                Assert.That(Capture().SequenceEqual(shell), Is.False);
            }
            Assert.That(web.Step, Is.EqualTo(32));
            camera.SetView(WebView.Fixed);
            Assert.That(Capture(), Is.EqualTo(evolved));
        }
        finally { File.Delete(path); SDL_Quit(); }
    }
}
