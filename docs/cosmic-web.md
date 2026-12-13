# Cosmic Web

Choose **Cosmic Web** in the control window or press **4**. At the end of the expansion, the camera and slice controls stay active. Press **Space** to replay or drag the timeline to inspect an earlier stage.

![A projected slice at the end of the expansion](cosmic-web.png)

## Simulation

This mode models collisionless matter in a periodic cube. Comoving coordinates keep the size of the box constant on screen. Gravity responds to density contrast relative to the mean. The background expansion enters the equations of motion. The scale factor grows from 0.025 to 1 in 512 equal steps in ln(a).

- [WebSeed.cs](../src/Physics/WebSeed.cs) generates a seeded Gaussian field on a 64³ lattice. The illustrative spectrum is proportional to k(1 + k²/16)⁻¹·⁶⁵ exp(−k²/324) for box wavenumbers below 31. The default initial linear RMS contrast is 0.115. Zel’dovich displacements and growing-mode velocities come from the same field.
- [WebMesh.cs](../src/Physics/WebMesh.cs) and the [compute shaders](../src/Shaders/web.comp.hlsl) deposit mass on a 128³ mesh using eight cloud-in-cell weights per particle. Each weight is rounded to units of 1/1024 for integer atomic addition. A 3D FFT, periodic discrete Poisson solve with zero mean mode, inverse FFT and centered gradient give grid accelerations. Each particle interpolates from the same eight neighbors.
- With primes denoting derivatives in ln(a), the matter-only equation is x″ + ½x′ = −(3/2) ∇ ∇⁻² δ. Velocities are staggered half a step behind positions. The kick integrates the drag analytically with the force held fixed, then the drift wraps the updated positions into the box.
- After initialization, the GPU holds both positions and velocities. A retained upload buffer supplies the initial conditions for rewind. A backward seek restores that state and replays bounded batches so the viewer can still process input.
- The orthographic camera projects the periodic images intersecting a slab oriented along the view. A tapered window softens the front and back edges. A separable nine-tap filter reduces aliasing, then a logarithmic density scale maps low densities to blue and high densities to gold. The screen-space histogram reuses the force grid’s scratch memory.

This model has no physical length calibration, gas, star formation or feedback. The initial density spectrum is illustrative. Force resolution is limited to a few grid cells even at two million particles. The initial lattice may be visible in low-density regions, especially at high zoom. Repeated features at wide angles can be images of the same periodic volume.

## Performance on this machine

Windows x64, Intel Core Ultra 7 265H with Arc 140T, .NET 10 Release single-file build, SDL3 Direct3D 12, 1280 × 800 main view, controls visible, seed 42, contrast 0.115 and depth 20%. Each run traversed all 512 steps at 1×. The motion script applies one camera action per step, combining orbit, pan and cursor-centered zoom. Each moving test ran twice.

| Particles | Camera | Full FPS | Full steps/s | Steady FPS | Steady steps/s | p95 frame interval |
|---:|---|---:|---:|---:|---:|---:|
| 1,000,000 | Fixed | 59.53 | 59.30 | 60.00 | 60.00 | 17.53 ms |
| 1,000,000 | Moving 1 | 59.46 | 59.23 | 60.00 | 60.00 | 17.45 ms |
| 1,000,000 | Moving 2 | 59.53 | 59.30 | 60.00 | 60.00 | 17.40 ms |
| 2,097,152 | Fixed | 59.44 | 59.21 | 60.00 | 60.00 | 17.63 ms |
| 2,097,152 | Moving 1 | 59.47 | 59.24 | 60.00 | 60.00 | 17.39 ms |
| 2,097,152 | Moving 2 | 59.47 | 59.24 | 60.00 | 60.00 | 17.55 ms |

Full rates include early frame stalls and the final wait for the GPU. They exclude seeding, pipeline setup and a preview of step zero. FPS counts submitted frames. Steady rates measure submission cadence from step 8 to 512. Across the six runs, steady rates ranged from 59.996 to 60.004. Every run had three or four intervals over 25 ms during startup and none after step 8. This does not guarantee every frame reaches the monitor by its refresh deadline.

A separate offscreen benchmark measured the combined physics and density projection without display pacing. It warmed up for one step, rewound and timed 512 individual steps, waiting for GPU completion after each one.

| Particles | View size | Mean | p95 |
|---:|---|---:|---:|
| 1,000,000 | 1280 × 800 | 9.01 ms | 10.30 ms |
| 2,097,152 | 1280 × 800 | 11.12 ms | 13.29 ms |
| 2,097,152 | 1920 × 1080 | 11.30 ms | 13.04 ms |

A thicker slice or larger visible volume can increase projection cost. The 1× scheduler limits work to one solve per displayed frame. In an earlier test, trying to catch up with two solves after a missed refresh repeatedly missed the next refresh and pushed the two-million-particle run down to 32 FPS.

For comparison, **Isolated cloud** with 196,608 Warm particles, GPU and Fast (θ = 0.8) averaged 60.02 FPS and 60.02 steps/s during steps 722–961 around peak collapse. The p95 physics step was 15.37 ms. Peak estimated energy drift was 0.524% across 1,280 steps. The two solvers represent different physical setups and spatial resolutions.

## Reproduce the measurements

Run from the repository root in PowerShell. Use different output directories to retain each profile. The profile command writes `profile.json` with individual frame samples and `controls.png` when the panel is visible.

```powershell
dotnet publish src -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o .artifacts/win-x64
.\tools\web-motion.ps1
$app = '.\.artifacts\win-x64\GravityCloud.exe'
foreach ($n in 1000000, 2097152) {
    & $app --mode web --backend direct3d12 --n $n --profile-steps 512 --out "captures/web-$n" | Out-Host
    & $app --mode web --backend direct3d12 --n $n --profile-steps 512 --camera captures/web-motion.json --out "captures/orbit-$n" | Out-Host
    & $app --mode web --backend direct3d12 --n $n --benchmark 512 | Out-Host
}
& $app --compute gpu --backend direct3d12 --fast --n 196608 --profile-steps 1280 --out captures/cloud-fast | Out-Host
dotnet test tests -c Release --filter FullyQualifiedName~GpuWebRewind
```

The explicit GPU test checks evolution, camera rotation, rewind and repeatability at an odd viewport size. It passed on Direct3D 12 and Vulkan on Windows. The repository also contains generated Metal shaders. macOS and Linux were not tested.
