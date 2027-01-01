# Rendering PNG sequences

**GravityCloud.Cli** uses the desktop application's physics and GPU renderer without opening windows. It writes one lossless PNG per video frame, plus a configuration, a manifest and a text log. It needs a working SDL video driver and GPU even for cloud simulations that compute gravity on the CPU. The interactive app and its `--capture-steps` diagnostic mode remain available.

## First render

Run from the repository root with .NET 10. This creates 60 images of a rotating cloud in a new directory.

```sh
dotnet run -c Release --project cli -- render --mode cloud --preset rotating --n 4096 --camera orbit --duration 2 --fps 30 --size 1280x720 --out renders/first
```

For Windows, publish the console executable with the following command. The framework-dependent build needs the .NET 10 runtime.

```powershell
dotnet publish cli -c Release -r win-x64 -p:SelfContained=false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o .artifacts/win-x64
$cli = '.\.artifacts\win-x64\GravityCloud.Cli.exe'
& $cli --help
```

The [Cosmic Web example](../examples/cosmic-web.json) generates a 30-second 4K sequence at 60 FPS. The [cloud example](../examples/rotating-cloud.json) uses 65,536 particles, GPU Barnes–Hut and an orbiting camera. Start with a preview.

```powershell
& $cli render --config examples/cosmic-web.json --dry-run
& $cli render --config examples/cosmic-web.json --preview-frames 0,450,900,1350,1799
& $cli render --config examples/cosmic-web.json --resume
```

The five preview PNGs use the same timeline and filenames as the full job. The last preview still requires the simulation to advance from the initial state through the end of the sequence. For a smaller test, choose a separate folder and reduce the resolution and frame count.

```powershell
& $cli render --config examples/cosmic-web.json --size 1280x720 --duration 4 --fps 15 --steps-to-one 512 --out renders/test
```

## From the viewer

Pause on a composition, then press **E** or click **Export**. The app writes `render-<timestamp>.json` in the capture directory (default `captures`) and assigns a new output folder beside it. The exported scene contains the current settings, image dimensions, camera position and orientation, and any fixed slice plane. It uses a static camera by default.

```powershell
$scene = Get-ChildItem captures/render-*.json | Sort-Object LastWriteTime -Descending | Select-Object -First 1
& $cli render --config $scene.FullName --dry-run
& $cli render --config $scene.FullName --camera orbit --size 1920x1080 --duration 10 --fps 30
```

By default the export replays from step zero to the step you were viewing. At step zero it uses the standard simulation range. For a frozen orbit set both step endpoints to the same value. The renderer regenerates the simulation from the seed and current parameters. Changes in solver, time step or opening angle made partway through an interactive run cannot be reconstructed. Keep the same aspect ratio to preserve framing.

## Settings

Options on the command line override JSON regardless of order. All relative paths use the process working directory. Supply `--out` or `output.directory`. The output always includes a resolved `config.json` that can be used as input. Unknown JSON fields or arguments fail validation. Use `--help` for the complete list.

| Purpose | Command-line arguments | JSON fields |
|---|---|---|
| Scene | `--mode cloud\|web\|galaxy`, `--n`, `--seed` | `simulation.mode`, `particles`, `seed` |
| [Galaxy](galaxy.md) | `--rotation-source halo\|tracers`, `--halo`, `--anchor`, `--birth-step`, `--spin-steps`, `--refine`, `--follow`, `--tracers`, `--local-damping`, `--cooling-step`, `--cooling-ramp`, `--limit-density`, `--fine-light`, disk and light options | `simulation.galaxy` |
| GPU API | `--backend auto\|direct3d12\|vulkan\|metal` | top-level `backend` |
| Web | `--layout`, `--mesh`, `--field`, `--contrast`, `--steps-to-one` | `simulation.layout`, `gravityMesh`, `initialField`, `initialContrast`, `stepsToOne` |
| Cloud | `--preset`, `--compute`, `--solver`, `--theta`, `--epsilon`, `--dt`, `--workers` | same names in `simulation` |
| Video | `--duration`, `--fps` | `timeline.duration`, `fps` |
| Image | `--size 1920x1080`, `--exposure`, `--hud`, `--no-hud` | `render.width`, `height`, `exposure`, `hud` |
| Web view | `--view volume\|fixed\|follow\|shell`, `--radius`, `--slice`, `--depth` | `render.view`, `radius`, `slice`, `depth` |
| Shell | `--shell-radius`, `--shell-thickness`, `--filament-emphasis` | `render.shellRadius`, `shellThickness`, `filamentEmphasis` |
| Web and Galaxy appearance | `--palette`, `--sharpness`, `--glow`, `--highlights`, `--temporal-smoothing` | `render.palette`, `sharpness`, `glow`, `highlights`, `temporalSmoothing` |
| Cloud appearance | `--color`, `--particle-size` | `render.color`, `particleSize` |
| Camera | `--camera`, `--interpolation`, `--orbit-degrees` | `camera.preset`, `interpolation`, `orbitDegrees`, optional `keyframes` |
| Destination | `--out`, `--resume` | `output.directory`, `resume` |

### Web and Galaxy appearance

The CLI uses **Adaptive** for Web and Galaxy jobs that omit the palette. The live viewer starts with **Classic** for speed. Use **Style** to change the look without restarting. Exporting with **E** records the selected palette explicitly. Use a new output folder when switching between old and new builds.

| Palette | Image |
|---|---|
| `adaptive` | Local 3D density warms bright knots. Line-of-sight motion separates the two sides of rotating halos. |
| `density` | Blue for diffuse material through coral and gold for dense knots. |
| `velocity` | Approaching matter shifts toward cyan, receding matter toward coral. The hue follows the camera axis and includes bulk motion. |
| `violet` | Projected brightness maps to violet, peach and gold. |
| `classic` | Original blue and gold projection with broad spatial filtering. |

These are illustrative colors. The simulation tracks collisionless matter and does not model gas temperature. Adaptive tracks the gradual change in halo velocity. Only with `--spin-steps 0` does it ease the velocity tint down and back up inside the halo over three expansion steps at the default resolution. This prevents a one-frame color jump. Velocity always shows the instantaneous motion.

Non-classic palettes mix subpixel points, a 3×3 fine layer, a 13×13 diffuse layer and a wider glow. **Sharpness** (default `0.6`) controls point detail. **Diffuse glow** (default `0.2`) adds light around each structure. **Soften peaks** (`highlights`, default `0.8`) compresses the brightest part of the palette to retain color in dense cores. These three settings accept 0–1. Classic keeps its original spatial filter and does not accept them. For the previous look use `--sharpness 0.5 --glow 0.5 --highlights 0` and in Galaxy add `--fine-light 0`.

**Frame blend** (`temporalSmoothing`, `0–1`, default `0`) works with all five palettes. At 1, each image averages the current and previous unfiltered frames. At 0, there is no blending. The first frame always stands alone. Preview and resume render the preceding frame when needed without saving it. The HUD is drawn after blending. This filter is independent of the reserved `motionBlur` setting.

Glass supports 16M, 32M, 64M, 128M, 256M, 512M and 1B particles. Lattice uses perfect cubes through 8M. The [Retribution example](../examples/retribution-32m-720p.json) uses 32M particles with the 128³ gravity mesh, 64³ initial field, local gravity refinement and a continuous orbit. To preview the same seven timestamps at 720p, then render the remaining frames, run

```sh
dotnet run -c Release --project cli -- render --config examples/retribution-32m-720p.json --preview-frames 150,905,1590,1985,2662,3290,4550
dotnet run -c Release --project cli -- render --config examples/retribution-32m-720p.json --resume
```

To compare the web, approach and spin-up at 1080p, use separate output directories for each particle count. The same seed preserves the large-scale structure. The smaller structures and subsequent orbits can differ.

```sh
dotnet run -c Release --project cli -- render --config examples/retribution-32m-720p.json --size 1920x1080 --n 32000000 --preview-frames 905,1590,1985,2360,2420,2480,2579,2662,2805 --out renders/adaptive-1080/32m
dotnet run -c Release --project cli -- render --config examples/retribution-32m-720p.json --size 1920x1080 --n 64000000 --preview-frames 905,1590,1985,2360,2420,2480,2579,2662,2805 --out renders/adaptive-1080/64m
```

### Render the 128M Retribution movie

The [128M preset](../examples/retribution-128m-local-1080p.json) uses Glass, Adaptive and Shell at 1920 × 1080. The exposure increase starts at 2 seconds, reaches 12% at 7 seconds and 22% at 21 seconds. It holds through 48 seconds and eases back to the original curve by 1:04. Camera motion, halo spin, strong local damping and close-up lighting follow the 64M film. The exposure adjustments live in this preset's camera keys. Changing particle count by itself preserves the exposure of other jobs.

The two particle arrays each require a 2,048,000,000-byte GPU buffer. Plan for about 4 GiB of GPU memory plus headroom for the driver and CPU staging. The full sequence contains 4,770 PNGs. Choose a drive with enough free space and pass the same `--out` directory to both commands to reuse previews. Even a single late frame requires replaying the simulation from the start.

```sh
dotnet run -c Release --project cli -- render --config examples/retribution-128m-local-1080p.json --preview-frames 150,450,905,1350,1590,1800
dotnet run -c Release --project cli -- render --config examples/retribution-128m-local-1080p.json --resume
```

### Preview Retribution at 256M

Override the particle count on the [128M preset](../examples/retribution-128m-local-1080p.json) to keep its camera, timeline, exposure and local damping. The 256M option automatically uses higher precision for both gravity and light. The change in precision and the new glass realization can affect the brightness of strands and the evolution of the selected halo. Use a separate output directory for each resolution.

```sh
dotnet run -c Release --project cli -- render --config examples/retribution-128m-local-1080p.json --n 256000000 --size 1920x1080 --preview-frames 900,1500,2445,4040,4769 --out renders/retribution-256m-1080p
dotnet run -c Release --project cli -- render --config examples/retribution-128m-local-1080p.json --n 256000000 --size 3840x2160 --preview-frames 900,1500,2445,4040,4769 --out renders/retribution-256m-4k
```

Use a 64-bit process and a GPU backend that supports two 4,096,000,000-byte storage buffers. The buffers together use 7.63 GiB. The 4K Adaptive histogram uses 192 MiB of shared scratch space with this preset. Leave headroom for the driver, render targets, readback and operating system. On an integrated GPU these allocations draw from the same physical memory.

### Preview Retribution at 512M

The 512M option keeps the same gravity and light precision as 256M. All particles contribute to a common mesh and image. The preset retains the same seed, exposure, timing, orbit and local damping. The new glass can change the detailed path of the tracked halo.

```sh
dotnet run -c Release --project cli -- render --config examples/retribution-128m-local-1080p.json --n 512000000 --size 1920x1080 --preview-frames 900,1500,2445,2850,4040,4769 --out renders/retribution-512m-1080p
dotnet run -c Release --project cli -- render --config examples/retribution-128m-local-1080p.json --n 512000000 --size 3840x2160 --preview-frames 900,1500,2445,2850,4040,4769 --out renders/retribution-512m-4k
```

The eight groups of 64M particles each have a position buffer and a velocity buffer. Together the sixteen buffers require 15.26 GiB of GPU memory. Use `--dry-run` to validate settings without allocating GPU memory.

### Preview Retribution at 1B

For the full production run and both finished cuts, use the [1B export script](../tools/retribution/README.md). It uses the same preset with Direct3D 12 and adds the titles and music outside the simulator.

The viewer and CLI accept `1000000000` for Web or Galaxy with Glass. The following command keeps the Retribution timeline, Shell camera, Adaptive palette, gradual halo rotation and strong local damping. It writes three 4K PNGs. A late preview still needs every preceding gravity step.

```sh
dotnet run -c Release --project cli -- render --config examples/retribution-128m-local-1080p.json --n 1000000000 --size 3840x2160 --preview-frames 0,450,900 --out renders/retribution-1b-4k
```

Each particle keeps six 32-bit floats across a pair of GPU buffers. The 32 buffers total 22.35 GiB. At 4K with a 128³ mesh and refinement, allow another 192 MiB for the histogram and 16 MiB for light grids, plus driver, image and operating system headroom. The CLI reports initial mesh, particle and upload storage. Actual peak use depends on the backend, output and other applications.

Above 8M, two temporary sorting arrays use at most 384 MB combined. Sorting now precedes glass relaxation, which changes the sampling order for halo tracking. Start a new output folder for large glass jobs made with earlier builds. The CLI rejects incompatible manifests on `--resume`.

### Render the 64M Retribution movie

The full 1080p cut uses the same camera and timeline as the 720p example. The original halo starts spinning at step 706 and reaches full strength over nine reference steps, about four seconds on screen. The command writes 4,770 frames and saves the resolved settings in the output folder's `config.json`. Run it again to resume an interrupted render.

The [local damping preset](../examples/retribution-64m-local-1080p.json) uses the same timeline and camera. At step 738 (1:35), local damping begins a smooth 16-step ramp to rate 2. Density suppression stays off. The new lighting uses 70% fine density and 80% highlight compression. See [Cooling and light](galaxy.md#cooling-and-light) for the controls.

```sh
dotnet run -c Release --project cli -- render --config examples/retribution-64m-local-1080p.json
```

For the previous 64M version without cooling, run

```sh
dotnet run -c Release --project cli -- render --config examples/retribution-32m-720p.json --n 64000000 --size 1920x1080 --out renders/retribution-64m-adaptive-1080p --resume
```

Add music separately with FFmpeg using the [included recording](../tools/retribution/README.md#music) of *Retribution* by Mehul Choudhary. The following command preserves the 30 fps timing and adds short opening and closing fades. This example uses the 128M preset. If you specified `--out`, use that frame directory as the first input. For the 64M cuts, substitute `64m-local-1080p` or `64m-adaptive-1080p` and update the title. Generated frames and movies stay outside Git.

```sh
ffmpeg -n -framerate 30 -i renders/retribution-128m-local-1080p/frame-%06d.png -i tools/retribution/retribution.mp3 -map 0:v:0 -map 1:a:0 -t 159 -vf "format=gbrp,fade=t=in:s=0:n=20,fade=t=out:s=4734:n=35,scale=out_color_matrix=bt709:out_range=tv,format=yuv420p" -c:v libx264 -preset medium -crf 13 -colorspace bt709 -color_primaries bt709 -color_trc bt709 -x264-params colorprim=bt709:transfer=bt709:colormatrix=bt709 -af "aresample=48000,volume=-6.5dB,afade=t=out:st=157.8:d=1.2" -c:a aac -b:a 320k -movflags +faststart -metadata title="Cosmic Web - From Glass to Galaxy | Retribution - 128M Adaptive with local damping" -metadata comment="Music by Mehul Choudhary - Retribution" renders/glass-to-galaxy-retribution-128m-local-1080p.mp4
```

For the 32M, 720p sequence, substitute `renders/retribution-32m-spinup-720p/frame-%06d.png` and choose a different output filename.

### Timing

The default is 30 seconds at 60 FPS. The frame count is duration times FPS, rounded to the nearest integer with halves rounded up. Frame zero samples the start and the last frame samples the end. A one-frame job samples the start. Render time and display refresh have no effect on the trajectory.

Choose one simulation range. Increasing video FPS adds output samples. Physics accuracy depends on the integration settings.

- **All modes** accept `--start-step` and `--end-step` (`timeline.startStep` and `endStep`). The start defaults to zero. A step range overrides the physical units or step keys in a JSON scene.
- **Variable speed** uses an array of `{ "time": 0, "step": 0 }` entries in `timeline.stepKeys` in place of other ranges. Give at least two keys, with times increasing from zero to the video duration and steps increasing or staying equal. The renderer interpolates steps linearly. Equal steps hold the simulation while the camera can move. A duration override rescales the key times.
- **Galaxy** accepts the same scale controls as Cosmic Web. By default it runs from step zero until one fifth of the integration resolution past the spin step. At the default settings that is step 808. The [Galaxy movie](../examples/galaxy.json) speeds through the early growth and slows down for the close encounter.
- **Cosmic Web** defaults to `--start-scale 0.32 --end-scale 1.10 --progression linear` to show filaments forming. If you give only one scale, the other endpoint defaults to 0.025 for the start or 1 for the end. Use `--start-scale 0.025 --end-scale 1 --progression logarithmic` for uniform sampling in ln(a) from the initial state. The default integration resolution is 512 steps to a = 1. An export uses the viewer's integration resolution. Values above 1 continue expansion.
- **Isolated cloud** uses `--start-time 0 --end-time 2` (`startTime`, `endTime`) in simulation units. `--dt` sets the integration step.

The cloud interpolates the positions and velocities in consecutive snapshots. Cosmic Web uses the GPU's staggered velocity to undo a fraction of the last drift before computing periodic copies. Neither method changes subsequent gravity calculations.

### Camera

The default Cosmic Web view is a fixed slice at 50% center, 14% thickness and 1.15× exposure. Keep camera turns small for this view. For a 90° orbit, use `--view shell` to highlight a spherical layer, `--view volume` for the whole region or `--view follow` to rotate the slice with the camera.

Choose `static` (default), `orbit` (90° yaw), `zoom` (2×) or `fly-through` (move along the initial viewing direction). A CLI preset replaces the JSON keyframes and orbit angle. For a custom path, supply a JSON array under `camera.keyframes`.

```json
{
  "camera": {
    "interpolation": "smooth",
    "keyframes": [
      { "time": 0, "yaw": 0, "zoom": 1 },
      { "time": 15, "yaw": 30, "pitch": 10, "zoom": 1.2 },
      { "time": 30, "yaw": 75, "pitch": 20, "zoom": 1.6 }
    ]
  }
}
```

Times are increasing seconds from the start of the video. A duration override rescales the keyframe times. Before the first keyframe and after the last, keyframed values hold steady. The angles `yaw`, `pitch` and `roll` are degrees relative to the starting orientation. Use intermediate keyframes for arcs over 180°. Each key can set an absolute `target` of `[x,y,z]`, a positive zoom multiplier, `exposure` and a volume `radius`. Omitted values use the starting pose and render settings. Web targets are in box widths and may cross periodic boundaries.

For a continuous turn, set `camera.orbitDegrees` or `--orbit-degrees` to the signed total angle. This adds a constant-rate turn around the starting camera's up axis, independent of keyframe easing and simulation speed. It replaces the default 90° turn of the `orbit` preset. The [Galaxy example](../examples/galaxy.json) uses −88° over 88 seconds and keeps yaw, pitch and roll identical at every key so that only this turn changes the orientation. You can use angles larger than 180° for this continuous turn.

Orientations use quaternion interpolation. Zoom is logarithmic. The default `smooth` eases into and out of each keyframe. Choose `linear` to move at a constant rate within each segment. Exported cameras include the starting quaternion in XYZW order, pivot, distance and reference distance.

### Shell

The [Shell example](../examples/shell-orbit.json) freezes expansion at a = 1 and rotates 90° in 12 seconds. Render five previews, then fill in the remaining frames with the second command.

```powershell
& $cli render --config examples/shell-orbit.json --preview-frames 0,90,180,270,359
& $cli render --config examples/shell-orbit.json --resume
```

For a growing web with a different layer, try this command.

```powershell
& $cli render --mode web --view shell --shell-radius 0.8 --shell-thickness 0.1 --filament-emphasis 0.75 --size 1280x720 --fps 30 --duration 10 --camera orbit --out renders/growing-shell
```

| JSON field under `render` | Range | Default | Meaning |
|---|---:|---:|---|
| `shellRadius` | 0.1–1.25 | 0.836 | Distance from the camera pivot to the peak of the layer in box widths. The separate `radius` field controls Volume. |
| `shellThickness` | 0.02–0.30 | 0.08332 | Full width at half maximum in box widths. The edges fade smoothly. |
| `filamentEmphasis` | 0–1 | 1 | Amount of 3D density weighting. Zero keeps the shell geometry with equal particle weights at a given location. |

Each camera keyframe can override these three fields in Shell view. They interpolate like exposure, with omitted values taken from `render`. Keep the pivot and radius constant to track the same layer through an orbit.

Shell samples the gravity grid before the last integration step of a frame, so the brightness estimate can lag particle positions by up to one step. At step zero or when switching to Shell while paused, it samples the current positions directly. Weighting fades in during early expansion to keep the nearly uniform initial state visible. The projection leaves the gravitational forces and particle trajectories unchanged.

## Output and recovery

- Each frame is written to a temporary file and renamed to `frame-000000.png`, `frame-000001.png`, etc. Keep the order when importing as an image sequence. Set the video editor's playback rate to `timeline.fps`.
- `manifest.json` contains the frame count, FPS, backend, job fingerprint, status and SHA-256 checksums. `render.log` records progress, step numbers, render throughput and ETA. The rate after the first frame excludes the initial seek.
- **Ctrl+C** requests a clean stop after the current operation. Exit codes are 0 for success, 130 for cancellation and 1 for an error. An interrupted job can be continued with the original command and `--resume`.
- Resume verifies each selected PNG and recomputes missing or damaged frames. The solver replays from the seed through the last required step. An abrupt shutdown may require re-rendering up to 15 additional images since the last manifest update. Use the same build, GPU and driver for consistency. The cloud blends particles into a floating-point image. Repeated Vulkan renders showed occasional differences of one 8-bit intensity level.
- A different resolution, camera, timeline, simulation or actual graphics backend requires a separate directory or explicit `--overwrite`. Overwrite refuses to leave old numbered images outside the selection. It never cleans a directory recursively.
- `--dry-run` validates the scene and reports the frame count, simulation range and uncompressed image volume without initializing SDL or writing files. Disk permissions, existing output compatibility and GPU memory are checked when running the job.

To encode with an installed FFmpeg, run the following command after the full example completes.

```sh
ffmpeg -framerate 60 -i renders/cosmic-web/frame-%06d.png -c:v libx264 -crf 16 -pix_fmt yuv420p cosmic-web.mp4
```

## Measured output speed

### Adaptive Galaxy previews

The Retribution flight at 1920 × 1080 on Intel Arc 140T with Direct3D 12 used a 128³ mesh, 64³ initial field, 4× local refinement and nine steps of spin-up. These runs include 456 PNGs and all simulation steps through step 735.06. The solver advances even between disjoint preview clips. The timings exclude video encoding and vary with other workloads.

| Particles | Initialization | First PNG | Total | Peak process working set |
|---|---:|---:|---:|---:|
| 32M | 29 s | 66 s | 4 min 38 s | 1.59 GiB |
| 64M | 66 s | 147 s | 8 min 27 s | 2.90 GiB |

The working set includes CPU and driver allocations on this shared-memory system. A follow-up 64M run peaked at 2.91 GiB during setup and settled near 2.13 GiB after releasing the temporary glass. Frame 905 was byte-identical across the two runs. At the same force resolution, 64M reduced grain in filaments and around the rotating core.

The full 64M, 1080p run took 33 min 50 s to write 4,770 PNGs (12.89 GB) with FFmpeg encoding concurrently. The final H.264 and AAC movie occupied 1.10 GB. All 456 preview frames matched the corresponding full-run PNGs byte for byte.

```powershell
$frames = (900..989 + 1589..1590 + 1940..2029 + 2310..2579 + 2661..2662 + 2804..2805) -join ','
foreach ($n in 32000000,64000000) {
    & $cli render --config examples/retribution-32m-720p.json --size 1920x1080 --n $n --preview-frames $frames --out "renders/bench-adaptive-$n"
}
```

### 128M Adaptive with local damping

On the same Arc 140T with Direct3D 12, the 1080p preset advanced through step 894 and saved 747 preview frames in 33 min 45 s. GPU tests ran during setup. In a separate run initialization took 116 seconds. Shared GPU usage for the renderer peaked near 4 GiB.

| Three-second excerpt | Start frame | PNGs/s |
|---|---:|---:|
| Formation | 150 | 2.59 |
| Web | 900 | 3.31 |
| Late strands | 1500 | 3.53 |
| Approach | 1800 | 0.79 |
| Spiral | 2460 | 1.52 |
| Encounter | 3250 | 1.19 |
| Streams | 4010 | 1.14 |
| Finale | 4680 | 1.10 |

These are sustained speeds within each excerpt. They exclude the work of advancing between clips. A fresh full render took 65 min 57 s including setup and excluding video encoding. The 4,770 PNGs occupied 10.60 GB. All 747 preview frames matched the corresponding full-run PNGs byte for byte. The 159-second H.264 and AAC movie occupied 597 MB.

### Classic Cosmic Web orbit

Windows x64, Intel Arc 140T, Direct3D 12, .NET 10 Release. Each run rendered a 20-frame orbit from steps 493 through 512 with 8 million particles, a 256³ gravity mesh, a 128³ initial field and 512 steps to a = 1. Rates cover frames 2–20 and include one solver step per frame, projection, readback, PNG compression, writing and hashing. Total times also include startup and replay to step 493.

| Image size | PNGs/s | Mean PNG size | Total for the 20-frame job |
|---|---:|---:|---:|
| 1920 × 1080 | 5.13 | 1.87 MB | 47.3 s |
| 3840 × 2160 | 1.88 | 5.86 MB | 47.0 s |

```powershell
foreach ($size in '1920x1080','3840x2160') {
    & $cli render --mode web --mesh 256 --field 128 --contrast 0.165 --view volume --exposure 1 --steps-to-one 512 --camera orbit --duration 1 --fps 20 --start-step 493 --end-step 512 --size $size --out "renders/bench-$size"
}
```

These measurements used Classic, which scales its two density filters with the output height through 4K. Adaptive keeps point detail at pixel scale. The cloud scales sprites proportionally. All use a lossless PNG row filter and low compression level for throughput. Frame size depends on how much structure is visible. The 4K sample average would give about 10.6 GB for 1,800 similar frames. Reserve extra space for variations and the encoded video.
