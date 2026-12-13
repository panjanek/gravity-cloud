using System.Numerics;
using SDL;
using static SDL.SDL3;
using static SDL.SDL_GPUTransferBufferUsage;
using static GravityCloud.Renderer;

namespace GravityCloud;

// A separate logical device keeps the compute fence out of the vsynced presentation queue.
// Exactly one simulation can use the walk at a time. Each evaluation waits for its own fence.
unsafe sealed class GpuWalk : IDisposable
{
    readonly record struct PackedNode(Vector4 CenterAndSide2, int Start, int End, int Next, int Pad);
    readonly record struct Parameters(int Count, int Used, float Theta2, float Eps2);

    readonly SDL_GPUDevice* gpu;
    readonly SDL_GPUComputePipeline* pipeline;
    public string Traversal { get; } = "bounds";
    SDL_GPUBuffer* nodes, positions, results;
    SDL_GPUTransferBuffer* upload, download;
    uint nodeCapacity, bodyCapacity;

    public GpuWalk(string backend)
    {
        var format = ShaderFormat(backend);
        gpu = Need(SDL_CreateGPUDevice(format, false, backend));
        try
        {
            if (format == SDL_GPUShaderFormat.SDL_GPU_SHADERFORMAT_DXIL)
            {
                pipeline = CreatePipeline("walk.comp.wave", format);
                if (pipeline != null) Traversal = "wave";
            }
            if (pipeline == null) pipeline = Need(CreatePipeline("walk.comp", format));
        }
        catch { SDL_DestroyGPUDevice(gpu); throw; }
    }

    SDL_GPUComputePipeline* CreatePipeline(string name, SDL_GPUShaderFormat format)
    {
        byte[] bytes = LoadShader(name, format);
        fixed (byte* code = bytes, entry = format == SDL_GPUShaderFormat.SDL_GPU_SHADERFORMAT_MSL ? "main0"u8 : "main"u8)
        {
            SDL_GPUComputePipelineCreateInfo info = new()
            {
                code = code, code_size = (nuint)(bytes.Length - 1), format = format, entrypoint = entry,
                threadcount_x = 128, threadcount_y = 1, threadcount_z = 1,
                num_readonly_storage_buffers = 2, num_readwrite_storage_buffers = 1, num_uniform_buffers = 1
            };
            return SDL_CreateGPUComputePipeline(gpu, &info);
        }
    }

    SDL_GPUBuffer* Buffer(uint size, SDL_GPUBufferUsageFlags usage)
    {
        SDL_GPUBufferCreateInfo info = new() { size = size, usage = usage };
        return Need(SDL_CreateGPUBuffer(gpu, &info));
    }

    SDL_GPUTransferBuffer* Transfer(uint size, SDL_GPUTransferBufferUsage usage)
    {
        SDL_GPUTransferBufferCreateInfo info = new() { size = size, usage = usage };
        return Need(SDL_CreateGPUTransferBuffer(gpu, &info));
    }

    void EnsureCapacity(uint nodeBytes, uint bodyBytes)
    {
        if (nodeBytes <= nodeCapacity && bodyBytes <= bodyCapacity) return;
        uint nb = BitOperations.RoundUpToPowerOf2(Math.Max(nodeCapacity, nodeBytes));
        uint pb = BitOperations.RoundUpToPowerOf2(Math.Max(bodyCapacity, bodyBytes));
        ReleaseBuffers();
        nodes = Buffer(nb, SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_COMPUTE_STORAGE_READ);
        positions = Buffer(pb, SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_COMPUTE_STORAGE_READ);
        results = Buffer(pb, SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_COMPUTE_STORAGE_WRITE);
        upload = Transfer(checked(nb + pb), SDL_GPU_TRANSFERBUFFERUSAGE_UPLOAD);
        download = Transfer(pb, SDL_GPU_TRANSFERBUFFERUSAGE_DOWNLOAD);
        nodeCapacity = nb;
        bodyCapacity = pb;
    }

    static Vector4 Pack(Vec v, float w = 0) => new((float)v.X, (float)v.Y, (float)v.Z, w);

    public double Evaluate(ReadOnlySpan<Octree.Node> tree, Vec[] sorted, int[] ids, Vec[] acceleration,
                           double theta2, double eps2)
    {
        int used = tree.Length;
        uint nb = checked((uint)((used + 1) * sizeof(PackedNode)));
        uint pb = checked((uint)(sorted.Length * sizeof(Vector4)));
        EnsureCapacity(nb, pb);
        byte* mapped = Need((byte*)SDL_MapGPUTransferBuffer(gpu, upload, false));
        var packed = (PackedNode*)mapped;
        for (int i = 0; i < tree.Length; ++i)
        {
            ref readonly var v = ref tree[i];
            packed[i] = new(Pack(v.Center, (float)v.Side2), v.Start, v.End, i + v.Skip, 0);
        }
        // Sentinel flushes the last run of direct particles, including leaf-only trees.
        packed[used] = new(default, sorted.Length, sorted.Length, used + 1, 0);
        var targets = (Vector4*)(mapped + nb);
        for (int i = 0; i < sorted.Length; ++i) targets[i] = Pack(sorted[i]);
        SDL_UnmapGPUTransferBuffer(gpu, upload);

        Dispatch(nb, pb, new(sorted.Length, used, (float)theta2, (float)eps2));

        var read = Need((Vector4*)SDL_MapGPUTransferBuffer(gpu, download, false));
        double potential = 0;
        for (int j = 0; j < ids.Length; ++j)
        {
            Vector4 a = read[j];
            acceleration[ids[j]] = new Vec(a.X, a.Y, a.Z);
            potential += a.W;
        }
        SDL_UnmapGPUTransferBuffer(gpu, download);
        // The shader returns potential per unit target mass, with each pair counted twice.
        return potential * 0.5 / ids.Length;
    }

    void Upload(SDL_GPUCopyPass* copy, uint offset, SDL_GPUBuffer* buffer, uint size)
    {
        SDL_GPUTransferBufferLocation src = new() { transfer_buffer = upload, offset = offset };
        SDL_GPUBufferRegion dst = new() { buffer = buffer, size = size };
        SDL_UploadToGPUBuffer(copy, &src, &dst, false);
    }

    void Dispatch(uint nb, uint pb, Parameters parameters)
    {
        var cmd = Need(SDL_AcquireGPUCommandBuffer(gpu));
        try
        {
            var copy = Need(SDL_BeginGPUCopyPass(cmd));
            Upload(copy, 0, nodes, nb);
            Upload(copy, nb, positions, pb);
            SDL_EndGPUCopyPass(copy);

            SDL_GPUStorageBufferReadWriteBinding rw = new() { buffer = results };
            var pass = Need(SDL_BeginGPUComputePass(cmd, null, 0, &rw, 1));
            SDL_BindGPUComputePipeline(pass, pipeline);
            SDL_GPUBuffer** inputs = stackalloc SDL_GPUBuffer*[2] { nodes, positions };
            SDL_BindGPUComputeStorageBuffers(pass, 0, inputs, 2);
            SDL_PushGPUComputeUniformData(cmd, 0, (nint)(&parameters), (uint)sizeof(Parameters));
            SDL_DispatchGPUCompute(pass, ((uint)parameters.Count + 127) / 128, 1, 1);
            SDL_EndGPUComputePass(pass);

            copy = Need(SDL_BeginGPUCopyPass(cmd));
            SDL_GPUBufferRegion src = new() { buffer = results, size = pb };
            SDL_GPUTransferBufferLocation dst = new() { transfer_buffer = download };
            SDL_DownloadFromGPUBuffer(copy, &src, &dst);
            SDL_EndGPUCopyPass(copy);
        }
        catch
        {
            SDL_CancelGPUCommandBuffer(cmd);
            throw;
        }
        var fence = Need(SDL_SubmitGPUCommandBufferAndAcquireFence(cmd));
        try { Check(SDL_WaitForGPUFences(gpu, true, &fence, 1)); }
        finally { SDL_ReleaseGPUFence(gpu, fence); }
    }

    void ReleaseBuffers()
    {
        if (nodes != null) SDL_ReleaseGPUBuffer(gpu, nodes);
        if (positions != null) SDL_ReleaseGPUBuffer(gpu, positions);
        if (results != null) SDL_ReleaseGPUBuffer(gpu, results);
        if (upload != null) SDL_ReleaseGPUTransferBuffer(gpu, upload);
        if (download != null) SDL_ReleaseGPUTransferBuffer(gpu, download);
        nodes = positions = results = null;
        upload = download = null;
        nodeCapacity = bodyCapacity = 0;
    }

    public void Dispose()
    {
        SDL_WaitForGPUIdle(gpu);
        ReleaseBuffers();
        SDL_ReleaseGPUComputePipeline(gpu, pipeline);
        SDL_DestroyGPUDevice(gpu);
    }
}
