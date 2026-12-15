using System.Numerics;
using SDL;
using static SDL.SDL3;
using static GravityCloud.Renderer;

namespace GravityCloud;

unsafe sealed partial class WebMesh
{
    readonly SDL_GPUComputePipeline*[] coarsePatch = new SDL_GPUComputePipeline*[Enum.GetValues<Kernel>().Length];
    readonly SDL_GPUComputePipeline*[] finePatch = new SDL_GPUComputePipeline*[Enum.GetValues<Kernel>().Length];
    SDL_GPUBuffer* disk;
    Vector4[] samples = [];
    bool tracking, rotationActive, fineDensityReady;
    int substeps = 1, fraction;
    long lastTrack;
    Vector3 center, previousCenter;
    Vector3 diskOrigin;
    internal uint ActiveTracers { get; private set; }
    readonly HaloCameraTrack cameraTrack = new();
    GalaxySettings Galaxy => Settings.Galaxy!;
    int Selection => Galaxy.SelectAt(Settings.Resolution);
    int Birth => Galaxy.Birth(Settings.Resolution);
    int TrackInterval => Math.Max(1, Settings.Resolution / 256);
    public double ExactStep => Step + (double)fraction / substeps;
    public Vector3? HaloPosition => tracking ? center / M : null;
    public bool RotationActive => rotationActive;
    public bool DiskActive => rotationActive && !Galaxy.RotateHalo;
    public double Tick => 1.0 / substeps;

    // Lighting and camera changes are immediate. Preserve the running web
    // when an edit concerns an event that has not happened yet.
    public bool ChangeGalaxy(GalaxySettings next)
    {
        var old = Galaxy;
        next.Validate(Settings.Resolution);
        if (next.Tracers != old.Tracers || next.Refine != old.Refine || next.RotateHalo != old.RotateHalo)
            throw new InvalidOperationException("Recreate the mesh when changing GPU resources.");
        bool reset = Step >= Math.Min(Selection, next.SelectAt(Settings.Resolution)) &&
            (old.Halo != next.Halo || old.BirthStep != next.BirthStep || old.Anchor != next.Anchor);
        // Changing a future cooling schedule must not discard the spin-up.
        var sameMotion = old with { WebLight = next.WebLight, DiskLight = next.DiskLight,
            Follow = next.Follow, FineLight = next.FineLight };
        var sameCooling = sameMotion with { LocalDamping = next.LocalDamping, LimitDensity = next.LimitDensity,
            CoolingStep = next.CoolingStep, CoolingRamp = next.CoolingRamp };
        reset |= rotationActive && sameCooling != next;
        int resolution = Settings.Resolution;
        reset |= sameCooling != sameMotion &&
            (old.LocalDamping > 0 && ExactStep > old.CoolAt(resolution) ||
             next.LocalDamping > 0 && ExactStep > next.CoolAt(resolution));
        if (sameMotion != old) previous = null;
        Settings = Settings with { Galaxy = next };
        if (reset) Rewind();
        return reset;
    }

    void PrepareGalaxy()
    {
        Galaxy.Validate(Settings.Resolution);
        if (Galaxy.Refine)
        {
            SetMesh(32, coarsePatch);
            SetMesh(128, finePatch);
        }
        if (!Galaxy.RotateHalo) disk = Buffer((uint)Galaxy.Tracers * 32);
        samples = new Vector4[SampleCount];
    }

    uint SampleStride => Math.Max(1, Count / 196608);
    uint SampleCount => (Count + SampleStride - 1) / SampleStride;

    void ResetGalaxy()
    {
        tracking = rotationActive = fineDensityReady = false;
        ActiveTracers = 0;
        fraction = 0;
        substeps = 1;
    }

    void DisposeGalaxy()
    {
        if (disk != null) SDL_ReleaseGPUBuffer(gpu, disk);
        foreach (var group in new[] { coarsePatch, finePatch })
            foreach (var pipe in group)
                if (pipe != null) SDL_ReleaseGPUComputePipeline(gpu, pipe);
    }

    void Track()
    {
        var cmd = Need(SDL_AcquireGPUCommandBuffer(gpu));
        Dispatch(cmd, Kernel.Gather, (SampleCount+127)/128, new() { Count = Count, Axis = SampleStride });
        SubmitAndWait(cmd);
        Download(field, samples);
        if (!tracking)
        {
            var peak = Halo.Select(samples, Settings.Mesh, Galaxy);
            center = Halo.Locate(samples, peak, Settings.Mesh);
            // Keep the same periodic image across wraps, even while orbiting.
            var front = (new Vector3(.5f) - Camera.Web().Forward * ShellSettings.Default.Radius) * M;
            center = front + Halo.Wrap(center - front, M);
            previousCenter = center;
            cameraTrack.Reset(center);
            tracking = true;
            substeps = Math.Max(1, (Galaxy.Refine ? 3072 : 1536) / Settings.Resolution);
        }
        else
        {
            var predicted = center + (center - previousCenter) * .65f;
            previousCenter = center;
            center = Halo.Locate(samples, predicted, Settings.Mesh);
            cameraTrack.Push(center);
        }
        lastTrack = Step;
    }

    // The rotation shader shares the mesh scratch space before the first
    // gravity solve. Only tracer seeding needs a small profile back on the CPU.
    void Rotate(SDL_GPUCommandBuffer* cmd, float from, float to)
    {
        float spin = Galaxy.Spin;
        Parameters p = new()
        {
            Count = Count, Dt = M, Decay = .97f * Math.Min(1, Math.Abs(spin)),
            Center = new(center, Galaxy.DiskRadius * (M / 128f)),
            Right = new(Galaxy.Normal, MathF.CopySign(Math.Max(1, Math.Abs(spin)), spin)),
            Down = new(1.5f * Cells / (4 * MathF.PI * Count), Galaxy.Refine ? .25f : 1, from, to)
        };
        Dispatch(cmd, Kernel.ClearGrid, 8);
        // Count and scan radial bins, apply a partial impulse, reduce its
        // net momentum, then remove that translation from the affected bodies.
        for (uint phase = 0; phase <= (Galaxy.RotateHalo ? 4 : 1); phase++)
        {
            p.Axis = phase;
            Dispatch(cmd, Kernel.Rotation, phase is 1 or 3 ? 1 : (Count + 127) / 128, p);
        }
    }

    void StartDisk()
    {
        var cmd = Need(SDL_AcquireGPUCommandBuffer(gpu));
        Rotate(cmd, 0, 0);
        SubmitAndWait(cmd);
        Span<Vector4> profile = stackalloc Vector4[258];
        Download(field, profile);
        var mass = System.Runtime.InteropServices.MemoryMarshal.Cast<Vector4,int>(profile)[..1025];
        diskOrigin = center;
        UploadDisk(Halo.Disk(Settings, center, mass, profile[257].AsVector3()));
        rotationActive = true;
    }

    void SpinUp(SDL_GPUCommandBuffer* cmd, double step)
    {
        float from = Galaxy.SpinProgress(step, Settings.Resolution);
        float to = Galaxy.SpinProgress(step + Tick, Settings.Resolution);
        if (to <= from) return;
        if (Galaxy.RotateHalo)
        {
            if (Galaxy.Spin != 0) Rotate(cmd, from, to);
            return;
        }
        // The deterministic random prefix samples all radii from day one.
        // Inactive tracers remain parked until their first kick and drift.
        uint next = (uint)Math.Round(to * Galaxy.Tracers);
        if (next <= ActiveTracers) return;
        Parameters p = new()
        {
            Count = next, Axis = 5, Dt = M, Center = new(center - diskOrigin, 0),
            Right = new(ActiveTracers, 0, 0, 0)
        };
        Dispatch(cmd, Kernel.Rotation, (next - ActiveTracers + 127) / 128, p, bodies: disk);
        ActiveTracers = next;
    }

    void UploadDisk(ReadOnlySpan<Vector4> seed)
    {
        var bytes = (uint)seed.Length * 16;
        SDL_GPUTransferBufferCreateInfo info = new()
        {
            size = bytes, usage = SDL_GPUTransferBufferUsage.SDL_GPU_TRANSFERBUFFERUSAGE_UPLOAD
        };
        var upload = Need(SDL_CreateGPUTransferBuffer(gpu, &info));
        try
        {
            nint mapped = SDL_MapGPUTransferBuffer(gpu, upload, false);
            Check(mapped != 0);
            seed.CopyTo(new Span<Vector4>((void*)mapped, seed.Length));
            SDL_UnmapGPUTransferBuffer(gpu, upload);
            var cmd = Need(SDL_AcquireGPUCommandBuffer(gpu));
            var copy = Need(SDL_BeginGPUCopyPass(cmd));
            SDL_GPUTransferBufferLocation src = new() { transfer_buffer = upload };
            SDL_GPUBufferRegion dst = new() { buffer = disk, size = bytes };
            SDL_UploadToGPUBuffer(copy, &src, &dst, false);
            SDL_EndGPUCopyPass(copy);
            SubmitAndWait(cmd);
        }
        finally { SDL_ReleaseGPUTransferBuffer(gpu, upload); }
    }

    // Always use the same substep boundaries for playback, seek and offline
    // sampling. Only the last drift needs interpolation for fractional frames.
    public float AdvanceGalaxy(double target, CancellationToken cancel)
    {
        while (ExactStep < target)
        {
            cancel.ThrowIfCancellationRequested();
            // Preserve the last incoming drift for fractional samples just
            // before birth. Change velocities only ahead of the first new kick.
            if (Step == Birth && !rotationActive) rotationActive = true;
            long until = tracking ? lastTrack + TrackInterval : Selection;
            if (tracking && !rotationActive) until = Math.Min(until, Birth);
            long goal = (long)Math.Ceiling(Math.Min(target, until) * substeps - 1e-8);
            int steps = (int)Math.Min(BatchSize, goal - (Step * substeps + fraction));
            if (steps <= 0) break;
            float dt = (float)Settings.StepSize / substeps;
            var cmd = Need(SDL_AcquireGPUCommandBuffer(gpu));
            Solve(cmd, steps, dt, MathF.Exp(-.5f*dt));
            SubmitAndWait(cmd);
            densityReady = fineDensityReady = false;
            fraction += steps;
            Step += fraction / substeps;
            fraction %= substeps;
            if (Step == until && fraction == 0)
            {
                Track();
                if (Step == Birth && !Galaxy.RotateHalo) StartDisk();
            }
        }
        return (float)Math.Max(0, ExactStep - target);
    }

    // Refine only the local force. The two patch solves cover identical
    // physical volumes with identical taper weights. Their periodic images
    // largely cancel in the difference. Apply the velocity increments before
    // the parent kick and compensate for its damping. Only the parent drifts.
    void GalaxyKick(SDL_GPUCommandBuffer* cmd, int index, float dt, float decay, ref Parameters p)
    {
        double s = Step + (double)(fraction + index) / substeps;
        float rate = Galaxy.CoolingRate(s, Settings.Resolution);
        if (rate > 0) Cool(cmd, dt, s, rate);
        p.Decay = s == Selection ? MathF.Exp(-.25f * dt * (substeps + 1)) : decay;
        if (rotationActive) SpinUp(cmd, s);
        if (!Galaxy.Refine) return;
        float ramp = Ease((s - Selection) * 512 / (52 * Settings.Resolution));
        float kick = ramp * 2 * (1 - p.Decay) / p.Decay;
        // The FFT normalizes deposited mass by grid volume. Undo that
        // normalization on each patch, then convert force to parent units.
        float ratio = M / 128f;
        float norm = kick * ratio * ratio * ratio;
        Patch(cmd, 32, coarsePatch, 1, -64*norm);
        Patch(cmd, 128, finePatch, 4, 16*norm);
    }

    // Only damp motion relative to the neighborhood mean. Use an absolute
    // substep index so frame rate, batch size and seeking do not move the grid.
    void Cool(SDL_GPUCommandBuffer* cmd, float dt, double step, float rate)
    {
        long k = (long)Math.Round(step * substeps);
        Parameters p = new()
        {
            Count = Count, Dt = M, Decay = 1 - MathF.Exp(-dt * rate), Center = new(center, 0),
            Right = new((k*13%43)/43f, (k*19%41)/41f, (k*7%37)/37f,
                Galaxy.LimitDensity ? 64_000_000f / Count : 0)
        };
        Dispatch(cmd, Kernel.ClearGrid, 8*64*64*64/256);
        Dispatch(cmd, Kernel.Cooling, (Count+127)/128, p);
        p.Axis = 1;
        Dispatch(cmd, Kernel.Cooling, (Count+127)/128, p);
    }

    // The final drift follows the force solve. Re-deposit at the new positions
    // once for all views of this state. Velocity.w is unused by integration.
    void SampleFineDensity(SDL_GPUCommandBuffer* cmd)
    {
        Parameters p = new() { Count = Count, Dt = 4, Decay = M, Center = new(center, 0) };
        Dispatch(cmd, Kernel.ClearGrid, 2*128*128*128/256);
        Dispatch(cmd, Kernel.Deposit, (Count+127)/128, p, finePatch);
        Dispatch(cmd, Kernel.SampleDensity, (Count+127)/128, p, finePatch);
        fineDensityReady = true;
    }

    void Patch(SDL_GPUCommandBuffer* cmd, uint size, SDL_GPUComputePipeline*[] kernels, float scale, float kick)
    {
        Parameters p = new() { Count = Count, Dt = scale, Decay = M, Center = new(center, kick) };
        uint cells = size*size*size;
        Dispatch(cmd, Kernel.ClearGrid, 2*cells/256);
        Dispatch(cmd, Kernel.Deposit, (Count+127)/128, p, kernels);
        for (int i = 0; i < 6; i++)
        {
            p.Axis = (uint)(i < 3 ? i : 5-i);
            uint rows = p.Axis == 0 ? size*size/2 : (size/2+1)*size;
            Dispatch(cmd, i < 3 ? Kernel.ForwardFFT : Kernel.InverseFFT, rows, p, kernels);
        }
        Dispatch(cmd, Kernel.Gradient, cells/128, p, kernels);
        Dispatch(cmd, Kernel.Advance, (Count+127)/128, p, kernels);
    }

    static float Ease(double value)
    {
        float t = (float)Math.Clamp(value, 0, 1);
        return t*t*(3-2*t);
    }

    readonly record struct HaloView(Vector3 Center, float Blend);

    Camera FrameGalaxy(Camera camera, double step, ref float exposure, out float diskLight, out HaloView halo)
    {
        halo = default;
        float approach = Ease((step - Selection)/(Birth - Selection));
        float fade = Galaxy.RotateHalo ? 0 : Galaxy.SpinProgress(step, Settings.Resolution);
        diskLight = DiskActive && ActiveTracers > 0 && fade > 0 ? Galaxy.DiskLight : 0;
        exposure *= float.Lerp(1, Galaxy.WebLight, fade);
        if (!Galaxy.Follow) return camera;
        var focus = cameraTrack.Sample((float)((step - lastTrack) / TrackInterval)) / M;
        // Center before the close orbit. Scale manual pan by the same
        // magnification so cursor-anchored zoom remains stable.
        float lockOn = Ease((step - Selection) / (.45 * (Birth - Selection)));
        float zoom = MathF.Pow(7.5f, approach);
        var mid = new Vector3(.5f);
        var pivot = mid + (camera.Pivot - mid) / zoom + (focus - mid) * lockOn;
        exposure *= float.Lerp(1, .10f, approach);
        if (camera.View == WebView.Shell) halo = new(focus, approach);
        return camera.Framed(pivot, zoom);
    }

    // Keep the original shell in world space. Shrinking it with the core on
    // its near side sweeps the far side through unrelated periodic images.
    // Both layers use the same camera and accumulate in one histogram before
    // tone mapping. The second layer is a soft sphere around the tracked core.
    void ProjectApproach(SDL_GPUCommandBuffer* cmd, Vector3 pivot, Vector3 shellCenter,
                         HaloView halo, ref Parameters web)
    {
        const float localRadius = .31f;
        var localShell = new Vector4(0, 1 / .16f, web.Shell.Z, 1);
        // Match histogramDivisor() in web.comp.hlsl. Convert the normalized
        // counts to the same units without exceeding one body's integer budget.
        static float Units(Vector4 shell, float radius) => MathF.Max(1, 1.9f * (shell.W + .13f)) / radius;
        float shellUnits = Units(web.Shell, web.Center.W);
        float wide = (1 - halo.Blend) * shellUnits;
        float local = halo.Blend * Units(localShell, localRadius);
        float total = wide + local;
        var p = web;
        if (wide > 0)
        {
            p.Center = new(shellCenter, web.Center.W);
            p.Layer = new(shellCenter - pivot, wide / total);
            // The original camera prism moves off the shell center during
            // lock-on. Include its offset when bounding the periodic copies.
            Vector3 bounds = Vector3.Min(new(web.Center.W), web.Extent.AsVector3() + Vector3.Abs(shellCenter - pivot));
            p.Extent = new(bounds, -1);
            Dispatch(cmd, Kernel.Project, (Count + 127) / 128, p);
        }
        p.Center = new(halo.Center, localRadius);
        p.Extent = new(new Vector3(localRadius), -1);
        p.Shell = localShell;
        p.Layer = new(halo.Center - pivot, local / total);
        p.Right.W = Galaxy.Refine ? Galaxy.FineLight : 0;
        Dispatch(cmd, Kernel.Project, (Count + 127) / 128, p);
        web.DensityScale *= total / shellUnits;
    }

    void ProjectDisk(SDL_GPUCommandBuffer* cmd, Camera camera, float pixels, float light, double step, ref Parameters web)
    {
        var p = web;
        p.Count = (uint)Galaxy.Tracers;
        // A movie frame can fall partway through the most recent drift.
        // Only show the fraction of this cohort born by the sample time.
        uint visible = Math.Min(ActiveTracers, (uint)Math.Round(Galaxy.SpinProgress(step, Settings.Resolution) * p.Count));
        if (visible == 0) return;
        p.Decay = visible;
        p.Axis = web.Style.X == 0 ? 1u : 3u; // separate from velocity and density
        if (camera.View == WebView.Shell && Galaxy.Follow)
        {
            p.Center = new(camera.Pivot, .23f);
            p.Extent = new(.23f, .23f, .23f, -1);
        }
        p.Shell = default;
        Dispatch(cmd, Kernel.Project, (visible+127)/128, p, bodies: disk);
        float scale = pixels / (128*40);
        web.Normal.W = light * scale * scale * (98304f/Galaxy.Tracers) / 1024;
    }
}
