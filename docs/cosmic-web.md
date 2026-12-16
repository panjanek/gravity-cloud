# Cosmic Web

Choose **Cosmic Web** in the control window or press **4**. Watch the filaments form, then press **Space** to pause and explore the volume. To stop automatically at the reference epoch, choose **Pause** under **At a = 1**. The gold tick on the timeline marks that epoch. Press **Space** again to keep expanding or **R** to rewind.

![Volume at a = 1 with 8,000,000 particles, a 128³ initial field and a 256³ gravity mesh](cosmic-web.png)

## Simulation

This mode models collisionless matter in a periodic cube. Comoving coordinates keep the size of the box constant on screen. Gravity responds to density contrast relative to the mean. Positions, density assignment, the gravity solve and the camera all wrap across opposite faces.

- **Initial layout.** The default glass starts from independent uniform points. [WebMesh.cs](../src/Physics/WebMesh.cs) applies 40 damped repulsive gravity steps with a shrinking drift on the same 128³ grid for both mesh settings. Deterministic subcell shifts of the mesh during relaxation reduce alignment with cell boundaries. Through 8M, the viewer caches the relaxed and sorted points. Above 8M, the CPU bins random positions in independent runs of at most 16M before relaxation. Keeping nearby points together speeds up the 40 passes. The CPU then reads each relaxed block once and replaces it in place with the displaced initial state. The relaxation velocities are discarded. Spatial sorting changes only the order of the points. Lattice mode skips relaxation and places one particle at each site of a regular cubic grid.
- **Initial field.** [WebSeed.cs](../src/Physics/WebSeed.cs) generates a seeded Gaussian field on an N³ grid. Choose N = 64 (default), 128 or 256. The illustrative spectrum is proportional to k(1 + k²/16)⁻¹·⁶⁵ exp(−(k/σ)²) for 0 < k < N/2 − 1, with σ = 18 N/64. Each finer grid inherits the phases of all shared modes and adds independent short waves. The total density RMS is normalized to **Initial contrast** (default 0.060). At fixed contrast, adding short waves reduces the amplitude available for long ones. Both particle layouts sample Zel’dovich displacements and growing-mode velocities from this field.
- **Gravity.** The [compute shaders](../src/Shaders/web.comp.hlsl) deposit mass on a 128³ or 256³ mesh using eight cloud-in-cell weights per particle. Integer atomic additions use 1024 units per particle through 4,096,000 particles. At 8M, 16M, 32M, 64M and 128M the scale falls to 512, 256, 128, 64 and 32 units respectively. Even a single cell containing all 128M particles would accumulate at most 4,096,000,000 units, below 2³². At 256M, 512M and 1B, the shader uses 1024 units per particle and accumulates into pairs of 32-bit words. Each atomic addition to the low word increments the high word only when it wraps. The density and FFT passes read the completed sums, then the FFT reuses both words. Projected light, velocity and density use the same precision so faint contributions are less likely to round to zero. A separate tracer disk retains its single-word histogram. The larger glass counts span multiple rows of GPU workgroups. Glass relaxation and the gravity solver submit one step at a time above 8M. The real FFT packs pairs of rows into one complex transform and carries 65 or 129 independent X frequencies through Y and Z. A periodic discrete Poisson solve with zero mean mode, inverse FFT and centered gradient give grid accelerations. Each particle interpolates from the same eight neighbors.
- **Expansion.** With primes denoting derivatives in ln(a), the matter-only equation is x″ + ½x′ = −(3/2) ∇ ∇⁻² δ. Velocities are staggered half a step behind positions. The kick integrates the drag analytically with the force held fixed, then the drift wraps the updated positions into the box. One step advances ln(a) by ln(40) divided by the selected resolution. At the default 512 steps to a = 1, step 704 gives a ≈ 3.99 and step 1024 gives a = 40. At resolution 1024 the same step 1024 gives a = 1.
- **Playback.** During evolution, positions and velocities stay on the GPU. Through 8M, a retained upload buffer supplies the initial conditions for rewind. Larger runs regenerate the displacements from glass in blocks of 500,000 particles. At 512M, the sixteen GPU position and velocity buffers take 1,024 MB each. The upload buffer takes 16 MB at 512M and 12 MB at 1B. Sorting uses two temporary arrays of at most 192 MB each. The application checks the last position and velocity of each large buffer pair against the uploaded values before playback. Above 8M, rewinding regenerates the same glass to avoid retaining a full second copy of the positions. A backward seek restores the initial state and replays bounded batches so the viewer can still process input. The timeline grows as playback continues.
- **Projection.** The orthographic camera projects periodic copies within a sphere or a slice. A smooth taper suppresses abrupt cutoffs. The live Classic renderer blends two separable tent filters, 15 × 15 pixels for diffuse material and 7 × 7 for well-sampled dense knots. The blend uses local density and sample counts before exposure. A logarithmic scale maps low densities to blue and high densities to gold. The screen-space histogram reuses the force grid’s scratch memory. The [Adaptive renderer](rendering.md#web-and-galaxy-appearance) also accumulates line-of-sight motion and log density, weighted by each particle’s contribution to the image.

This model has no physical length calibration, dark energy, gas, star formation or feedback. The initial density spectrum is illustrative. Force resolution is limited to a few grid cells regardless of particle count. Deep zoom or a thin slice can reveal individual particles. Repeated features at wide angles can be images of the same periodic volume. Late in expansion matter concentrates into very few knots, so a thin slice may look nearly empty. Try increasing slice thickness or moving the slice.

### How the buffers interact

The 512M preset splits storage into eight groups of 64M. The 1B preset uses fifteen groups of 64M and a final group of 40M. The renderer waits for each GPU dispatch to finish so a long solve can run in short pieces. For each force calculation, all groups deposit their mass before a single FFT solve. Each group samples the same force field. Density uses the total particle count. This also applies to the initial glass relaxation and the two local refinement patches.

Through 512M, each four-float vector has a spare component for lighting. At 1B, tightly packed three-float vectors keep the same physics precision and save eight bytes per particle. After the drift the renderer saves one mass value per mesh cell, including a separate 128³ refinement grid when enabled. Projection interpolates these cached grids at the particle positions. Tracers retain their own brightness in a fourth component.

The halo tracker takes samples at the same global stride across buffer boundaries. Rotation combines partial sums in global order, and cooling averages all velocities in each occupied cell before applying damping. Each tracer advances once per force pass. The renderer combines all groups in one histogram before shading the image.

## Checks on the grid and growth

With 2,097,152 particles and zero imposed contrast, the largest normalized Fourier amplitude along the three axes at one mesh-cell spacing was **0.30%** for glass. Aligned lattice sites give 100% by construction. The RMS fluctuation of counts in 16³ bins was **1.51%**, compared with 4.42% expected for independent random points. These are checks on the initial particle distribution, before displacement or any display filtering.

A second test places small longitudinal waves on the three axes and measures their growth over 48 steps at resolution 256. The expected linear growth factor was 1.997038. The GPU measured 1.996756 on each axis at 128³ and 1.995876–1.995877 at 256³. This checks large-scale growth and normalization of the packed FFT. It does not measure accuracy in nonlinear collapse.

## Exploring the periodic volume

The simulation wraps along X, Y and Z. The previous default **Fixed** selected a layer just 20% of a box width thick. After a 90° turn that layer appeared edge-on, so only a narrow strip was visible.

**Volume** uses a sphere centered on the camera pivot. The renderer includes periodic images in all three directions. The default radius is 0.8 box widths. The inner 70% of the radius has full weight, then the weight smoothly falls to zero. Rotating keeps each image’s weight constant. Objects can still move outside the viewport. Pan to change the center or zoom in to separate overlapping features. Zooming out far enough shows the circular outline. The radius slider covers 10% to 125% of one box width.

For a thinner view, **Follow** turns a slice with the camera. This lets you scan through layers as you orbit. Switch to **Fixed** to hold the current plane in space. **Home** resets the orientation, center and zoom. To reproduce earlier command lines, specifying `--slice` or `--depth` alone selects Fixed unless you also set `--slice-mode` or `--radius`.

## Choosing a field, mesh and particle count

We compared all 12 combinations of 4,096,000 and 8,000,000 particles, 128³ and 256³ gravity meshes, and 64³, 128³ and 256³ initial fields. Captures used seed 42, glass, step 512 (a = 1), Volume at radius 0.8, exposure 1 and the previous contrast of 0.115.

| Initial field | Appearance at the same contrast |
|---|---|
| 64³ | Broad, easy-to-follow filaments and fewer fine branches |
| 128³ | More small knots and branches, with the larger structures still visible |
| 256³ | Many short, faint structures and less distinct voids. Long filaments were harder to trace |

The initial field is generated once on the CPU. Raising its resolution increases startup work and temporary memory. The gravity mesh runs every step. Going from 128³ to 256³ halves the cell spacing and increases the GPU field buffer from 40 to 320 MiB. The finer mesh gives narrower structures. At the same mesh size, 8,000,000 particles reduce grain relative to 4,096,000. Some small peaks can still come from particle sampling noise.

The current defaults favor long strands with **8,000,000 particles, a 64³ initial field and a 128³ gravity mesh**. The earlier detailed preset used a 128³ initial field and a 256³ gravity mesh. At the higher contrast of 0.165, the 128³ field still showed brighter knots and darker gaps than the 256³ field at a = 1. At 128³, 4,096,000 particles approach 60 FPS on the tested GPU with Classic.

## Live performance

Windows x64, Intel Core Ultra 7 265H with Arc 140T, .NET 10 Release single-file build, SDL3 Direct3D 12, 1280 × 800 main view, controls visible, Volume at radius 0.8, 1× speed, glass, seed 42, 128³ initial field and contrast 0.165. All four runs used the same 512-step replay with orbit, pan and cursor-centered zoom. Each reached a = 1.

| Particles | Mesh | Full FPS | Full steps/s | Steady FPS | Steady steps/s | p95 frame interval |
|---:|---:|---:|---:|---:|---:|---:|
| 4,096,000 | 128³ | 59.62 | 59.28 | 59.88 | 59.88 | 16.84 ms |
| 8,000,000 | 128³ | 37.78 | 37.56 | 37.85 | 37.85 | 33.57 ms |
| 4,096,000 | 256³ | 20.04 | 19.92 | 19.96 | 19.96 | 66.63 ms |
| 8,000,000 | 256³ | 16.20 | 16.11 | 16.15 | 16.15 | 66.89 ms |

Full rates include early stalls and the final wait for the GPU. They exclude the one-time glass preparation, field seeding, pipeline setup and a preview of step zero. Steady rates measure submission cadence from step 8 to the last step. FPS counts submitted frames. It does not measure scanout. At 1× the scheduler issues at most one solve per frame. A thicker slice, larger visible volume or higher pixel count can increase projection cost.

## Reproduce the measurements

Run from the repository root in PowerShell. Each profile writes `profile.json` with individual frame samples and `controls.png` when the panel is visible. An explicit profile target takes precedence over pause at a = 1.

```powershell
dotnet publish src -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o .artifacts/win-x64
.\tools\web-motion.ps1
$app = '.\.artifacts\win-x64\GravityCloud.exe'
foreach ($mesh in 128, 256) {
    foreach ($n in 4096000, 8000000) {
        $web = @('--mode', 'web', '--backend', 'direct3d12', '--n', $n, '--mesh', $mesh)
        & $app @web --profile-steps 512 --camera captures/web-motion.json --out "captures/live-$n-$mesh" | Out-Host
        foreach ($field in 64, 128, 256) {
            & $app @web --field $field --contrast 0.115 --capture-steps 512 --out "captures/web-$n-$mesh-$field" | Out-Host
        }
    }
}
& $app --mode web --capture-steps 512 --out captures/default | Out-Host
& $app --mode web --field 256 --capture-steps 512 --out captures/fine-field | Out-Host
dotnet test tests -c Release --filter "Name~InitialField"
$env:GRAVITY_TEST_BACKEND = 'direct3d12'
dotnet test tests -c Release --filter FullyQualifiedName~GpuWeb
$env:GRAVITY_TEST_BACKEND = 'vulkan'
dotnet test tests -c Release --filter FullyQualifiedName~GpuWeb
```

The explicit GPU tests check a knot across a periodic seam during orbit, the glass distribution, linear growth on both meshes, camera rotation, rewind and repeatability at an odd viewport size. Windows was tested with Direct3D 12 and Vulkan. Metal shaders are included. macOS and Linux were not tested.
