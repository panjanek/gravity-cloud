# Cosmic Web

Choose **Cosmic Web** in the control window or press **4**. Watch the filaments form, then press **Space** to pause and explore a slice. To stop automatically at the reference epoch, choose **Pause** under **At a = 1**. The gold tick on the timeline marks that epoch. Press **Space** again to keep expanding or **R** to rewind.

![A glass start evolved to a = 1 with 2,097,152 particles](cosmic-web.png)

## Simulation

This mode models collisionless matter in a periodic cube. Comoving coordinates keep the size of the box constant on screen. Gravity responds to density contrast relative to the mean. Positions, density assignment, the gravity solve and the camera all wrap across opposite faces.

- **Initial layout.** The default glass starts from independent uniform points. [WebMesh.cs](../src/Physics/WebMesh.cs) applies 40 damped repulsive gravity steps with a shrinking drift on the same 128³ grid for both mesh settings. Deterministic subcell shifts of the mesh during relaxation reduce alignment with cell boundaries. A single GPU readback supplies positions for the session cache, keyed by particle count. The relaxation velocities are discarded. Spatial sorting changes only the order of the points. Lattice mode skips relaxation and places one particle at each site of a regular cubic grid.
- **Initial field.** [WebSeed.cs](../src/Physics/WebSeed.cs) generates a seeded Gaussian field on a 64³ lattice. The illustrative spectrum is proportional to k(1 + k²/16)⁻¹·⁶⁵ exp(−k²/324) for box wavenumbers below 31. The default initial linear RMS contrast is 0.115. Both layouts sample Zel’dovich displacements and growing-mode velocities from the same field.
- **Gravity.** The [compute shaders](../src/Shaders/web.comp.hlsl) deposit mass on a 128³ or 256³ mesh using eight cloud-in-cell weights per particle. Integer atomic additions use 1024 units per body, or 512 at 8,000,000 particles so even the entire mass fits in 32 bits. The real FFT packs pairs of rows into one complex transform and carries 65 or 129 independent X frequencies through Y and Z. A periodic discrete Poisson solve with zero mean mode, inverse FFT and centered gradient give grid accelerations. Each particle interpolates from the same eight neighbors.
- **Expansion.** With primes denoting derivatives in ln(a), the matter-only equation is x″ + ½x′ = −(3/2) ∇ ∇⁻² δ. Velocities are staggered half a step behind positions. The kick integrates the drag analytically with the force held fixed, then the drift wraps the updated positions into the box. One step advances ln(a) by ln(40) divided by the selected resolution. At the default 512 steps to a = 1, step 704 gives a ≈ 3.99 and step 1024 gives a = 40. At resolution 1024 the same step 1024 gives a = 1.
- **Playback.** During evolution, positions and velocities stay on the GPU. A retained upload buffer supplies the initial conditions for rewind. A backward seek restores that state and replays bounded batches so the viewer can still process input. The timeline grows as playback continues.
- **Projection.** The orthographic camera projects the periodic images intersecting the selected slab. A tapered window softens the front and back edges. The renderer blends two separable tent filters, 15 × 15 pixels for diffuse material and 7 × 7 for well-sampled dense knots. The blend uses local density and sample counts before exposure. A logarithmic scale maps low densities to blue and high densities to gold. The screen-space histogram reuses the force grid’s scratch memory.

This model has no physical length calibration, dark energy, gas, star formation or feedback. The initial density spectrum is illustrative. Force resolution is limited to a few grid cells regardless of particle count. Deep zoom or a thin slice can reveal individual particles. Repeated features at wide angles can be images of the same periodic volume. Late in expansion matter concentrates into very few knots, so a thin slice may look nearly empty. Try increasing slice thickness or moving the slice.

## Checks on the grid and growth

With 2,097,152 particles and zero imposed contrast, the largest normalized Fourier amplitude along the three axes at one mesh-cell spacing was **0.30%** for glass. Aligned lattice sites give 100% by construction. The RMS fluctuation of counts in 16³ bins was **1.51%**, compared with 4.42% expected for independent random points. These are checks on the initial particle distribution, before displacement or any display filtering.

A second test places small longitudinal waves on the three axes and measures their growth over 48 steps at resolution 256. The expected linear growth factor was 1.997038. The GPU measured 1.996756 on each axis at 128³ and 1.995876–1.995877 at 256³. This checks large-scale growth and normalization of the packed FFT. It does not measure accuracy in nonlinear collapse.

## Orbiting a slice

The camera uses orthographic projection and includes periodic copies across the box seams. **Fixed** holds the selected plane in world space. Rotating changes the projection of the particles and leaves their depth weights unchanged. Panning and cursor zoom keep the plane at its current depth. Use **Follow view** to select a new orientation while rotating, then switch to **Fixed** to hold it. **Home** resets the camera and slice.

In **Follow view**, the slice turns with the camera. A particle half a box width from the center can move 0.5 × sin(12°) ≈ 0.104 box widths out of the plane after a 12° turn. That exceeds the half-thickness of the default 20% slice. This explains why distant features disappeared first.

A fixed plane extends through infinitely many periodic copies when viewed edge-on. The renderer therefore uses a disk with a soft outer edge. Its full-strength radius covers the half-diagonal of the viewport, with a minimum of 0.75 box widths. The next 25% fades to zero. This radius stays constant throughout a rotation. At 90° the layer appears as a narrow strip. Increase **Slice thickness** to see a deeper volume.

## Choosing a particle count and mesh

For interactive playback on the tested Intel GPU, **4,096,000 particles at 128³** gave a smoother view than 2,097,152 at the same frame rate. **8,000,000 at 128³** reduced grain further. **8,000,000 at 256³** showed finer knots and narrower filaments, with slower playback. At 2,097,152 particles the 256³ result looked clumpier, particularly in low-density regions. Some small peaks can come from particle sampling noise.

The 256³ force mesh halves the cell spacing, multiplies the number of cells by eight and raises the GPU field buffer from 40 to 320 MiB. The initial density field stays at 64³. For each particle count, the two runs share the same initial conditions. Their step-zero captures matched byte for byte. The 4,096,000 and 8,000,000 presets correspond to 160³ and 200³ particles, so both also work in lattice mode.

## Live performance

Windows x64, Intel Core Ultra 7 265H with Arc 140T, .NET 10 Release single-file build, SDL3 Direct3D 12, 1280 × 800 main view, controls visible, fixed slice, 1× speed, glass, seed 42, contrast 0.115 and depth 20%. All six runs used the same 512-step replay with orbit, pan and cursor-centered zoom. Each reached a = 1.

| Particles | Mesh | Full FPS | Full steps/s | Steady FPS | Steady steps/s | p95 frame interval |
|---:|---:|---:|---:|---:|---:|---:|
| 2,097,152 | 128³ | 59.92 | 59.57 | 60.00 | 60.00 | 16.82 ms |
| 4,096,000 | 128³ | 59.74 | 59.39 | 60.00 | 60.00 | 16.88 ms |
| 8,000,000 | 128³ | 41.83 | 41.59 | 41.94 | 41.94 | 33.54 ms |
| 2,097,152 | 256³ | 23.04 | 22.91 | 23.00 | 23.00 | 50.17 ms |
| 4,096,000 | 256³ | 20.83 | 20.71 | 20.77 | 20.77 | 50.21 ms |
| 8,000,000 | 256³ | 17.44 | 17.33 | 17.39 | 17.39 | 66.83 ms |

With the camera still, 4,096,000 and 8,000,000 particles on the 128³ mesh averaged 60.00 and 42.00 FPS respectively after warm-up, with the same number of physics steps per second.

Full rates include early stalls and the final wait for the GPU. They exclude the one-time glass preparation, field seeding, pipeline setup and a preview of step zero. Steady rates measure submission cadence from step 8 to the last step. FPS counts submitted frames. It does not measure scanout. At 1× the scheduler issues at most one solve per frame. A thicker slice, larger visible volume or higher pixel count can increase projection cost.

## Reproduce the measurements

Run from the repository root in PowerShell. Each profile writes `profile.json` with individual frame samples and `controls.png` when the panel is visible. An explicit profile target takes precedence over pause at a = 1.

```powershell
dotnet publish src -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o .artifacts/win-x64
.\tools\web-motion.ps1
$app = '.\.artifacts\win-x64\GravityCloud.exe'
foreach ($mesh in 128, 256) {
    foreach ($n in 2097152, 4096000, 8000000) {
        $web = @('--mode', 'web', '--backend', 'direct3d12', '--n', $n, '--mesh', $mesh)
        & $app @web --profile-steps 512 --camera captures/web-motion.json --out "captures/live-$n-$mesh" | Out-Host
        & $app @web --capture-steps 0,512 --out "captures/web-$n-$mesh" | Out-Host
    }
}
$env:GRAVITY_TEST_BACKEND = 'direct3d12'
dotnet test tests -c Release --filter FullyQualifiedName~GpuWeb
$env:GRAVITY_TEST_BACKEND = 'vulkan'
dotnet test tests -c Release --filter FullyQualifiedName~GpuWeb
```

The explicit GPU tests check a knot across a periodic seam during orbit, the glass distribution, linear growth on both meshes, camera rotation, rewind and repeatability at an odd viewport size. Windows was tested with Direct3D 12 and Vulkan. Metal shaders are included. macOS and Linux were not tested.
