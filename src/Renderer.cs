using System.Numerics;
using SDL;
using SkiaSharp;
using static SDL.SDL3;
using static SDL.SDL_GPUTextureFormat;
using static SDL.SDL_GPUShaderStage;
using static SDL.SDL_GPUTransferBufferUsage;
using static SDL.SDL_GPUBlendFactor;

namespace GravityCloud;

// One renderer for presentation and off-screen capture. Only captures wait on GPU readback.
unsafe sealed class Renderer : IDisposable
{
    readonly SDL_Window* window;
    readonly bool offline;
    readonly SDL_GPUDevice* gpu;
    readonly SDL_GPUShaderFormat format;
    readonly SDL_GPUGraphicsPipeline* cloud, screen;
    SDL_GPUBuffer* particles;
    SDL_GPUTransferBuffer* upload;
    readonly SDL_GPUSampler* sampler;
    SDL_GPUTexture* hdr, output;
    uint width, height, pitch;
    uint particleBytes;
    GpuWalk? walk;
    // Created on the main thread. The physics worker is joined before disposing this device.
    public GpuWalk Compute => walk ??= new GpuWalk(Backend);
    // A relaxed particle load is independent of the cosmological perturbations.
    readonly Dictionary<int, Vector3[]> glass = [];
    public WebAppearance Appearance { get; set; }
    public WebMesh CreateWeb(WebSettings settings, Action<int>? glassProgress = null) =>
        new(gpu, format, settings, glass, offline, glassProgress) { Appearance = Appearance };
    public void WaitIdle() => Check(SDL_WaitForGPUIdle(gpu));
    public string Backend { get; }

    const SDL_GPUTextureFormat Hdr = SDL_GPU_TEXTUREFORMAT_R16G16B16A16_FLOAT;
    const SDL_GPUTextureFormat Rgba = SDL_GPU_TEXTUREFORMAT_R8G8B8A8_UNORM;

    public static void Check(bool success)
    {
        if (!success) throw new InvalidOperationException(SDL_GetError());
    }

    internal static T* Need<T>(T* handle) where T : unmanaged
    {
        Check(handle != null);
        return handle;
    }

    public Renderer(SDL_Window* window, Options options, bool offline = false)
    {
        this.window = window;
        this.offline = offline;
        Appearance = options.Appearance;
        var formats = SDL_GPUShaderFormat.SDL_GPU_SHADERFORMAT_SPIRV | SDL_GPUShaderFormat.SDL_GPU_SHADERFORMAT_DXIL | SDL_GPUShaderFormat.SDL_GPU_SHADERFORMAT_MSL;
        gpu = Need(options.Backend == "auto" ? SDL_CreateGPUDevice(formats, false, (byte*)null)
                                            : SDL_CreateGPUDevice(formats, false, options.Backend));
        Backend = SDL_GetGPUDeviceDriver(gpu) ?? throw new InvalidOperationException(SDL_GetError());
        if (window != null) Check(SDL_ClaimWindowForGPUDevice(gpu, window));
        format = ShaderFormat(Backend);
        cloud = Pipeline("cloud", Hdr, true);
        screen = Pipeline("screen", Rgba, false);
        ResizeParticles(options.Model.N);
        var clamp = SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_CLAMP_TO_EDGE;
        SDL_GPUSamplerCreateInfo sample = new() { address_mode_u = clamp, address_mode_v = clamp, address_mode_w = clamp };
        sampler = Need(SDL_CreateGPUSampler(gpu, &sample));
        if (window == null) Resize((uint)options.Width, (uint)options.Height);
    }

    // Let the GPU queue one extra frame to absorb brief presentation stalls
    // in the web solver. Return to SDL's default queue depth for the cloud.
    public void SetWebPacing(bool enabled)
    {
        if (window != null && !SDL_SetGPUAllowedFramesInFlight(gpu, enabled ? 3u : 2u))
            Console.Error.WriteLine($"Unable to adjust frames in flight: {SDL_GetError()}");
    }

    internal static SDL_GPUShaderFormat ShaderFormat(string backend) => backend switch
    {
        "vulkan" => SDL_GPUShaderFormat.SDL_GPU_SHADERFORMAT_SPIRV,
        "metal" => SDL_GPUShaderFormat.SDL_GPU_SHADERFORMAT_MSL,
        "direct3d12" => SDL_GPUShaderFormat.SDL_GPU_SHADERFORMAT_DXIL,
        _ => throw new InvalidOperationException($"Unexpected SDL backend {backend}")
    };

    void ResizeParticles(int count)
    {
        uint bytes = checked((uint)(count * sizeof(Body)));
        if (bytes == particleBytes) return;
        if (particles != null) SDL_ReleaseGPUBuffer(gpu, particles);
        if (upload != null) SDL_ReleaseGPUTransferBuffer(gpu, upload);
        SDL_GPUBufferCreateInfo buffer = new() { size = bytes,
            usage = SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_GRAPHICS_STORAGE_READ };
        particles = Need(SDL_CreateGPUBuffer(gpu, &buffer));
        upload = Transfer(bytes, SDL_GPU_TRANSFERBUFFERUSAGE_UPLOAD);
        particleBytes = bytes;
    }

    internal static byte[] LoadShader(string name, SDL_GPUShaderFormat format)
    {
        string ext = format switch { SDL_GPUShaderFormat.SDL_GPU_SHADERFORMAT_SPIRV => "spv", SDL_GPUShaderFormat.SDL_GPU_SHADERFORMAT_MSL => "msl", _ => "dxil" };
        string path = $"GravityCloud.Shaders.Compiled.{name}.{ext}";
        using var stream = typeof(Renderer).Assembly.GetManifestResourceStream(path) ?? throw new FileNotFoundException(path);
        byte[] bytes = new byte[stream.Length + 1]; // MSL needs a trailing zero
        stream.ReadExactly(bytes.AsSpan(0, (int)stream.Length));
        return bytes;
    }

    SDL_GPUShader* Shader(string name, bool vertex, uint storage, uint uniforms, uint samplers)
    {
        byte[] bytes = LoadShader(name + (vertex ? ".vert" : ".frag"), format);
        fixed (byte* code = bytes, entry = format == SDL_GPUShaderFormat.SDL_GPU_SHADERFORMAT_MSL ? "main0"u8 : "main"u8)
        {
            SDL_GPUShaderCreateInfo info = new()
            {
                code = code, code_size = (nuint)(bytes.Length - 1), entrypoint = entry, format = format,
                stage = vertex ? SDL_GPU_SHADERSTAGE_VERTEX : SDL_GPU_SHADERSTAGE_FRAGMENT,
                num_storage_buffers = storage, num_uniform_buffers = uniforms, num_samplers = samplers
            };
            return Need(SDL_CreateGPUShader(gpu, &info));
        }
    }

    SDL_GPUGraphicsPipeline* Pipeline(string name, SDL_GPUTextureFormat target, bool additive)
    {
        SDL_GPUColorTargetDescription attachment = new() { format = target };
        if (additive) attachment.blend_state = new()
        {
            enable_blend = true,
            src_color_blendfactor = SDL_GPU_BLENDFACTOR_ONE, dst_color_blendfactor = SDL_GPU_BLENDFACTOR_ONE,
            src_alpha_blendfactor = SDL_GPU_BLENDFACTOR_ONE, dst_alpha_blendfactor = SDL_GPU_BLENDFACTOR_ONE,
            color_blend_op = SDL_GPUBlendOp.SDL_GPU_BLENDOP_ADD, alpha_blend_op = SDL_GPUBlendOp.SDL_GPU_BLENDOP_ADD
        };
        SDL_GPUGraphicsPipelineCreateInfo info = new()
        {
            vertex_shader = Shader(name, true, additive ? 1u : 0, additive ? 1u : 0, 0),
            fragment_shader = Shader(name, false, 0, additive ? 0 : 1u, additive ? 0 : 1u),
            primitive_type = SDL_GPUPrimitiveType.SDL_GPU_PRIMITIVETYPE_TRIANGLELIST,
            target_info = new() { num_color_targets = 1, color_target_descriptions = &attachment }
        };
        var pipeline = Need(SDL_CreateGPUGraphicsPipeline(gpu, &info));
        SDL_ReleaseGPUShader(gpu, info.vertex_shader);
        SDL_ReleaseGPUShader(gpu, info.fragment_shader);
        return pipeline;
    }

    SDL_GPUTransferBuffer* Transfer(uint size, SDL_GPUTransferBufferUsage usage)
    {
        SDL_GPUTransferBufferCreateInfo info = new() { size = size, usage = usage };
        return Need(SDL_CreateGPUTransferBuffer(gpu, &info));
    }

    SDL_GPUTexture* Texture(SDL_GPUTextureFormat pixelFormat, SDL_GPUTextureUsageFlags usage)
    {
        SDL_GPUTextureCreateInfo info = new() { type = SDL_GPUTextureType.SDL_GPU_TEXTURETYPE_2D,
            format = pixelFormat, width = width, height = height, usage = usage, num_levels = 1, layer_count_or_depth = 1 };
        return Need(SDL_CreateGPUTexture(gpu, &info));
    }

    void Resize(uint w, uint h)
    {
        ReleaseTargets();
        (width, height) = (w, h);
        pitch = (width + 63) & ~63u;
        hdr = Texture(Hdr, SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_COLOR_TARGET | SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER);
        output = Texture(Rgba, SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_COLOR_TARGET |
            SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER | SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_COMPUTE_STORAGE_WRITE);
    }

    void Upload(SDL_GPUCommandBuffer* cmd, Snapshot state, Snapshot? previous, float? fraction)
    {
        nint mapped = SDL_MapGPUTransferBuffer(gpu, upload, true);
        Check(mapped != 0);
        var bodies = state.Bodies;
        var target = new Span<Body>((void*)mapped, bodies.Length);
        // Offline samples have a prescribed fraction. Only live playback uses wall time.
        float blend = fraction ?? 1;
        if (fraction == null && previous != null && previous.Stats.Step + 1 == state.Stats.Step && state.PublishedAt > previous.PublishedAt)
        {
            long elapsed = System.Diagnostics.Stopwatch.GetTimestamp() - state.PublishedAt;
            blend = (float)elapsed / (state.PublishedAt - previous.PublishedAt);
        }
        if (blend >= 1 || previous == null) bodies.CopyTo(target);
        else for (int i = 0; i < bodies.Length; i++)
            target[i] = new(Vector4.Lerp(previous.Bodies[i].Position, bodies[i].Position, blend),
                fraction == null ? bodies[i].Velocity : Vector4.Lerp(previous.Bodies[i].Velocity, bodies[i].Velocity, blend));
        SDL_UnmapGPUTransferBuffer(gpu, upload);
        var copy = Need(SDL_BeginGPUCopyPass(cmd));
        SDL_GPUTransferBufferLocation src = new() { transfer_buffer = upload };
        SDL_GPUBufferRegion dest = new() { buffer = particles, size = particleBytes };
        SDL_UploadToGPUBuffer(copy, &src, &dest, true);

        SDL_EndGPUCopyPass(copy);
    }

    SDL_GPURenderPass* Begin(SDL_GPUCommandBuffer* cmd, SDL_GPUTexture* target)
    {
        SDL_GPUColorTargetInfo info = new() { texture = target,
            load_op = SDL_GPULoadOp.SDL_GPU_LOADOP_CLEAR, store_op = SDL_GPUStoreOp.SDL_GPU_STOREOP_STORE };
        return Need(SDL_BeginGPURenderPass(cmd, &info, 1, null));
    }

    SDL_GPUCommandBuffer* StartFrame(out SDL_GPUTexture* target)
    {
        var cmd = Need(SDL_AcquireGPUCommandBuffer(gpu));
        target = null;
        SDL_GPUTexture* swap = null;
        if (window != null)
        {
            uint w, h;
            Check(SDL_WaitAndAcquireGPUSwapchainTexture(cmd, window, &swap, &w, &h));
            if (swap == null)
            {
                Check(SDL_SubmitGPUCommandBuffer(cmd));
                SDL_Delay(16);
                return null;
            }
            if (width != w || height != h) Resize(w, h);
        }
        target = swap;
        return cmd;
    }

    public (uint Width, uint Height) DrawWeb(WebMesh web, int steps, Camera camera, float depth, float exposure,
                                             string? png = null, bool caption = false, float rewindFraction = 0)
    {
        if (steps > 0 && (web.Settings.Galaxy != null || steps > web.BatchSize))
        {
            web.AdvanceTo(checked((int)web.Step + steps), cacheDensity: web.NeedsDensity(camera));
            steps = 0;
        }
        var cmd = StartFrame(out var swap);
        if (cmd == null) return default;
        web.Advance(cmd, steps, web.NeedsDensity(camera));
        web.Project(cmd, output, width, height, camera, depth, exposure, rewindFraction);
        return Present(cmd, swap, png, caption ? c => Caption.Web(c, (int)width, (int)height, web, rewindFraction) : null);
    }

    public (uint Width, uint Height) Draw(Snapshot state, Camera camera, int color, float exposure,
                                          float particleSize, string? png = null, Snapshot? previous = null, Model? caption = null,
                                          float? fraction = null)
    {
        ResizeParticles(state.Bodies.Length);
        var cmd = StartFrame(out var swap);
        if (cmd == null) return default;
        Upload(cmd, state, previous, fraction);
        var pass = Begin(cmd, hdr);
        SDL_BindGPUGraphicsPipeline(pass, cloud);
        var buffer = particles;
        SDL_BindGPUVertexStorageBuffers(pass, 0, &buffer, 1);
        fixed (Vector4* uniforms = camera.Uniforms((int)width, (int)height, color, particleSize))
            SDL_PushGPUVertexUniformData(cmd, 0, (nint)uniforms, 80);
        SDL_DrawGPUPrimitives(pass, 6, (uint)state.Bodies.Length, 0, 0);
        SDL_EndGPURenderPass(pass);

        pass = Begin(cmd, output);
        SDL_BindGPUGraphicsPipeline(pass, screen);
        SDL_GPUTextureSamplerBinding texture = new() { texture = hdr, sampler = sampler };
        SDL_BindGPUFragmentSamplers(pass, 0, &texture, 1);
        Vector4 settings = new(exposure, (float)width / height, 0, 0);
        SDL_PushGPUFragmentUniformData(cmd, 0, (nint)(&settings), 16);
        SDL_DrawGPUPrimitives(pass, 3, 1, 0, 0);
        SDL_EndGPURenderPass(pass);

        return Present(cmd, swap, png, caption == null ? null :
            c => Caption.Paint(c, (int)width, (int)height, caption, state.Stats, color, 1 - (fraction ?? 1)));
    }

    (uint Width, uint Height) Present(SDL_GPUCommandBuffer* cmd, SDL_GPUTexture* swap, string? png, Action<SKCanvas>? caption)
    {
        if (swap != null)
        {
            SDL_GPUBlitInfo blit = new() { source = new() { texture = output, w = width, h = height },
                destination = new() { texture = swap, w = width, h = height },
                load_op = SDL_GPULoadOp.SDL_GPU_LOADOP_DONT_CARE };
            SDL_BlitGPUTexture(cmd, &blit);
        }
        if (png == null) Check(SDL_SubmitGPUCommandBuffer(cmd));
        else Capture(cmd, png, caption);
        return (width, height);
    }

    void Capture(SDL_GPUCommandBuffer* cmd, string png, Action<SKCanvas>? caption)
    {
        var download = Transfer(pitch * height * 4, SDL_GPU_TRANSFERBUFFERUSAGE_DOWNLOAD);
        var copy = Need(SDL_BeginGPUCopyPass(cmd));
        SDL_GPUTextureRegion area = new() { texture = output, w = width, h = height, d = 1 };
        SDL_GPUTextureTransferInfo dest = new() { transfer_buffer = download,
            pixels_per_row = pitch, rows_per_layer = height };
        SDL_DownloadFromGPUTexture(copy, &area, &dest);
        SDL_EndGPUCopyPass(copy);
        var fence = Need(SDL_SubmitGPUCommandBufferAndAcquireFence(cmd));
        Check(SDL_WaitForGPUFences(gpu, true, &fence, 1));
        SDL_ReleaseGPUFence(gpu, fence);
        nint mapped = SDL_MapGPUTransferBuffer(gpu, download, false);
        Check(mapped != 0);
        try
        {
            using var pixels = new SKPixmap(new SKImageInfo((int)width, (int)height, SKColorType.Rgba8888,
                SKAlphaType.Opaque), mapped, (int)pitch * 4);
            using var image = caption == null ? null : SKImage.FromPixelCopy(pixels);
            using var canvas = image == null ? null : SKSurface.Create(pixels.Info);
            if (canvas != null && caption != null)
            {
                canvas.Canvas.DrawImage(image!, 0, 0, new SKSamplingOptions());
                caption(canvas.Canvas);
            }
            using var labeled = canvas?.Snapshot();
            if (offline)
            {
                // One lossless row predictor avoids searching all five on every
                // scanline. Stream directly to the sequence's temporary file.
                using var annotated = labeled?.PeekPixels();
                using var stream = File.Create(png);
                var encoding = new SKPngEncoderOptions(SKPngEncoderFilterFlags.Sub, 2);
                if (!(annotated ?? pixels).Encode(stream, encoding)) throw new IOException("PNG encoding failed");
                return;
            }
            using var data = (labeled == null ? pixels.Encode(SKEncodedImageFormat.Png, 100)
                : labeled.Encode(SKEncodedImageFormat.Png, 100)) ?? throw new IOException("PNG encoding failed");
            using var file = File.Create(png);
            data.SaveTo(file);
        }
        finally
        {
            SDL_UnmapGPUTransferBuffer(gpu, download);
            SDL_ReleaseGPUTransferBuffer(gpu, download);
        }
    }

    void ReleaseTargets()
    {
        if (hdr == null) return;
        SDL_ReleaseGPUTexture(gpu, hdr);
        SDL_ReleaseGPUTexture(gpu, output);
    }

    public void Dispose()
    {
        SDL_WaitForGPUIdle(gpu);
        walk?.Dispose();
        ReleaseTargets();
        SDL_ReleaseGPUBuffer(gpu, particles);
        SDL_ReleaseGPUTransferBuffer(gpu, upload);
        SDL_ReleaseGPUGraphicsPipeline(gpu, cloud);
        SDL_ReleaseGPUGraphicsPipeline(gpu, screen);
        SDL_ReleaseGPUSampler(gpu, sampler);
        if (window != null) SDL_ReleaseWindowFromGPUDevice(gpu, window);
        SDL_DestroyGPUDevice(gpu);
    }
}
