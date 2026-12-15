# From glass to a rotating galaxy

Galaxy is a [Cosmic Web](cosmic-web.md) run with one tracked halo and optional finer gravity around it. In **Halo** mode a series of small velocity changes spins the original matter. In **Tracers** mode a separate rotating disk responds to the live gravitational field. Both are visualization experiments with assigned angular momentum. Optional local damping mimics a loss of random motion. The simulator omits gas pressure, radiative cooling and star formation.

![The rotating clump in the movie](galaxy.png)

## Try it in the viewer

```sh
dotnet run -c Release --project src -- --mode galaxy
```

Press **5** for Galaxy or **4** for Cosmic Web. Switching modes starts a new run. Galaxy uses Shell by default and inherits the web seed, particle count, layout, mesh, contrast and integration resolution when switching from Cosmic Web.

- **Jump to spin** simulates ahead and pauses shortly after rotation starts. It can take a minute or more at eight million particles. The expansion slider shows the seek target and marks the spin step in gold. Scrubbing back replays from the seed.
- In **Halo & camera**, choose one of four density peaks, a spin step and standard or finer gravity. **Track halo** centers the target and zooms in. Drag to orbit, pan with the right mouse button and zoom with the wheel. **Home** resets your manual adjustments. **Free** removes the automatic framing.
- In **Rotation**, choose **Halo** or **Tracers**. Change the radius, tilt, azimuth and rotation speed. Negative rotation reverses the spin. **Spin-up** sets the duration of the change in reference steps for either source. Changing the source restarts the simulation. Editing the spin after it has started rewinds the simulation. Click **Jump to spin** to compare.
- For **Tracers**, open **Halo & camera** to adjust **Web light** and **Disk light** during playback or while paused. Turn disk light down to zero to inspect the surrounding matter. Press **E** to export the scene and camera for the [CLI](rendering.md).

For the same encounter and halo rotation as the movie, launch with the settings below. The movie also animates camera orientation, zoom, exposure and playback speed.

```sh
dotnet run -c Release --project src -- --mode galaxy --seed 42 --anchor 0.111,0.726,0.975 --rotation-source halo
```

## What happens in the movie

The [movie configuration](../examples/galaxy.json) runs one simulation from step 0 through step 782. The camera turns at 1° per second for the entire 88-second shot, including the zoom. It starts at 80° yaw and ends at −8° relative to the default web view. The time keys slow the simulation during the encounter. Times below are rounded.

| Elapsed | Step | Event |
|---|---:|---|
| 0 s | 0 | Eight million particles start from the displaced glass at scale factor 0.025. |
| 29 s | 501 | The web has formed. Filaments feed dense knots. |
| 45 s | 610 | The tracker selects a density peak near the supplied anchor. The camera begins to follow it and local refinement ramps up. |
| 63 s | 706 | The program adjusts velocities in the existing clump. Its positions, particle count and light stay continuous. |
| 66 s | 716 | The core turns and its outer material stretches into irregular arms. |
| 69–80 s | 724–754 | The arms wind up and stretch in the changing field as the camera continues around the clump. |
| 88 s | 782 | The shot ends as a nearby clump crosses the field. |

**Halo selection.** The CPU ranks occupied cells by the mass in a periodic 3×3×3 neighborhood on a 128³ grid of sampled particles. It suppresses nearby candidates to give distinct choices. An optional anchor biases that search toward a region of the box. Subsequent tracking predicts the core position and recenters it using shrinking spheres. Coordinates can pass outside [0,1] to keep motion continuous across box faces. The anchor chooses a starting region only. It never sets an orbit.

**Camera tracking.** The sampled peak can shift back and forth as particles pass through the core. The camera estimates the clump's position and velocity from successive measurements and follows a cubic spline through the filtered positions. It stays about one tracking interval behind steady motion. At the example's resolution the tracker updates every two simulation steps, roughly 0.36 seconds apart near 0:54. The smoothing affects the view and local light falloff only. The gravity patch and spin calculation still use the measured center.

**Visibility during the zoom.** The automatic approach keeps the wide shell at its original center and radius. This prevents its far side from sweeping over unrelated strands. As the camera closes in, the renderer gradually transfers the light to a soft sphere around the tracked halo. The sphere's weight decreases with distance from the core and stays the same as the camera orbits. Both views share one projection and the renderer combines their contributions before tone mapping. The original web continues evolving at every depth.

**Local forces.** The parent mesh continues to evolve the entire web. The GPU solves the same tapered neighborhood on 32³ and 128³ grids and adds the difference between their forces to the parent force. This reduces double counting and provides four times the spatial resolution near the core. The correction grows over 52 steps at the default integration resolution. From selection onward the solver takes six smaller ticks per step with refinement, or three without it, at that resolution. Refinement and smaller time steps can change the web's subsequent trajectory.

**Spin-up timing.** The default nine steps at 512 resolution take about four seconds in the Retribution movie, from 1:18.65 to 1:22.64. The simulator uses a cubic ease with zero slope at both ends. Playback rate and movie retiming determine the duration on screen. Changing the integration resolution preserves the same expansion interval. Set `--spin-steps 0` for an instantaneous change.

**Halo rotation.** The [GPU rotation pass](../src/Shaders/web.rotation.comp.hlsl) reuses the mesh scratch buffer to measure a 1,025-bin radial profile and the core velocity at each substep during spin-up. The solver estimates a circular frequency from the enclosed mass and softened radius. It steers velocities toward tangential flow and a smaller settling motion toward the selected plane. At spin 1 the nominal total blend is 97% over the inner half of the radius and tapers smoothly to zero at the outer edge. Each substep applies the new fraction of the blend relative to the fraction still available. The solver removes the net kick with the same weights on every substep to conserve linear momentum. This intervention changes energy and angular momentum and affects the subsequent gravitational field. Spin 0 skips the change. To see the effect with the same camera and refinement, render the example with `--disk-spin 0 --out renders/halo-control`.

**Optional tracer disk.** At the tracked center the CPU reads back only the GPU mass profile and bulk velocity (4,128 bytes). Tracers start in a truncated exponential disk with Gaussian thickness, tangential velocities estimated from the enclosed mass, and a small random velocity dispersion. The solver activates progressively more of the randomized disk over the spin-up interval. Each new group starts around the current center. Inactive tracers receive no force and emit no light. Light tapers off near the initial disk edge. Each tracer keeps its own brightness as it moves so arms can still extend beyond that edge. Adaptive maps tracer light through the warm palette and preserves detail in bright cores. Tracers feel the same gravity as the matter particles and never deposit mass. The initial disk is an assumption. Its arms develop through orbital motion in the simulated field. They are transient and vary with the halo, orientation and time of insertion.

## Cooling and light

In **Cooling**, set **Local damping** to 2 for the strong effect in the [64M movie](../examples/retribution-64m-local-1080p.json). Keep **Dense cores** at **Full rate** to form compact knots and long, thin streams. Choose **Reduce** to retain more internal motion in dense regions. Zero damping leaves the original dynamics unchanged. **Jump to cooling** seeks to the end of the ramp and pauses. Editing a cooling event that has already affected the simulation rewinds it. Lighting changes apply immediately.

At each substep, the [GPU cooling pass](../src/Shaders/web.cooling.comp.hlsl) bins matter within ten reference cells of the tracked center into cubes half a reference cell wide. The grid shifts deterministically each tick. The shader multiplies velocity relative to each cube's mean by `exp(−rate × Δln a)`. It reuses the gravity scratch buffer for population and fixed-point velocity sums. It leaves distant matter and massless tracers alone. Local momentum is conserved up to rounding. Damping changes energy and can change angular momentum.

With **Reduce**, a smooth taper lowers the rate from full strength to zero between 1,024 and 8,192 particles per cube at 64M. The thresholds scale with particle count. Strong damping can contract a core below the local force spacing. Treat those details as illustrative.

**Fine light** blends in a brightness estimate from the 4× finer 3D density mesh as the camera approaches the halo. It requires **Track halo**, **4× finer** gravity and Shell view. Only the close layer changes. The wide view retains its filament weighting. Use zero to keep the original close-up lighting.

## CLI and JSON controls

Set `simulation.mode` to `"galaxy"` and place the fields below in `simulation.galaxy`. The usual web initialization controls apply. Use Shell or Volume. The default resolution is 512 steps to scale factor one. The default spin step and the interval between selection and rotation scale with that resolution. An explicit `birthStep` is absolute. New standalone runs use Halo. Choose `rotationSource` explicitly in JSON. Existing galaxy objects without this field still select tracers. Omitting `spinSteps` uses the new gradual transition for both sources. In fresh CLI runs, tracer-specific options (`--tracers`, `--disk-thickness`, `--web-light`, `--disk-light`) also select Tracers unless you specify a source.

| JSON field | CLI | Default | Meaning |
|---|---|---|---|
| `rotationSource` | `--rotation-source` | halo | `halo` spins the original matter, `tracers` adds a luminous disk |
| `halo` | `--halo` | 1 | Peak rank, 1–4 |
| `anchor` | `--anchor` | omitted | JSON array of three box coordinates in [0,1], comma-separated on the CLI |
| `birthStep` | `--birth-step` | 706 at 512 | Selection occurs 96 steps earlier at 512 |
| `refine` | `--refine` | true | Local gravity correction |
| `follow` | `--follow` | true | Automatic camera approach and tracking |
| `tracers` | `--tracers` | 196608 | Disk particles, 4096–1048576 |
| `diskRadius` | `--disk-radius` | 5.2 | Outer radius, 1–9 |
| `thickness` | `--disk-thickness` | 0.045 | Vertical standard deviation, 0.005–0.6 |
| `tilt` | `--disk-tilt` | 14 | Degrees from the positive Z axis, 0–180 |
| `azimuth` | `--disk-azimuth` | 55 | Degrees around Z, −360 to 360 |
| `spin` | `--disk-spin` | 1 | Tangential speed multiplier, −2 to 2 |
| `spinSteps` | `--spin-steps` | 9 | Spin-up or tracer activation duration in 512-resolution steps, 0 to 96 |
| `localDamping` | `--local-damping` | 0 | Local loss rate per unit log(a), 0–4 |
| `limitDensity` | `--limit-density on\|off` | false | Ease off in dense cores |
| `coolingStep` | `--cooling-step` | spin + 32 reference steps | Absolute start step, from spin through 12 × resolution |
| `coolingRamp` | `--cooling-ramp` | 16 | Smooth ramp in 512-resolution steps, 0–256. Zero starts immediately |
| `fineLight` | `--fine-light` | 0.7 | Close-up fine-density weighting, 0–1 |
| `webLight` | `--web-light` | 0.035 | Web brightness multiplier once all tracers are active, 0–1 |
| `diskLight` | `--disk-light` | 1 | Independent disk brightness, 0–5 |

Tracer count, thickness and both light gains apply only to Tracers. Radius and thickness use units of 1/128 of the box width on both parent meshes. Use `on` or `off` for CLI toggles and JSON booleans in a file.

## Render the 720p sequence

Run these commands from the repository root with .NET 10 and FFmpeg. The first writes 2,640 PNGs. The second applies a centered three-frame temporal filter, short fades and H.264 encoding at 30 fps. Use another output name to keep an existing video.

```sh
dotnet run -c Release --project cli -- render --config examples/galaxy.json
ffmpeg -v error -n -framerate 30 -start_number 0 -i renders/galaxy-orbit-720p/frame-%06d.png -vf "format=gbrp,tpad=stop=1:stop_mode=clone,tmix=frames=3:weights='1 2 1',trim=start_frame=1,setpts=N/(30*TB),fade=t=in:s=0:n=20,fade=t=out:s=2604:n=35,scale=out_color_matrix=bt709:out_range=tv,format=yuv420p" -an -c:v libx264 -preset medium -crf 14 -colorspace bt709 -color_primaries bt709 -color_trc bt709 -movflags +faststart -metadata title="Cosmic Web - From Glass to Galaxy" renders/glass-to-galaxy-orbit-720p.mp4
```

For a quick check, append `--preview-frames 0,750,1440,1885,2080,2490` to the render command. The example enables resume. It verifies and reuses matching frames on a subsequent full run. Use a separate `--out` folder after changing the scene or upgrading the renderer, since a previous run can have the same settings and different shaders.
