# Cosmic Web

Choose **Cosmic Web** in the control window or press **4**. Watch the filaments form, then press **Space** to pause and explore a slice. To stop automatically at the reference epoch, choose **Pause** under **At a = 1**. The gold tick on the timeline marks that epoch. Press **Space** again to keep expanding or **R** to rewind.

![A glass start evolved to a = 1 with 2,097,152 particles](cosmic-web.png)

## Simulation

This mode models collisionless matter in a periodic cube. Comoving coordinates keep the size of the box constant on screen. Gravity responds to density contrast relative to the mean. Positions, density assignment, the gravity solve and the camera all wrap across opposite faces.

- **Initial layout.** The default glass starts from independent uniform points. [WebMesh.cs](../src/Physics/WebMesh.cs) applies 40 damped repulsive gravity steps with a shrinking drift. Deterministic subcell shifts of the mesh during relaxation reduce alignment with cell boundaries. A single GPU readback supplies positions for the session cache, keyed by particle count. The relaxation velocities are discarded. Spatial sorting changes only the order of the points. Lattice mode skips relaxation and places one particle at each site of a regular cubic grid.
- **Initial field.** [WebSeed.cs](../src/Physics/WebSeed.cs) generates a seeded Gaussian field on a 64³ lattice. The illustrative spectrum is proportional to k(1 + k²/16)⁻¹·⁶⁵ exp(−k²/324) for box wavenumbers below 31. The default initial linear RMS contrast is 0.115. Both layouts sample Zel’dovich displacements and growing-mode velocities from the same field.
- **Gravity.** The [compute shaders](../src/Shaders/web.comp.hlsl) deposit mass on a 128³ mesh using eight cloud-in-cell weights per particle. Each weight is rounded to units of 1/1024 for integer atomic addition. The real FFT packs pairs of rows into one complex transform and carries 65 independent X frequencies through Y and Z. A periodic discrete Poisson solve with zero mean mode, inverse FFT and centered gradient give grid accelerations. Each particle interpolates from the same eight neighbors.
- **Expansion.** With primes denoting derivatives in ln(a), the matter-only equation is x″ + ½x′ = −(3/2) ∇ ∇⁻² δ. Velocities are staggered half a step behind positions. The kick integrates the drag analytically with the force held fixed, then the drift wraps the updated positions into the box. One step advances ln(a) by ln(40) divided by the selected resolution. At the default 512 steps to a = 1, step 704 gives a ≈ 3.99 and step 1024 gives a = 40. At resolution 1024 the same step 1024 gives a = 1.
- **Playback.** During evolution, positions and velocities stay on the GPU. A retained upload buffer supplies the initial conditions for rewind. A backward seek restores that state and replays bounded batches so the viewer can still process input. The timeline grows as playback continues.
- **Projection.** The orthographic camera projects the periodic images intersecting a slab oriented along the view. A tapered window softens the front and back edges. The renderer blends two separable tent filters, 15 × 15 pixels for diffuse material and 7 × 7 for well-sampled dense knots. The blend uses local density and sample counts before exposure. A logarithmic scale maps low densities to blue and high densities to gold. The screen-space histogram reuses the force grid’s scratch memory.

This model has no physical length calibration, dark energy, gas, star formation or feedback. The initial density spectrum is illustrative. Force resolution is limited to a few grid cells even at two million particles. Deep zoom or a thin slice can reveal individual particles. Repeated features at wide angles can be images of the same periodic volume. Late in expansion matter concentrates into very few knots, so a thin slice may look nearly empty. Try increasing slice thickness or moving the slice.

## Checks on the grid and growth

With 2,097,152 particles and zero imposed contrast, the largest normalized Fourier amplitude along the three axes at one mesh-cell spacing was **0.30%** for glass. Aligned lattice sites give 100% by construction. The RMS fluctuation of counts in 16³ bins was **1.51%**, compared with 4.42% expected for independent random points. These are checks on the initial particle distribution, before displacement or any display filtering.

A second test places small longitudinal waves on the three axes and measures their growth over 48 steps at resolution 256. The expected linear growth factor was 1.997038. The GPU measured 1.996756 on each axis. This checks large-scale growth and normalization of the packed FFT. It does not measure accuracy in nonlinear collapse.

## Performance with 2,097,152 particles

Windows x64, Intel Core Ultra 7 265H with Arc 140T, .NET 10 Release single-file build, SDL3 Direct3D 12, 1280 × 800 main view, 1× speed, glass, seed 42, contrast 0.115 and depth 20%. Controls were visible except in the two runs marked hidden. The motion script applies one camera action per step, combining orbit, pan and cursor-centered zoom.

| Run | Steps to a = 1 | Last step | Full FPS | Full steps/s | Steady FPS | Steady steps/s | p95 frame interval |
|---|---:|---:|---:|---:|---:|---:|---:|
| Fixed | 512 | 512 | 59.89 | 59.54 | 60.00 | 60.00 | 16.82 ms |
| Moving 1 | 512 | 512 | 59.94 | 59.59 | 60.00 | 60.00 | 16.81 ms |
| Moving 2 | 512 | 512 | 59.93 | 59.58 | 60.00 | 60.00 | 16.83 ms |
| Fixed, extended | 512 | 1024 | 59.96 | 59.79 | 60.00 | 60.00 | 16.83 ms |
| Fixed, finer step | 1024 | 1024 | 60.01 | 59.83 | 60.00 | 60.00 | 16.84 ms |
| Controls hidden 1 | 512 | 512 | 59.79 | 59.56 | 60.01 | 59.89 | 16.82 ms |
| Controls hidden 2 | 512 | 512 | 60.02 | 59.79 | 60.05 | 59.93 | 16.83 ms |

With controls visible, all five runs sustained 60 FPS and 60 steps/s after startup. Each hidden-panel run submitted one frame without a physics step after warm-up. No frame interval exceeded 25 ms after step 8 in any run.

Full rates include early stalls and the final wait for the GPU. They exclude the one-time glass preparation, field seeding, pipeline setup and a preview of step zero. Steady rates measure submission cadence from step 8 to the last step. FPS counts submitted frames. It does not measure scanout.

An offscreen run measured **9.78 ms mean** and **11.27 ms p95** for a physics step and density projection together. It warmed up for one step, rewound and timed 512 individual steps, waiting for GPU completion after each one. The earlier lattice implementation measured 11.12 ms mean and 13.29 ms p95 on this machine. Both used the same mesh and viewport.

The viewer allows three frames in flight for Cosmic Web. This improved pacing at the cost of potentially one more queued frame of input latency. At 1× the scheduler carries up to one extra step of timing credit across uneven input polling, while still issuing at most one solve per frame. A thicker slice, larger visible volume or higher pixel count can increase projection cost.

## Reproduce the measurements

Run from the repository root in PowerShell. Use different output directories to retain each profile. The profile command writes `profile.json` with individual frame samples and `controls.png` when the panel is visible. An explicit profile target takes precedence over pause at a = 1.

```powershell
dotnet publish src -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o .artifacts/win-x64
.\tools\web-motion.ps1
$app = '.\.artifacts\win-x64\GravityCloud.exe'
$web = @('--mode', 'web', '--backend', 'direct3d12', '--n', '2097152')
& $app @web --profile-steps 512 --out captures/web-still | Out-Host
& $app @web --profile-steps 512 --camera captures/web-motion.json --out captures/web-motion | Out-Host
& $app @web --profile-steps 1024 --out captures/web-late | Out-Host
& $app @web --resolution 1024 --profile-steps 1024 --out captures/web-fine | Out-Host
& $app @web --no-config --profile-steps 512 --out captures/web-hidden | Out-Host
& $app @web --benchmark 512 | Out-Host
foreach ($layout in 'glass', 'lattice') {
    & $app @web --layout $layout --capture-steps 0,512 --out "captures/web-$layout" | Out-Host
}
$env:GRAVITY_TEST_BACKEND = 'direct3d12'
dotnet test tests -c Release --filter FullyQualifiedName~GpuWeb
$env:GRAVITY_TEST_BACKEND = 'vulkan'
dotnet test tests -c Release --filter FullyQualifiedName~GpuWeb
```

The explicit GPU tests check the glass distribution, linear growth, evolution, camera rotation, rewind and repeatability at an odd viewport size. Windows was tested with Direct3D 12 and Vulkan. Metal shaders are included. macOS and Linux were not tested.
