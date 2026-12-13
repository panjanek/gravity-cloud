using System.Numerics;
using SDL;
using static SDL.SDL3;
using static GravityCloud.Renderer;

namespace GravityCloud;

// All passes share the renderer's device and queue. Only the initial lattice
// crosses the CPU/GPU boundary. The upload buffer also serves as a rewind point.
unsafe sealed class WebMesh : IDisposable
{
    const uint M = WebSettings.Mesh, Cells = M * M * M;
    enum Kernel { ClearGrid, Deposit, ForwardFFT, InverseFFT, Gradient, Advance, Project, Shade }
    readonly SDL_GPUComputePipeline*[] pipelines = new SDL_GPUComputePipeline*[8];
    readonly SDL_GPUDevice* gpu;
    readonly SDL_GPUBuffer* particles;
    readonly SDL_GPUTransferBuffer* initial;
    SDL_GPUBuffer* field;
    uint capacity;
    public WebSettings Settings { get; }
    public int Step { get; private set; }
    uint Count => (uint)Settings.Count;
    uint Bytes => Count * 32;

    // Matches web.comp.hlsl. The first 16 bytes are sufficient for the force solver.
    struct Parameters
    {
        public uint Count, Axis;
        public float Dt, Decay;
        public Vector4 Center, Right, Down, Normal, Extent;
        public uint Width, Height;
        public float Gain, Reserved;
    }

    public WebMesh(SDL_GPUDevice* device, SDL_GPUShaderFormat format, WebSettings settings)
    {
        gpu = device;
        Settings = settings;
        try
        {
            foreach (Kernel k in Enum.GetValues<Kernel>())
            {
                string name = k.ToString();
                byte[] bytes = LoadShader($"web.{char.ToLowerInvariant(name[0])}{name[1..]}.comp", format);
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
                            Kernel.Shade => 16,
                            Kernel.ClearGrid => 256,
                            Kernel.ForwardFFT or Kernel.InverseFFT => M / 2,
                            _ => 128
                        },
                        threadcount_y = k == Kernel.Shade ? 16u : 1,
                        threadcount_z = 1,
                        num_readwrite_storage_buffers = BufferCount(k),
                        num_readwrite_storage_textures = k == Kernel.Shade ? 1u : 0,
                        num_readonly_storage_buffers = k == Kernel.Shade ? 1u : 0,
                        num_uniform_buffers = k is Kernel.ClearGrid or Kernel.Gradient ? 0u : 1
                    };
                    pipelines[(int)k] = Need(SDL_CreateGPUComputePipeline(gpu, &info));
                }
            }
            particles = Buffer(Bytes);
            SDL_GPUTransferBufferCreateInfo upload = new()
            {
                size = Bytes,
                usage = SDL_GPUTransferBufferUsage.SDL_GPU_TRANSFERBUFFERUSAGE_UPLOAD
            };
            initial = Need(SDL_CreateGPUTransferBuffer(gpu, &upload));
            var seed = WebSeed.Bodies(settings);
            nint mapped = SDL_MapGPUTransferBuffer(gpu, initial, false);
            Check(mapped != 0);
            seed.CopyTo(new Span<Vector4>((void*)mapped, seed.Length));
            SDL_UnmapGPUTransferBuffer(gpu, initial);
            EnsureCapacity(5 * Cells);
            Rewind();
        }
        catch { Dispose(); throw; }
    }

    static uint BufferCount(Kernel k) => k switch
    {
        Kernel.Shade => 0,
        Kernel.Deposit or Kernel.Advance or Kernel.Project => 2,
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
    }

    void Dispatch(SDL_GPUCommandBuffer* cmd, Kernel k, uint groups, Parameters parameters = default)
    {
        SDL_GPUStorageBufferReadWriteBinding* buffers = stackalloc SDL_GPUStorageBufferReadWriteBinding[2];
        buffers[0] = new() { buffer = field };
        buffers[1] = new() { buffer = particles };
        var pass = Need(SDL_BeginGPUComputePass(cmd, null, 0, buffers, BufferCount(k)));
        SDL_BindGPUComputePipeline(pass, pipelines[(int)k]);
        if (k is not (Kernel.ClearGrid or Kernel.Gradient))
            SDL_PushGPUComputeUniformData(cmd, 0, (nint)(&parameters), k == Kernel.Project ? (uint)sizeof(Parameters) : 16);
        SDL_DispatchGPUCompute(pass, groups, 1, 1);
        SDL_EndGPUComputePass(pass);
    }

    public void Advance(SDL_GPUCommandBuffer* cmd, int steps)
    {
        if (steps < 0 || steps > WebSettings.Steps - Step) throw new ArgumentOutOfRangeException(nameof(steps));
        float dt = (float)WebSettings.StepSize;
        Parameters p = new() { Count = Count, Dt = dt, Decay = MathF.Exp(-0.5f * dt) };
        for (int i = 0; i < steps; i++)
        {
            // Periodic CIC deposition, three separable FFTs in each direction,
            // then centered force differences and a staggered kick/drift in log(a).
            Dispatch(cmd, Kernel.ClearGrid, 2 * Cells / 256);
            Dispatch(cmd, Kernel.Deposit, (Count + 127) / 128, p);
            for (p.Axis = 0; p.Axis < 3; p.Axis++) Dispatch(cmd, Kernel.ForwardFFT, M * M, p);
            for (int axis = 2; axis >= 0; axis--)
            {
                p.Axis = (uint)axis;
                Dispatch(cmd, Kernel.InverseFFT, M * M, p);
            }
            Dispatch(cmd, Kernel.Gradient, Cells / 128);
            Dispatch(cmd, Kernel.Advance, (Count + 127) / 128, p);
            Step++;
        }
    }

    public void AdvanceTo(int target)
    {
        if (target < Step || target > WebSettings.Steps) throw new ArgumentOutOfRangeException(nameof(target));
        while (Step < target)
        {
            var cmd = Need(SDL_AcquireGPUCommandBuffer(gpu));
            Advance(cmd, Math.Min(target - Step, 8));
            var fence = Need(SDL_SubmitGPUCommandBufferAndAcquireFence(cmd));
            Check(SDL_WaitForGPUFences(gpu, true, &fence, 1));
            SDL_ReleaseGPUFence(gpu, fence);
        }
    }

    public void Project(SDL_GPUCommandBuffer* cmd, SDL_GPUTexture* output, uint width, uint height,
                        Camera camera, float depth, float exposure)
    {
        // Reuse FFT storage for the projected histogram. Round up the last clear group.
        uint words = (width * height + 255) & ~255u;
        EnsureCapacity(words);
        float pixels = height / camera.ViewHeight;
        Vector3 extent = Vector3.Abs(camera.Right) * ((width + 2) / pixels)
                       + Vector3.Abs(camera.Up) * ((height + 2) / pixels)
                       + Vector3.Abs(camera.Forward) * depth;
        // The depth taper integrates to 0.85 of the slab. The 9x9 filter sums to 625.
        float gain = 1.25f * exposure * pixels * pixels / (625 * 1024 * (float)Count * 0.85f * depth);
        Parameters p = new()
        {
            Count = Count,
            Center = new(camera.Pivot, depth / 2),
            Right = new(camera.Right * pixels, 0),
            Down = new(-camera.Up * pixels, 0),
            Normal = new(camera.Forward, 0),
            Extent = new(extent / 2, 0),
            Width = width,
            Height = height,
            Gain = gain
        };
        Dispatch(cmd, Kernel.ClearGrid, words / 256);
        Dispatch(cmd, Kernel.Project, (Count + 127) / 128, p);
        SDL_GPUStorageTextureReadWriteBinding rw = new() { texture = output };
        var pass = Need(SDL_BeginGPUComputePass(cmd, &rw, 1, null, 0));
        SDL_BindGPUComputePipeline(pass, pipelines[(int)Kernel.Shade]);
        var histogram = field;
        SDL_BindGPUComputeStorageBuffers(pass, 0, &histogram, 1);
        SDL_PushGPUComputeUniformData(cmd, 0, (nint)(&p), (uint)sizeof(Parameters));
        SDL_DispatchGPUCompute(pass, (width + 15) / 16, (height + 15) / 16, 1);
        SDL_EndGPUComputePass(pass);
    }

    public void Dispose()
    {
        if (initial != null) SDL_ReleaseGPUTransferBuffer(gpu, initial);
        if (field != null) SDL_ReleaseGPUBuffer(gpu, field);
        if (particles != null) SDL_ReleaseGPUBuffer(gpu, particles);
        foreach (var pipeline in pipelines)
            if (pipeline != null) SDL_ReleaseGPUComputePipeline(gpu, pipeline);
    }
}
