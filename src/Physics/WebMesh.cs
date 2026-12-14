using System.Numerics;
using SDL;
using static SDL.SDL3;
using static GravityCloud.Renderer;

namespace GravityCloud;

// All passes share the renderer's device and queue. The initial conditions are
// retained in the upload buffer for rewind. Only Galaxy reads back tracking
// samples during evolution.
unsafe sealed partial class WebMesh : IDisposable
{
    uint M;
    uint Cells => M * M * M;
    const uint GroupsPerRow = 32768;
    const int GlassSteps = 40, BatchSize = 8;
    enum Kernel { ClearGrid, Deposit, SampleDensity, ForwardFFT, InverseFFT, Gradient, Advance, Project, Shade, Gather, Galaxy }
    readonly SDL_GPUComputePipeline*[] pipelines = new SDL_GPUComputePipeline*[Enum.GetValues<Kernel>().Length];
    readonly SDL_GPUDevice* gpu;
    readonly bool offline;
    readonly SDL_GPUBuffer* particles;
    readonly SDL_GPUTransferBuffer* initial;
    SDL_GPUBuffer* field;
    uint capacity;
    bool densityReady;
    public WebSettings Settings { get; private set; }
    public long Step { get; private set; }
    uint Count => (uint)Settings.Count;
    uint Bytes => Count * 32;

    // Matches web.comp.hlsl. Deposit and advance use Center as a subcell mesh offset.
    struct Parameters
    {
        public uint Count, Axis;
        public float Dt, Decay;
        public Vector4 Center, Right, Down, Normal, Extent;
        public uint Width, Height;
        public float DensityScale, Exposure;
        public Vector4 Shell, Layer;
    }

    public WebMesh(SDL_GPUDevice* device, SDL_GPUShaderFormat format, WebSettings settings,
                   Dictionary<int, Vector3[]> glassCache, bool offline = false)
    {
        gpu = device;
        this.offline = offline;
        Settings = settings;
        try
        {
            particles = Buffer(Bytes);
            SDL_GPUTransferBufferCreateInfo upload = new()
            {
                size = Bytes,
                usage = SDL_GPUTransferBufferUsage.SDL_GPU_TRANSFERBUFFERUSAGE_UPLOAD
            };
            initial = Need(SDL_CreateGPUTransferBuffer(gpu, &upload));
            uint mesh = (uint)settings.Mesh;
            EnsureCapacity(5 * mesh * mesh * mesh);
            Vector3[]? glass = null;
            if (settings.Glass && !glassCache.TryGetValue(settings.Count, out glass))
            {
                // Use the same normalized glass at both resolutions, so changing
                // the force grid leaves the starting positions and velocities intact.
                SetMesh(WebSettings.GlassMesh, format);
                glass = CreateGlass();
                glassCache.Add(settings.Count, glass);
            }
            SetMesh(mesh, format);
            if (settings.Galaxy != null) PrepareGalaxy(format);
            Initialize(WebSeed.Bodies(settings, glass));
        }
        catch { Dispose(); throw; }
    }

    void SetMesh(uint size, SDL_GPUShaderFormat format, SDL_GPUComputePipeline*[]? local = null)
    {
        if (local == null && M == size) return;
        if (local == null) M = size;
        var target = local ?? pipelines;
        foreach (Kernel k in Enum.GetValues<Kernel>())
        {
            if (local != null && k is not (Kernel.Deposit or Kernel.Advance or Kernel.Gradient or Kernel.InverseFFT or Kernel.ForwardFFT))
                continue;
            if (Settings.Galaxy == null && k is Kernel.Gather or Kernel.Galaxy) continue;
            if (pipelines[(int)k] != null && k is Kernel.ClearGrid or Kernel.Shade) continue;
            string name = k switch
            {
                Kernel.Shade when offline => "offline",
                Kernel.Project when offline => "projectOffline",
                _ => k.ToString()
            };
            string prefix = size == 256 && k is not (Kernel.ClearGrid or Kernel.Shade or Kernel.Gather or Kernel.Galaxy)
                ? "web256" : "web";
            if (local != null && (size == 32 || k is Kernel.Deposit or Kernel.Advance)) prefix = $"local{size}";
            byte[] bytes = LoadShader($"{prefix}.{char.ToLowerInvariant(name[0])}{name[1..]}.comp", format);
            fixed (byte* code = bytes, entry = format == SDL_GPUShaderFormat.SDL_GPU_SHADERFORMAT_MSL ? "main0"u8 : "main"u8)
            {
                SDL_GPUComputePipelineCreateInfo info = new()
                {
                    code = code,
                    code_size = (nuint)(bytes.Length - 1),
                    format = format,
                    entrypoint = entry,
                    threadcount_x = k switch
                    {
                        Kernel.Shade or Kernel.Galaxy => 16,
                        Kernel.ClearGrid => 256,
                        Kernel.ForwardFFT or Kernel.InverseFFT => size / 2,
                        _ => 128
                    },
                    threadcount_y = k is Kernel.Shade or Kernel.Galaxy ? 16u : 1,
                    threadcount_z = 1,
                    num_readwrite_storage_buffers = BufferCount(k),
                    num_readwrite_storage_textures = k is Kernel.Shade or Kernel.Galaxy ? 1u : 0,
                    num_readonly_storage_buffers = k is Kernel.Shade or Kernel.Galaxy ? 1u : 0,
                    num_uniform_buffers = k is Kernel.ClearGrid or Kernel.Gradient ? 0u : 1
                };
                var next = Need(SDL_CreateGPUComputePipeline(gpu, &info));
                if (target[(int)k] != null) SDL_ReleaseGPUComputePipeline(gpu, target[(int)k]);
                target[(int)k] = next;
            }
        }
    }

    static uint BufferCount(Kernel k) => k switch
    {
        Kernel.Shade or Kernel.Galaxy => 0,
        Kernel.Deposit or Kernel.SampleDensity or Kernel.Advance or Kernel.Project or Kernel.Gather => 2,
        _ => 1
    };

    SDL_GPUBuffer* Buffer(uint size)
    {
        SDL_GPUBufferCreateInfo info = new()
        {
            size = size,
            usage = SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_COMPUTE_STORAGE_WRITE |
                    SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_COMPUTE_STORAGE_READ
        };
        return Need(SDL_CreateGPUBuffer(gpu, &info));
    }

    void EnsureCapacity(uint words)
    {
        if (words <= capacity) return;
        var next = Buffer(checked(words * 4));
        if (field != null) SDL_ReleaseGPUBuffer(gpu, field);
        field = next;
        capacity = words;
    }

    internal void Initialize(Vector4[] seed)
    {
        if (seed.Length != 2 * Count) throw new ArgumentException("Expected positions and velocities for every particle.");
        nint mapped = SDL_MapGPUTransferBuffer(gpu, initial, false);
        Check(mapped != 0);
        seed.CopyTo(new Span<Vector4>((void*)mapped, seed.Length));
        SDL_UnmapGPUTransferBuffer(gpu, initial);
        Rewind();
    }

    public void Rewind()
    {
        var cmd = Need(SDL_AcquireGPUCommandBuffer(gpu));
        var copy = Need(SDL_BeginGPUCopyPass(cmd));
        SDL_GPUTransferBufferLocation src = new() { transfer_buffer = initial };
        SDL_GPUBufferRegion dst = new() { buffer = particles, size = Bytes };
        SDL_UploadToGPUBuffer(copy, &src, &dst, false);
        SDL_EndGPUCopyPass(copy);
        Check(SDL_SubmitGPUCommandBuffer(cmd));
        Step = 0;
        ResetGalaxy();
        densityReady = false;
    }

    void Dispatch(SDL_GPUCommandBuffer* cmd, Kernel k, uint groups, Parameters parameters = default,
        SDL_GPUComputePipeline*[]? local = null, SDL_GPUBuffer* bodies = null)
    {
        SDL_GPUStorageBufferReadWriteBinding* buffers = stackalloc SDL_GPUStorageBufferReadWriteBinding[2];
        buffers[0] = new() { buffer = field };
        buffers[1] = new() { buffer = bodies == null ? particles : bodies };
        var pass = Need(SDL_BeginGPUComputePass(cmd, null, 0, buffers, BufferCount(k)));
        SDL_BindGPUComputePipeline(pass, (local ?? pipelines)[(int)k]);
        if (k is not (Kernel.ClearGrid or Kernel.Gradient))
            SDL_PushGPUComputeUniformData(cmd, 0, (nint)(&parameters), k == Kernel.Project ? (uint)sizeof(Parameters) : 32);
        // D3D12 limits each dispatch dimension to 65535 groups. Only the
        // clear and gradient passes can exceed this, with whole rows of work.
        if (groups > 65535)
        {
            if (k is not (Kernel.ClearGrid or Kernel.Gradient) || groups % GroupsPerRow != 0)
                throw new InvalidOperationException("Unsupported GPU dispatch dimensions.");
            SDL_DispatchGPUCompute(pass, GroupsPerRow, groups / GroupsPerRow, 1);
        }
        else SDL_DispatchGPUCompute(pass, groups, 1, 1);
        SDL_EndGPUComputePass(pass);
        // Tracers sample exactly the same force passes. They never deposit mass.
        if (k == Kernel.Advance && diskActive && bodies == null)
        {
            parameters.Count = (uint)Settings.Galaxy!.Tracers;
            Dispatch(cmd, k, (parameters.Count + 127) / 128, parameters, local, disk);
        }
    }

    public void Advance(SDL_GPUCommandBuffer* cmd, int steps, bool cacheDensity)
    {
        if (steps < 0) throw new ArgumentOutOfRangeException(nameof(steps));
        float dt = (float)Settings.StepSize;
        if (steps == 0) return;
        if (Settings.Galaxy != null) throw new InvalidOperationException("Use AdvanceTo for Galaxy mode.");
        Solve(cmd, steps, dt, MathF.Exp(-0.5f * dt), cacheDensity: cacheDensity);
        densityReady = cacheDensity;
        Step += steps;
    }

    void Solve(SDL_GPUCommandBuffer* cmd, int steps, float dt, float decay, int glassStart = -1, bool cacheDensity = false)
    {
        Parameters p = new() { Count = Count, Dt = dt, Decay = decay };
        for (int i = 0; i < steps; i++)
        {
            if (tracking) GalaxyKick(cmd, i, dt, decay, ref p);
            // Shift the mesh between repulsive steps to prevent the glass
            // acquiring a preferred phase within each cell. Each stride is
            // coprime to GlassSteps, visiting every phase once on that axis.
            float Offset(int stride) => (stride * (glassStart + i) % GlassSteps) / (float)GlassSteps;
            p.Center = glassStart < 0 ? new(0, 0, 0, 1)
                : new(Offset(17), Offset(13), Offset(9), -1);
            // Periodic CIC deposition, three separable FFTs in each direction,
            // then centered force differences and a staggered kick/drift in log(a).
            Dispatch(cmd, Kernel.ClearGrid, 2 * Cells / 256);
            Dispatch(cmd, Kernel.Deposit, (Count + 127) / 128, p);
            // Only Shell needs local density. Sample on the last solve before
            // drawing, so the estimate lags the interpolated position by at most one step.
            if (cacheDensity && i == steps - 1)
                Dispatch(cmd, Kernel.SampleDensity, (Count + 127) / 128, p);
            // X packs two real rows per FFT. Y and Z only transform the
            // non-redundant half of the X spectrum, including its Nyquist bin.
            uint Rows(uint axis) => axis == 0 ? M * M / 2 : (M / 2 + 1) * M;
            for (p.Axis = 0; p.Axis < 3; p.Axis++) Dispatch(cmd, Kernel.ForwardFFT, Rows(p.Axis), p);
            for (int axis = 2; axis >= 0; axis--)
            {
                p.Axis = (uint)axis;
                Dispatch(cmd, Kernel.InverseFFT, Rows(p.Axis), p);
            }
            Dispatch(cmd, Kernel.Gradient, Cells / 128);
            Dispatch(cmd, Kernel.Advance, (Count + 127) / 128, p);
        }
    }

    Vector3[] CreateGlass()
    {
        // Start from uniform independent points. Damped, repulsive PM steps remove
        // large-scale shot noise without imposing rows or a preferred orientation.
        var random = new Random(781);
        var seed = new Vector4[2 * Count];
        for (int i = 0; i < Count; ++i)
            seed[i] = new(random.NextSingle() * M, random.NextSingle() * M, random.NextSingle() * M, 1);
        Initialize(seed);
        for (int start = 0; start < GlassSteps; start += BatchSize)
        {
            // Shorten the drift as the glass settles.
            var cmd = Need(SDL_AcquireGPUCommandBuffer(gpu));
            Solve(cmd, BatchSize, 0.28f - (start / BatchSize) * 0.04f, 0.76f, start);
            SubmitAndWait(cmd);
        }

        // Drop the relaxation velocities. Only the cosmological growing mode
        // should contribute to the initial velocities of a new run.
        var points = seed.AsSpan(0, Settings.Count);
        ReadPositions(points);
        return WebSeed.OrderGlass(points);
    }

    // Used during glass preparation and numerical checks.
    internal void ReadPositions(Span<Vector4> points)
    {
        if (points.Length != Count) throw new ArgumentException("Expected one position per particle.");
        Download(particles, points);
    }

    void Download(SDL_GPUBuffer* source, Span<Vector4> points)
    {
        SDL_GPUTransferBufferCreateInfo info = new()
        {
            size = (uint)points.Length * 16, usage = SDL_GPUTransferBufferUsage.SDL_GPU_TRANSFERBUFFERUSAGE_DOWNLOAD
        };
        var read = Need(SDL_CreateGPUTransferBuffer(gpu, &info));
        try
        {
            var cmd = Need(SDL_AcquireGPUCommandBuffer(gpu));
            var copy = Need(SDL_BeginGPUCopyPass(cmd));
            SDL_GPUBufferRegion src = new() { buffer = source, size = info.size };
            SDL_GPUTransferBufferLocation dst = new() { transfer_buffer = read };
            SDL_DownloadFromGPUBuffer(copy, &src, &dst);
            SDL_EndGPUCopyPass(copy);
            SubmitAndWait(cmd);
            nint mapped = SDL_MapGPUTransferBuffer(gpu, read, false);
            Check(mapped != 0);
            try { new ReadOnlySpan<Vector4>((void*)mapped, points.Length).CopyTo(points); }
            finally { SDL_UnmapGPUTransferBuffer(gpu, read); }
        }
        finally { SDL_ReleaseGPUTransferBuffer(gpu, read); }
    }

    void SubmitAndWait(SDL_GPUCommandBuffer* cmd)
    {
        var fence = Need(SDL_SubmitGPUCommandBufferAndAcquireFence(cmd));
        try { Check(SDL_WaitForGPUFences(gpu, true, &fence, 1)); }
        finally { SDL_ReleaseGPUFence(gpu, fence); }
    }

    public void AdvanceTo(int target, CancellationToken cancel = default, bool cacheDensity = false)
    {
        if (target < ExactStep) throw new ArgumentOutOfRangeException(nameof(target));
        if (Settings.Galaxy != null) { AdvanceGalaxy(target, cancel); return; }
        while (Step < target)
        {
            cancel.ThrowIfCancellationRequested();
            var cmd = Need(SDL_AcquireGPUCommandBuffer(gpu));
            Advance(cmd, (int)Math.Min(target - Step, BatchSize), cacheDensity && target - Step <= BatchSize);
            SubmitAndWait(cmd);
        }
    }

    public void Project(SDL_GPUCommandBuffer* cmd, SDL_GPUTexture* output, uint width, uint height,
                        Camera camera, float depth, float exposure, float rewindFraction = 0)
    {
        double sampleStep = ExactStep - rewindFraction;
        float diskLight = 0;
        var shellCenter = camera.Pivot;
        HaloView halo = default;
        if (tracking) camera = FrameGalaxy(camera, sampleStep, ref exposure, out diskLight, out halo);
        // Reuse FFT storage for the projected histogram. Round up the last clear group.
        uint pixelsNeeded = width * height * (diskLight > 0 ? 2u : 1u);
        uint alignment = pixelsNeeded > 65535 * 256 ? GroupsPerRow * 256 : 256;
        uint words = (pixelsNeeded + alignment - 1) & ~(alignment - 1);
        EnsureCapacity(words);
        float pixels = height / camera.ViewHeight;
        Vector3 normal = camera.SliceNormal;
        float offset = camera.PlaneOffset;
        Vector2 halfView = new Vector2(width + 2, height + 2) / (2 * pixels);
        float radius = 0, halfDepth = depth / 2;
        Vector4 shell = default;
        Vector3 extent = Vector3.Abs(camera.Right) * halfView.X + Vector3.Abs(camera.Up) * halfView.Y;
        bool sphere = camera.View is WebView.Volume or WebView.Shell;
        if (sphere)
        {
            // Every direction has the same support, independent of orbit. Clip the
            // work to the visible prism, keeping the sphere centered on the pivot.
            halfDepth = camera.Radius;
            if (camera.View == WebView.Shell)
            {
                var layer = camera.Shell;
                // Allow the Gaussian to fade outside the bright layer. Scale
                // its peak inversely with thickness to stabilize total light.
                halfDepth = layer.Radius + 1.37f * layer.Thickness;
                normal = camera.Forward;
                // Fade in density weighting while the initially uniform web
                // develops. Linear growth is proportional to a / a_initial.
                double growth = Settings.Scale(sampleStep) / Settings.Scale(0);
                float t = (float)Math.Min(1, Settings.Contrast * growth / 0.75);
                float emphasis = layer.Emphasis * t * t * (3 - 2*t);
                shell = new(layer.Radius, 2 / layer.Thickness, emphasis, 0.456f * halfDepth / layer.Thickness);
                if (!densityReady && layer.Emphasis > 0)
                {
                    // Step zero, rewind or a paused switch from another view.
                    Parameters seed = new() { Count = Count };
                    Dispatch(cmd, Kernel.ClearGrid, 2 * Cells / 256);
                    Dispatch(cmd, Kernel.Deposit, (Count + 127) / 128, seed);
                    Dispatch(cmd, Kernel.SampleDensity, (Count + 127) / 128, seed);
                    densityReady = true;
                }
            }
            extent = Vector3.Min(new Vector3(halfDepth), extent + Vector3.Abs(camera.Forward) * halfDepth);
        }
        else if (camera.View == WebView.Follow) extent += Vector3.Abs(camera.Forward) * halfDepth;
        else
        {
            // A periodic plane seen edge-on has infinitely many projected copies.
            // Keep a finite disk fixed during orbit, fully covering the home view.
            // Intersect its world bounds with the visible prism for faster projection.
            radius = Math.Max(0.75f, halfView.Length());
            float outer = radius * 1.25f;
            Vector3 disk = Vector3.SquareRoot(Vector3.Max(Vector3.Zero, Vector3.One - normal * normal)) * outer
                         + Vector3.Abs(normal) * halfDepth;
            float cos = Math.Abs(Vector3.Dot(normal, camera.Forward));
            float reach = outer * MathF.Sqrt(Math.Max(0, 1 - cos * cos)) + halfDepth * cos;
            extent += Vector3.Abs(camera.Forward) * reach
                    + Vector3.Abs((normal - camera.Forward * Vector3.Dot(normal, camera.Forward)) * offset);
            extent = Vector3.Min(extent, disk);
        }
        // The tapered center line integrates to 85% of the diameter or slab depth.
        float densityScale = pixels * pixels / (1024 * (float)Count * 1.7f * halfDepth);
        Parameters p = new()
        {
            Count = Count,
            Dt = rewindFraction * (float)Settings.StepSize,
            Center = new(camera.Pivot + normal * offset, halfDepth),
            Right = new(camera.Right * pixels, 0),
            Down = new(-camera.Up * pixels, 0),
            Normal = new(normal, offset),
            Extent = new(extent, sphere ? -1 : radius),
            Shell = shell,
            Layer = Vector4.UnitW,
            Width = width,
            Height = height,
            DensityScale = densityScale,
            Exposure = 1.25f * exposure
        };
        Dispatch(cmd, Kernel.ClearGrid, words / 256);
        if (halo.Blend > 0) ProjectApproach(cmd, camera.Pivot, shellCenter, halo, ref p);
        else Dispatch(cmd, Kernel.Project, (Count + 127) / 128, p);
        if (diskLight > 0) ProjectDisk(cmd, camera, pixels, diskLight, ref p);
        // The disk takes the second filter channel at birth. Ease the web
        // onto the shared broad filter first to avoid a one-frame focus jump.
        if (tracking)
        {
            float blend = Ease(1 + (sampleStep - Birth) * 512 / (10 * Settings.Resolution));
            float filterRadius = offline ? Math.Clamp(MathF.Round(height / 100f), 2, 16) : 8;
            p.Layer = new(blend, filterRadius, 0, 0);
        }
        SDL_GPUStorageTextureReadWriteBinding rw = new() { texture = output };
        var pass = Need(SDL_BeginGPUComputePass(cmd, &rw, 1, null, 0));
        SDL_BindGPUComputePipeline(pass, pipelines[(int)(diskLight > 0 ? Kernel.Galaxy : Kernel.Shade)]);
        var histogram = field;
        SDL_BindGPUComputeStorageBuffers(pass, 0, &histogram, 1);
        SDL_PushGPUComputeUniformData(cmd, 0, (nint)(&p), (uint)sizeof(Parameters));
        SDL_DispatchGPUCompute(pass, (width + 15) / 16, (height + 15) / 16, 1);
        SDL_EndGPUComputePass(pass);
    }

    public void Dispose()
    {
        DisposeGalaxy();
        if (initial != null) SDL_ReleaseGPUTransferBuffer(gpu, initial);
        if (field != null) SDL_ReleaseGPUBuffer(gpu, field);
        if (particles != null) SDL_ReleaseGPUBuffer(gpu, particles);
        foreach (var pipeline in pipelines)
            if (pipeline != null) SDL_ReleaseGPUComputePipeline(gpu, pipeline);
    }
}
