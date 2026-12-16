using System.Numerics;
using SDL;
using static SDL.SDL3;
using static GravityCloud.Renderer;

namespace GravityCloud;

// Small presets rewind from the upload buffer. Large ones regenerate the
// displacement from glass, using bounded staging space.
unsafe sealed partial class WebMesh : IDisposable
{
    uint M;
    uint Cells => M * M * M;
    const uint GroupsPerRow = 32768;
    const int GlassSteps = 40;
    // Keep long solves below the Windows GPU watchdog on integrated GPUs.
    internal int BatchSize => Count > 8_000_000 ? 1 : 8;
    enum Kernel { ClearGrid, Deposit, SampleDensity, ForwardFFT, InverseFFT, Gradient, Advance, Project, Shade, Gather, Galaxy, Adaptive, Rotation, Cooling }
    readonly SDL_GPUComputePipeline*[] pipelines = new SDL_GPUComputePipeline*[Enum.GetValues<Kernel>().Length];
    readonly SDL_GPUDevice* gpu;
    readonly bool offline;
    struct ParticleBuffers
    {
        public ParticleRange Range;
        public SDL_GPUBuffer* Positions;
        public SDL_GPUBuffer* Velocities;
    }
    readonly ParticleBuffers[] batches;
    readonly SDL_GPUTransferBuffer* initial;
    readonly Dictionary<int, Vector3[]> glassCache;
    readonly SDL_GPUShaderFormat format;
    int BlockSize => Settings.UploadCount;
    SDL_GPUBuffer* field;
    SDL_GPUBuffer* history;
    (uint Width, uint Height) historySize;
    WebAppearance? previous;
    public WebAppearance Appearance { get; set; } = WebAppearance.Live;
    uint capacity;
    uint DensityStart => capacity - Settings.DensityWords;
    bool densityReady;
    public WebSettings Settings { get; private set; }
    public long Step { get; private set; }
    uint Count => (uint)Settings.Count;

    // Matches web.comp.hlsl. Deposit and advance use Center as a subcell mesh offset.
    struct Parameters
    {
        public uint Count, Axis;
        public float Dt, Decay;
        public ParticleRange Range;
        public uint DensityStart;
        public Vector4 Center, Right, Down, Normal, Extent;
        public uint Width, Height;
        public float DensityScale, Exposure;
        public Vector4 Shell, Layer;
        public Vector4 Style;
        public Vector4 Forward;
        public Vector4 Spin;
    }

    public WebMesh(SDL_GPUDevice* device, SDL_GPUShaderFormat format, WebSettings settings,
                   Dictionary<int, Vector3[]> glassCache, bool offline = false, Action<int>? glassProgress = null)
    {
        gpu = device;
        this.offline = offline;
        this.format = format;
        this.glassCache = glassCache;
        Settings = settings;
        batches = settings.ParticleRanges().Select(r => new ParticleBuffers { Range = r }).ToArray();
        try
        {
            foreach (ref var batch in batches.AsSpan())
            {
                batch.Positions = Buffer(batch.Range.Bytes);
                batch.Velocities = Buffer(batch.Range.Bytes);
            }
            SDL_GPUTransferBufferCreateInfo upload = new()
            {
                size = (uint)BlockSize * 2 * settings.Stride,
                usage = SDL_GPUTransferBufferUsage.SDL_GPU_TRANSFERBUFFERUSAGE_UPLOAD
            };
            initial = Need(SDL_CreateGPUTransferBuffer(gpu, &upload));
            EnsureCapacity(settings.ScratchWords);
            Seed(glassProgress);
            if (settings.Galaxy != null) PrepareGalaxy();
        }
        catch { Dispose(); throw; }
    }

    void SetMesh(uint size, SDL_GPUComputePipeline*[]? local = null)
    {
        if (local == null && M == size) return;
        if (local == null) M = size;
        var target = local ?? pipelines;
        foreach (Kernel k in Enum.GetValues<Kernel>())
        {
            bool localSample = local != null && size == 128 && k == Kernel.SampleDensity;
            if (local != null && !localSample && k is not (Kernel.Deposit or Kernel.Advance or Kernel.Gradient or Kernel.InverseFFT or Kernel.ForwardFFT))
                continue;
            if (Settings.Galaxy == null && k is Kernel.Gather or Kernel.Galaxy or Kernel.Rotation or Kernel.Cooling) continue;
            bool shading = k is Kernel.Shade or Kernel.Galaxy or Kernel.Adaptive;
            if (pipelines[(int)k] != null && (k == Kernel.ClearGrid || shading)) continue;
            string name = k switch
            {
                Kernel.Shade when offline => "offline",
                Kernel.Project when offline => "projectOffline",
                _ => k.ToString()
            };
            string prefix = size == 256 && !shading && k is not (Kernel.ClearGrid or Kernel.Gather or Kernel.Rotation or Kernel.Cooling)
                ? "web256" : "web";
            if (local != null && (size == 32 || localSample || k is Kernel.Deposit or Kernel.Advance)) prefix = $"local{size}";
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
                        Kernel.Shade or Kernel.Galaxy or Kernel.Adaptive => 16,
                        Kernel.ClearGrid => 256,
                        Kernel.ForwardFFT or Kernel.InverseFFT => size / 2,
                        _ => 128
                    },
                    threadcount_y = shading ? 16u : 1,
                    threadcount_z = 1,
                    num_readwrite_storage_buffers = BufferCount(k, local != null),
                    num_readwrite_storage_textures = shading ? 1u : 0,
                    num_readonly_storage_buffers = shading ? 1u : 0,
                    num_uniform_buffers = k is Kernel.ClearGrid or Kernel.Gradient ? 0u : 1
                };
                var next = Need(SDL_CreateGPUComputePipeline(gpu, &info));
                if (target[(int)k] != null) SDL_ReleaseGPUComputePipeline(gpu, target[(int)k]);
                target[(int)k] = next;
            }
        }
    }

    // u0 is the mesh, u1 positions and u2 velocities. The local density
    // pass writes velocity.w so the parent density in position.w survives.
    static uint BufferCount(Kernel k, bool local) => k switch
    {
        Kernel.Advance or Kernel.Project or Kernel.Rotation or Kernel.Cooling => 3,
        Kernel.SampleDensity when local => 3,
        Kernel.Deposit or Kernel.SampleDensity or Kernel.Gather => 2,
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
        words = checked(words + Settings.DensityWords);
        if (words <= capacity) return;
        var next = Buffer(checked(words * 4));
        if (field != null) SDL_ReleaseGPUBuffer(gpu, field);
        field = next;
        capacity = words;
        if (Settings.Compact) densityReady = fineDensityReady = false;
    }

    void Stage(Vector4[] seed)
    {
        if (seed.Length != 2 * BlockSize) throw new ArgumentException("Incorrect particle upload size.");
        nint mapped = SDL_MapGPUTransferBuffer(gpu, initial, false);
        Check(mapped != 0);
        if (Settings.Compact)
        {
            var packed = new Span<Vector3>((void*)mapped, seed.Length);
            for (int i = 0; i < seed.Length; i++) packed[i] = seed[i].AsVector3();
        }
        else seed.CopyTo(new Span<Vector4>((void*)mapped, seed.Length));
        SDL_UnmapGPUTransferBuffer(gpu, initial);
    }

    void UploadBlock(int first)
    {
        int length = Math.Min(Settings.Count - first, BlockSize);
        for (int sent = 0; sent < length;)
        {
            ref var batch = ref batches[(first + sent) / Settings.ParticlesPerBuffer];
            int offset = first + sent - batch.Range.First;
            int n = Math.Min(length - sent, batch.Range.Length - offset);
            UploadPair(initial, BlockSize, offset, n, batch.Positions, batch.Velocities, sent, batch.Range.Stride);
            sent += n;
        }
    }

    // Each staging buffer holds two equal-size arrays, including any padding
    // after the last partial block. Both destinations start at the same index.
    void UploadPair(SDL_GPUTransferBuffer* upload, int capacityPerArray, int first, int count,
                    SDL_GPUBuffer* positionBuffer, SDL_GPUBuffer* velocityBuffer, int sourceOffset = 0, uint stride = 16)
    {
        var cmd = Need(SDL_AcquireGPUCommandBuffer(gpu));
        var copy = Need(SDL_BeginGPUCopyPass(cmd));
        SDL_GPUTransferBufferLocation src = new() { transfer_buffer = upload, offset = (uint)sourceOffset * stride };
        SDL_GPUBufferRegion dst = new() { buffer = positionBuffer, offset = (uint)first * stride, size = (uint)count * stride };
        SDL_UploadToGPUBuffer(copy, &src, &dst, false);
        src.offset += (uint)capacityPerArray * stride;
        dst.buffer = velocityBuffer;
        SDL_UploadToGPUBuffer(copy, &src, &dst, false);
        SDL_EndGPUCopyPass(copy);
        SubmitAndWait(cmd);
    }

    internal void Initialize(Vector4[] seed)
    {
        if (BlockSize != Count) throw new InvalidOperationException("Custom seeds require a full upload buffer.");
        Stage(seed);
        Rewind();
    }

    void Seed(Action<int>? progress)
    {
        Vector3[]? glass = null;
        var block = new Vector4[2 * BlockSize];
        if (Settings.Glass && (Settings.StreamGlass || !glassCache.TryGetValue(Settings.Count, out glass)))
        {
            // Both gravity resolutions start from the same normalized glass.
            SetMesh(WebSettings.GlassMesh);
            CreateGlass(block, progress);
            if (Settings.StreamGlass) glass = new Vector3[BlockSize];
            else
            {
                glass = WebSeed.OrderGlass(Settings.Count, block, (first, points) => DownloadParticles(first, points));
                glassCache.Add(Settings.Count, glass);
            }
        }
        SetMesh((uint)Settings.Mesh);
        var displacement = WebSeed.Field(Settings.Contrast, Settings.Seed, Settings.Field);
        int nextTail = 0;
        Span<Vector4> tail = stackalloc Vector4[2];
        for (int first = 0; first < Count; first += BlockSize)
        {
            if (Settings.StreamGlass)
            {
                // Read each relaxed block once before replacing it in place.
                int n = Math.Min(Settings.Count - first, BlockSize);
                DownloadParticles(first, block.AsSpan(0, n));
                for (int j = 0; j < n; j++) glass![j] = block[j].AsVector3() / WebSettings.GlassMesh;
            }
            WebSeed.Fill(Settings, glass, displacement, first, block, Settings.StreamGlass ? first : 0);
            Stage(block);
            UploadBlock(first);
            if (Settings.StreamGlass && first % WebSeed.GlassRun == 0)
                progress?.Invoke(90 + (int)(10L * first / Settings.Count));
            // Check every large allocation before starting a long render.
            while (BlockSize < Count && nextTail < batches.Length)
            {
                ref var batch = ref batches[nextTail];
                int last = batch.Range.First + batch.Range.Length - 1 - first;
                if (last >= BlockSize) break;
                uint offset = batch.Range.Bytes - batch.Range.Stride;
                Download(batch.Positions, tail[..1], offset, packedW: 1);
                Download(batch.Velocities, tail[1..], offset, packedW: 0);
                if (tail[0] != block[last] || tail[1] != block[last + BlockSize])
                    throw new InvalidOperationException($"Particle buffer {nextTail} differs from the upload. Try a smaller particle count.");
                nextTail++;
            }
        }
        if (Settings.StreamGlass) progress?.Invoke(100);
    }

    public void Rewind(Action<int>? progress = null)
    {
        Step = 0;
        previous = null;
        ResetGalaxy();
        densityReady = false;
        if (BlockSize == Count) UploadBlock(0);
        else Seed(progress);
    }

    // A null compute list requests immediate submission per dispatch. This
    // bounds GPU watchdog exposure even when refinement, rotation and cooling
    // would otherwise run together in a single multi-second command buffer.
    SDL_GPUCommandBuffer* BeginCompute() =>
        batches.Length > 1 ? null : Need(SDL_AcquireGPUCommandBuffer(gpu));

    void EndCompute(SDL_GPUCommandBuffer* cmd)
    {
        if (cmd != null) SubmitAndWait(cmd);
    }

    // Finish a phase for all batches before consuming its result. Grid solves
    // and reductions are dispatched once, with the full count for normalization.
    void DispatchParticles(SDL_GPUCommandBuffer* cmd, Kernel k, Parameters parameters, SDL_GPUComputePipeline*[]? local = null)
    {
        // A compact run saves one value per cell instead of one per body.
        if (Settings.Compact && k == Kernel.SampleDensity)
        {
            uint cells = local == null ? Cells : 128u*128*128;
            Dispatch(cmd, k, cells / 128, parameters, local);
            return;
        }
        for (int i = 0; i < batches.Length; i++)
        {
            uint n = k == Kernel.Gather ? SampleCount : (uint)batches[i].Range.Length;
            Dispatch(cmd, k, (n + 127) / 128, parameters, local, batch: i);
        }
        // Tracers sample each force field once and never deposit mass.
        if (k == Kernel.Advance && ActiveTracers > 0)
        {
            parameters.Count = (uint)Settings.Galaxy!.Tracers;
            parameters.Axis = ActiveTracers;
            Dispatch(cmd, k, (ActiveTracers + 127) / 128, parameters, local, tracers: true);
        }
    }

    void Dispatch(SDL_GPUCommandBuffer* cmd, Kernel k, uint groups, Parameters parameters = default,
        SDL_GPUComputePipeline*[]? local = null, bool tracers = false, int batch = 0)
    {
        bool immediate = cmd == null;
        if (immediate) cmd = Need(SDL_AcquireGPUCommandBuffer(gpu));
        ref var data = ref batches[batch];
        parameters.Range = tracers ? new(0, (int)parameters.Count) : data.Range;
        parameters.DensityStart = DensityStart + (local != null && k == Kernel.SampleDensity ? Cells : 0);
        SDL_GPUStorageBufferReadWriteBinding* buffers = stackalloc SDL_GPUStorageBufferReadWriteBinding[3];
        buffers[0] = new() { buffer = field };
        buffers[1] = new() { buffer = tracers ? diskPositions : data.Positions };
        buffers[2] = new() { buffer = tracers ? diskVelocities : data.Velocities };
        var pass = Need(SDL_BeginGPUComputePass(cmd, null, 0, buffers, BufferCount(k, local != null)));
        SDL_BindGPUComputePipeline(pass, (local ?? pipelines)[(int)k]);
        if (k is not (Kernel.ClearGrid or Kernel.Gradient))
            SDL_PushGPUComputeUniformData(cmd, 0, (nint)(&parameters), (uint)sizeof(Parameters));
        // Grid passes use whole rows. Particle passes bounds-check the final row.
        if (groups > 65535)
        {
            SDL_DispatchGPUCompute(pass, GroupsPerRow, (groups + GroupsPerRow - 1) / GroupsPerRow, 1);
        }
        else SDL_DispatchGPUCompute(pass, groups, 1, 1);
        SDL_EndGPUComputePass(pass);
        if (immediate) SubmitAndWait(cmd);
    }

    public void Advance(SDL_GPUCommandBuffer* cmd, int steps, bool cacheDensity)
    {
        if (steps < 0) throw new ArgumentOutOfRangeException(nameof(steps));
        float dt = (float)Settings.StepSize;
        if (steps == 0) return;
        if (Settings.Galaxy != null) throw new InvalidOperationException("Use AdvanceTo for Galaxy mode.");
        // A compact frame samples at the final positions. Deposit after the
        // drift in Project, independent of screen resizing and preview gaps.
        if (Settings.Compact) cacheDensity = false;
        Solve(batches.Length > 1 ? null : cmd, steps, dt, MathF.Exp(-0.5f * dt), cacheDensity: cacheDensity);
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
            DispatchParticles(cmd, Kernel.Deposit, p);
            // Shell and the density palettes sample on the last solve before
            // drawing, so the estimate lags the interpolated position by at most one step.
            if (cacheDensity && i == steps - 1)
                DispatchParticles(cmd, Kernel.SampleDensity, p);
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
            DispatchParticles(cmd, Kernel.Advance, p);
        }
    }

    void CreateGlass(Vector4[] seed, Action<int>? progress)
    {
        // Start from uniform independent points. Damped, repulsive PM steps remove
        // large-scale shot noise without imposing rows or a preferred orientation.
        progress?.Invoke(0);
        var random = new Random(781);
        if (Settings.StreamGlass) UploadSortedRuns(random, seed, progress);
        else
        {
            for (int i = 0; i < Settings.Count; ++i)
                seed[i] = new(random.NextSingle() * M, random.NextSingle() * M, random.NextSingle() * M, 1);
            Stage(seed);
            UploadBlock(0);
        }
        for (int start = 0; start < GlassSteps; start += BatchSize)
        {
            // Shorten the drift as the glass settles.
            var cmd = BeginCompute();
            Solve(cmd, BatchSize, 0.28f - (start / 8) * 0.04f, 0.76f, start);
            EndCompute(cmd);
            int pct = (start + BatchSize) * 100 / GlassSteps;
            progress?.Invoke(Settings.StreamGlass ? 30 + 60*pct/100 : pct);
        }
    }

    void UploadSortedRuns(Random random, Vector4[] seed, Action<int>? progress)
    {
        int run = Math.Min(WebSeed.GlassRun, Settings.Count);
        var input = new Vector3[run];
        var sorted = new Vector3[run];
        for (int start = 0; start < Settings.Count; start += run)
        {
            int count = Math.Min(run, Settings.Count - start);
            WebSeed.SortedRandom(random, input.AsSpan(0, count), sorted.AsSpan(0, count));
            for (int first = 0; first < count; first += BlockSize)
            {
                int length = Math.Min(BlockSize, count - first);
                for (int j = 0; j < length; j++) seed[j] = new(sorted[first+j], 1);
                Stage(seed);
                UploadBlock(start + first);
            }
            progress?.Invoke((int)(30L * (start + count) / Settings.Count));
        }
    }

    void DownloadParticles(int first, Span<Vector4> values, bool velocities = false)
    {
        while (!values.IsEmpty)
        {
            ref var batch = ref batches[first / Settings.ParticlesPerBuffer];
            int offset = first - batch.Range.First;
            int n = Math.Min(Math.Min(batch.Range.Length - offset, BlockSize), values.Length);
            Download(velocities ? batch.Velocities : batch.Positions, values[..n], (uint)offset * batch.Range.Stride,
                packedW: velocities ? 0 : 1);
            first += n;
            values = values[n..];
        }
    }

    // Used during glass preparation and numerical checks.
    internal void ReadPositions(Span<Vector4> points)
    {
        if (points.Length != Count) throw new ArgumentException("Expected one position per particle.");
        DownloadParticles(0, points);
    }

    internal void ReadVelocities(Span<Vector4> values)
    {
        if (values.Length != Count) throw new ArgumentException("Expected one velocity per particle.");
        DownloadParticles(0, values, velocities: true);
    }

    void Download(SDL_GPUBuffer* source, Span<Vector4> points, uint offset = 0, float? packedW = null)
    {
        bool compact = Settings.Compact && packedW.HasValue;
        SDL_GPUTransferBufferCreateInfo info = new()
        {
            size = (uint)points.Length * (compact ? 12u : 16u), usage = SDL_GPUTransferBufferUsage.SDL_GPU_TRANSFERBUFFERUSAGE_DOWNLOAD
        };
        var read = Need(SDL_CreateGPUTransferBuffer(gpu, &info));
        try
        {
            var cmd = Need(SDL_AcquireGPUCommandBuffer(gpu));
            var copy = Need(SDL_BeginGPUCopyPass(cmd));
            SDL_GPUBufferRegion src = new() { buffer = source, offset = offset, size = info.size };
            SDL_GPUTransferBufferLocation dst = new() { transfer_buffer = read };
            SDL_DownloadFromGPUBuffer(copy, &src, &dst);
            SDL_EndGPUCopyPass(copy);
            SubmitAndWait(cmd);
            nint mapped = SDL_MapGPUTransferBuffer(gpu, read, false);
            Check(mapped != 0);
            try
            {
                if (compact)
                {
                    var data = new ReadOnlySpan<Vector3>((void*)mapped, points.Length);
                    for (int i = 0; i < data.Length; i++) points[i] = new(data[i], packedW.GetValueOrDefault());
                }
                else new ReadOnlySpan<Vector4>((void*)mapped, points.Length).CopyTo(points);
            }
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
            var cmd = BeginCompute();
            Advance(cmd, (int)Math.Min(target - Step, BatchSize), cacheDensity && target - Step <= BatchSize);
            EndCompute(cmd);
        }
    }

    public void Project(SDL_GPUCommandBuffer* frame, SDL_GPUTexture* output, uint width, uint height,
                        Camera camera, float depth, float exposure, float rewindFraction = 0)
    {
        // The renderer retains the frame command buffer for shading and presentation.
        var cmd = batches.Length > 1 ? null : frame;
        double sampleStep = ExactStep - rewindFraction;
        float diskLight = 0;
        var shellCenter = camera.Pivot;
        HaloView halo = default;
        if (tracking) camera = FrameGalaxy(camera, sampleStep, ref exposure, out diskLight, out halo);
        // Reuse FFT storage for the projected histogram. Round up the last clear group.
        bool adaptive = Appearance.Palette != WebPalette.Classic;
        uint webPlanes = (adaptive ? 3u : 1u) * Settings.HistogramWordsPerChannel;
        uint wordsNeeded = checked(width * height * (webPlanes + (diskLight > 0 ? 1u : 0u)));
        uint alignment = wordsNeeded > 65535 * 256 ? GroupsPerRow * 256 : 256;
        uint words = checked(wordsNeeded + alignment - 1) & ~(alignment - 1);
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
        if (!densityReady && NeedsDensity(camera))
        {
            Parameters seed = new() { Count = Count };
            Dispatch(cmd, Kernel.ClearGrid, 2 * Cells / 256);
            DispatchParticles(cmd, Kernel.Deposit, seed);
            DispatchParticles(cmd, Kernel.SampleDensity, seed);
            densityReady = true;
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
            Style = new((int)Appearance.Palette, Appearance.Sharpness, Appearance.Glow, 0),
            Forward = new(camera.Forward, 0),
            Width = width,
            Height = height,
            DensityScale = densityScale,
            Exposure = 1.25f * exposure
        };
        // Compact lighting also needs the exact patch center during the zoom.
        p.Spin = new(center, 0);
        // Only the optional instantaneous kick needs a transition in velocity tint.
        if (tracking && Galaxy.RotateHalo && Galaxy.SpinSteps == 0 && Appearance.Palette == WebPalette.Adaptive)
        {
            float window = 1 - Ease(Math.Abs(sampleStep - Birth) * 512 / (1.5 * Settings.Resolution));
            p.Spin = new(center, window * Math.Min(1, Math.Abs(Galaxy.Spin)));
            p.Forward.W = 128f / (M * Galaxy.DiskRadius);
        }
        if (halo.Blend > 0 && Galaxy.Refine && Galaxy.FineLight > 0 && !fineDensityReady)
            SampleFineDensity(cmd);
        Dispatch(cmd, Kernel.ClearGrid, words / 256);
        if (halo.Blend > 0) ProjectApproach(cmd, camera.Pivot, shellCenter, halo, ref p);
        else DispatchParticles(cmd, Kernel.Project, p);
        // Tracers always use a single word, after all the web channels.
        p.Axis = webPlanes;
        if (diskLight > 0) ProjectDisk(cmd, camera, pixels, diskLight, sampleStep, ref p);
        p.Layer = default; // This uniform now holds the filter settings.
        // The disk takes the second filter channel at birth. Ease the web
        // onto the shared broad filter first to avoid a one-frame focus jump.
        if (tracking)
        {
            float blend = Ease(1 + (sampleStep - Birth) * 512 / (10 * Settings.Resolution));
            float filterRadius = offline ? Math.Clamp(MathF.Round(height / 100f), 2, 16) : 8;
            p.Layer = new(blend, filterRadius, 0, diskLight > 0 ? 1 : 0);
        }
        p.Layer.Z = Appearance.Highlights;
        // The optional temporal filter reads only the preceding unfiltered frame.
        // Keep a dummy binding when disabled so all shader layouts match.
        (uint Width, uint Height) size = Appearance.TemporalSmoothing > 0 ? (width, height) : (1u, 1u);
        if (historySize != size)
        {
            var next = Buffer(checked(size.Width * size.Height * 4));
            if (history != null) SDL_ReleaseGPUBuffer(gpu, history);
            history = next;
            historySize = size;
            previous = null;
        }
        p.Style.W = Appearance.TemporalSmoothing == 0 ? 0 :
            previous == Appearance ? Appearance.TemporalSmoothing * .5f : -1;
        previous = Appearance;
        SDL_GPUStorageTextureReadWriteBinding rw = new() { texture = output };
        SDL_GPUStorageBufferReadWriteBinding past = new() { buffer = history };
        cmd = frame;
        var pass = Need(SDL_BeginGPUComputePass(cmd, &rw, 1, &past, 1));
        Kernel shade = adaptive ? Kernel.Adaptive : diskLight > 0 ? Kernel.Galaxy : Kernel.Shade;
        SDL_BindGPUComputePipeline(pass, pipelines[(int)shade]);
        var histogram = field;
        SDL_BindGPUComputeStorageBuffers(pass, 0, &histogram, 1);
        SDL_PushGPUComputeUniformData(cmd, 0, (nint)(&p), (uint)sizeof(Parameters));
        SDL_DispatchGPUCompute(pass, (width + 15) / 16, (height + 15) / 16, 1);
        SDL_EndGPUComputePass(pass);
    }

    public bool NeedsDensity(Camera camera) => (camera.View == WebView.Shell && camera.Shell.Emphasis > 0)
        || Appearance.Palette is WebPalette.Adaptive or WebPalette.Density;

    public void Dispose()
    {
        DisposeGalaxy();
        if (history != null) SDL_ReleaseGPUBuffer(gpu, history);
        if (initial != null) SDL_ReleaseGPUTransferBuffer(gpu, initial);
        if (field != null) SDL_ReleaseGPUBuffer(gpu, field);
        foreach (var batch in batches)
        {
            if (batch.Positions != null) SDL_ReleaseGPUBuffer(gpu, batch.Positions);
            if (batch.Velocities != null) SDL_ReleaseGPUBuffer(gpu, batch.Velocities);
        }
        foreach (var pipeline in pipelines)
            if (pipeline != null) SDL_ReleaseGPUComputePipeline(gpu, pipeline);
    }
}
