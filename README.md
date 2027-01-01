# Gravity Cloud

A desktop 3D gravity simulator with three modes. **Isolated cloud** uses a double-precision CPU integrator and switchable CPU or GPU Barnes–Hut gravity. **Cosmic Web** evolves a periodic, expanding volume on the GPU. **[Galaxy](docs/galaxy.md)** follows one halo and spins its existing particles or adds a rotating disk of massless tracers. SDL3 displays the result and a separate control panel.

[Watch 1 billion particles form the cosmic web on YouTube](https://www.youtube.com/watch?v=YjV9NRDURXg) (4K, 2:39)

![16,384 rotating particles at step 880](docs/rotating.png)

![Cosmic Web at step 512 with 8,000,000 particles in a fixed slice](docs/cosmic-web.png)

## Run

Install the .NET 10 SDK and start from this directory. Use Release for interactive performance.

```sh
dotnet run -c Release --project src
dotnet run -c Release --project src -- --compute gpu --n 65536
dotnet run -c Release --project src -- --compute gpu --fast --n 196608
dotnet run -c Release --project src -- --mode web
dotnet run -c Release --project src -- --mode galaxy
dotnet test GravityCloud.slnx -c Release -m:1
```

The Windows x64 single-file build needs the .NET 10 runtime. Double-click `GravityCloud.exe` or build a fresh copy with the following command.

```sh
dotnet publish src -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o .artifacts/win-x64
```

SDL selects a GPU backend automatically. Use `--backend vulkan`, `--backend direct3d12` or `--backend metal` to select one explicitly. Windows was tested on an Intel Arc 140T with both D3D12 and Vulkan. Linux and macOS remain untested. The repository includes SPIR-V, DXIL and Metal shader sources. To regenerate them after HLSL changes, run `dotnet run -c Release --project tools/Shaders` on Windows, then rebuild the app. Regenerating the Direct3D wave shader requires `dxc.exe` from the Windows SDK. The tool looks in the installed SDKs and PATH, or you can set `DXC_PATH` to the executable.

## Render a video sequence

The [Retribution export guide](tools/retribution/README.md) reproduces the one-billion-particle 4K film, looping vertical Short and both thumbnails from one simulation.

The [offline renderer](docs/rendering.md) writes a numbered sequence of lossless PNGs without opening the viewer. Use **Export** or **E** in the viewer to save the current settings and camera, or try the [Cosmic Web](examples/cosmic-web.json) and [rotating cloud](examples/rotating-cloud.json) examples. The first command checks the 4K plan. The second renders five frames. The last renders all 1,800 frames, reusing verified previews.

```sh
dotnet run -c Release --project cli -- render --config examples/cosmic-web.json --dry-run
dotnet run -c Release --project cli -- render --config examples/cosmic-web.json --preview-frames 0,450,900,1350,1799
dotnet run -c Release --project cli -- render --config examples/cosmic-web.json --resume
```

## Explore

The main view contains only particles. Move the separate [controls window](docs/controls.png) onto a second monitor or hide it with **H**. It requests 94% opacity on desktops that support transparency. Closing the controls hides them. Closing the main view quits the application.

Try **3** to give the cloud a gentle spin or **4** to switch to Cosmic Web. Switching modes starts a new simulation. **F** enters fullscreen and hides the controls. Returning to windowed mode restores their previous visibility. Use `--fullscreen` or `--no-config` to change startup behavior.

| Input | Effect |
|---|---|
| Left drag | Orbit the current pivot |
| Right or middle drag | Pan in the camera plane |
| Wheel | Travel forward or backward toward the cursor |
| Double-click | Focus a cloud particle or center the selected point in the web view |
| Home | Fit the inner 95% of the cloud or reset web orientation, zoom and pivot |
| F | Enter or leave fullscreen |
| Esc | Leave fullscreen, dismiss a menu or hide the controls |
| Space or period | Toggle pause or advance one fixed step |
| `[` and `]` | Halve or double the requested playback rate |
| 1, 2 or 3 | Restart with warm velocities, at rest or with spin |
| 4 | Switch to Cosmic Web |
| 5 | Switch to Galaxy |
| R or Shift+R | Replay this seed or generate a new one |
| C | Cycle speed, radial motion and ice colors in cloud mode |
| Minus or equals | Adjust exposure |
| P | Save a clean PNG and simulation metadata in the capture directory |
| E | Export a render configuration and the current camera to the capture directory |
| Shift+P | Also save the visible controls as a separate PNG |
| H | Show or hide the controls |
| ? or F1 | Show keyboard and mouse shortcuts |
| Tab, Enter, arrows | Select, activate and adjust controls |

### Isolated cloud

The particle dropdown restarts the current preset with the same seed. It offers 1,024 to 262,144 bodies with Barnes–Hut and 128 to 8,192 with direct gravity. Selecting a preset restores its default integration step unless overridden on the command line. **R** keeps the current settings.

Change the opening angle during playback with **Precise** (θ = 0.3), **Balanced** (0.5), **Fast** (0.8) or the slider. Larger angles accept more distant groups as single masses. Warm and Spin share the last selected angle. At rest starts at 0.3 because its denser collapse is more sensitive to errors. The command-line flag `--fast` preserves this distinction. An explicit `--theta` sets the starting angle for all presets. Changing θ can shift the estimated energy, which is still compared with the original baseline.

Select **CPU** or **GPU** in the **Gravity** row to switch the Barnes–Hut force calculation at the next evaluation. The switch preserves positions, velocities, camera, time and the original energy baseline. The selection survives restarts in this session. The default is CPU. The direct solver supports CPU only. If GPU compute initialization or dispatch fails, interactive playback reports the fallback and continues on the CPU. Automated runs fail on a GPU error so timings cannot silently include CPU work.

**Playback speed** controls the requested number of steps per second from ⅛× to 16×. At 1× the target is 60. The panel shows achieved steps/s alongside the goal. **Integration step** changes how much simulated time each future step advances, from 1/8192 to 1/64. For repeatable comparisons leave this fixed and use playback speed to slow down or speed up. Captures store the current step size without a history of slider adjustments.

Color, apparent particle size and exposure affect only rendering. The camera remains live while paused. Interpolation smooths the live display between physics updates.

### Galaxy

Press **5** and let the web form, or choose **Jump to spin** to seek ahead and pause. **Halo & camera** selects the target, local gravity resolution and tracking. **Rotation** adjusts the radius, axis, spin and time to reach full rotation.

**Halo** assigns rotation to the existing clump once and then lets it evolve under gravity. **Tracers** adds a luminous, massless disk and leaves the original velocities alone. See [how Galaxy works](docs/galaxy.md) and the [88-second movie configuration](examples/galaxy.json).

![Tidal arms in the seed 42 encounter](docs/galaxy.png)

### Cosmic Web

Choose 262,144, 1,000,000, 2,097,152, 4,096,000 or **8,000,000 particles** (default). Glass also supports **16M, 32M, 64M, 128M, 256M, 512M and 1B** in both Web and Galaxy. Choose a new seed with the shuffle button. Changing seed, count, initial field, contrast, layout, mesh or integration resolution restarts the simulation.

At 512M, the GPU particle buffers use 15.26 GiB. At **1,000,000,000** they use 22.35 GiB. Allow additional memory for the mesh, output, driver and CPU staging. Integrated GPUs share system RAM. Above 8M, the app sorts at most 16M points at once and regenerates the glass on rewind. At 1B, expect minutes for initialization and seconds per step. See [4K preview commands and memory requirements](docs/rendering.md#preview-retribution-at-1b).

Open **Style** to adjust the [palette and filters](docs/rendering.md#web-and-galaxy-appearance) while running or paused. **C** cycles palettes. **Movie defaults** selects Adaptive with 60% sharpness, 20% diffuse glow, 80% highlight compression and frame blending off. Classic is the live default. **E** exports the chosen look for offline rendering.

In Galaxy, open **Cooling** to damp random motion near the halo or change the light from dense knots. Cooling starts disabled. The [64M](examples/retribution-64m-local-1080p.json) and [128M](examples/retribution-128m-local-1080p.json) Retribution presets use strong local damping from 1:35 with density suppression off. The 128M preset brightens the strands during formation. See [rendering instructions](docs/rendering.md#render-the-128m-retribution-movie) for the full 159-second flight, or use the [32M example](examples/retribution-32m-720p.json) for the earlier look.

- **Glass** is the default starting layout. The GPU relaxes a random sample once per particle count per session. **Lattice** restores the original regular layout for comparison. Both receive the same seeded displacement field.
- **Initial field** sets the resolution of the starting density fluctuations. The default **64³** favors broad filaments. Try 128³ for more branches or 256³ for many small knots. The seed keeps the phases of shared waves aligned. Increasing **Initial contrast** (default 0.060) makes structures form sooner.
- **Gravity mesh** sets the resolution of the forces throughout the run. The default **128³** keeps the strands smooth. Choose 256³ to resolve smaller knots.
- **Steps to a = 1** sets the integration resolution. Choose 256, 512 (default), 1024 or 2048 equal steps in ln(a) from a = 0.025 to 1. More steps give finer time resolution and take longer at the same playback speed.
- **At a = 1** defaults to **Continue**. Choose **Pause** to stop at the gold marker. Press **Space** to continue beyond it. The clock reports the scale factor a and redshift z = 1/a − 1.
- Drag **Expansion** and release to seek and pause. The timeline extends automatically. Earlier steps are reconstructed from the initial state and can take several seconds. **R** rewinds without moving the camera.
- **Fixed** is the default view. It holds a slice in space at 50% center and 14% thickness to separate the filaments. It becomes a narrow strip at 90°. **Follow** turns the slice with the camera and samples new material. Changing view leaves the simulation running.
- **Volume** samples periodic copies in a sphere with the same radius along all three axes. Adjust **Volume radius** (default 80% of one box width) to control how much structure overlaps. **Exposure** changes brightness and defaults to 1.15× for Cosmic Web and 1× for the isolated cloud. Blue traces diffuse material and gold highlights dense knots.
- Left drag rotates about the pivot. Right or middle drag pans. The wheel zooms around the pointer. **Home** restores the starting orientation and center. The camera works while paused and throughout expansion.
- Playback ranges from ⅛× to 4×. At 1× the solver takes at most one step per frame to avoid prolonged stutter after missed refreshes. The actual rate depends on display refresh, GPU and viewport size.

#### Shell controls

Select **Cosmic Web → Shell** for an orbit. Both sides of a spherical layer around the camera pivot stay visible through a 90° turn. A dim background gives context. Panning moves the pivot through the simulated box.

You can adjust all three sliders while paused or running. They change only the projection. **E** exports the current settings for the [offline renderer](docs/rendering.md#shell).

| Slider | Default | Effect |
|---|---:|---|
| Shell radius | 83.6% | Distance from the pivot to the brightest layer, in box widths. Zoom in if a small shell leaves the corners dark. |
| Shell thickness | 8.33% | Width of the layer at half its peak brightness, in box widths. A thinner layer separates overlapping strands. |
| Filament emphasis | 100% | Favors strands over diffuse material and dense knots. Set it to zero to see the same layer without density weighting. |

![Shell view with 8 million particles at a = 1](docs/shell.png)

This is an illustrative matter-only universe. The bright knots are concentrations of collisionless matter. Gas, star formation and dark energy are outside the model. See [physics, performance measurements and reproduction steps](docs/cosmic-web.md).

## Reproduce a view

```sh
dotnet run -c Release --project src -- --seed 42 --n 16384 --size 1280x800 --hud --capture-steps 0,512,768 --out captures/warm
dotnet run -c Release --project src -- --n 4096 --camera orbit-test.json --capture-steps 0,64,128,192,256 --out captures/orbit
dotnet run -c Release --project src -- --preset cold --n 4096 --camera fit-cold.json --capture-steps 2048,2304 --out captures/cold
dotnet run -c Release --project src -- --preset rotating --seed 42 --n 16384 --particle-size 1 --capture-steps 880 --out captures/spin
dotnet run -c Release --project src -- --mode web --n 8000000 --seed 42 --mesh 256 --field 128 --contrast 0.165 --slice-mode volume --radius 0.8 --capture-steps 0,256,512,704 --out captures/web
dotnet run -c Release --project src -- --mode web --slice-mode shell --shell-radius 0.836 --shell-thickness 0.08332 --filament-emphasis 1
dotnet run -c Release --project src -- --mode web --n 2097152 --layout lattice --resolution 1024 --pause-at-one
dotnet run -c Release --project src -- --mode web --n 4096000 --mesh 128 --field 64 --contrast 0.115 --slice-mode fixed --depth 0.2 --pause-at-one
dotnet run -c Release --project src -- --mode web --n 8000000 --mesh 256 --field 256 --slice-mode follow --capture-steps 512 --out captures/fine
```

Capture runs render off-screen through the same GPU pipelines, then exit. A graphics device and SDL video driver are required. The optional `--hud` adds labels. Files use the names `step-000000.png` and `step-000000.json`, with the requested step number. Reusing an output directory replaces matching files. The JSON includes the model, camera, backend, dimensions and exposure. Cloud captures include color, momentum and energy diagnostics. Web captures include layout, integration resolution, contrast, initial field size, mesh size, view, radius, depth, scale factor, ln(a) and redshift. For extremely late times, `scaleFactor` becomes null when a exceeds the floating-point range.

[The example camera file](orbit-test.json) uses viewport fractions measured from the top left. Actions run in step order, including between captured steps. Orbit and pan use drag deltas. Dolly takes an amount in wheel ticks. Focus picks the nearest projected particle within a small radius. Home fits the cloud. Use numerical tolerances for image regression. Two D3D12 replays with 2 and 14 workers produced identical simulation diagnostics and a maximum difference of one intensity level per 8-bit channel.

## Isolated cloud physics and performance

| Preset | Initial motion | Default step | Default opening angle |
|---|---|---:|---:|
| Warm | Random and isotropic, kinetic energy 25% of the magnitude of the initial potential energy | 1/512 | 0.5 |
| Cold | Released from rest | 1/2048 | 0.3 |
| Spin (`rotating`) | Warm velocities plus a small rotation around a tilted axis, rescaled to the same kinetic energy as Warm | 1/512 | 0.5 |

The initial sphere has unit radius, total mass and gravitational constant. Fixed Plummer softening defaults to 0.02. Particles pass through each other. Escaping bodies stay in the simulation. The tree expands as needed. Home is especially useful near the cold collapse at time 1.125.

The default parallel Barnes–Hut solver rebuilds a flat octree each step. The small-system direct solver sums each pair once. Both use kick–drift–kick leapfrog. The tree's potential energy is an estimate. At step 2304 in a 4,096-body cold run with seed 42, decreasing θ from 0.5 to 0.3 reduced estimated relative energy change from 2.71% to 0.45%. The smaller angle costs more CPU time. A large-drift warning means at least one particle crossed over a quarter of the softening length in one step. Try halving `--dt` and checking convergence. Nonfinite states stop the run and write a diagnostic snapshot.

```sh
dotnet run -c Release --project src -- --solver direct --n 1024 --paused
dotnet run -c Release --project src -- --benchmark 100 --workers 8 --theta 0.5
dotnet run -c Release --project src -- --help
```

GPU gravity uses the same double-precision CPU tree and leapfrog integration. At 8,192 or more bodies the tree builder can partition the eight root octants across CPU workers. It stores only internal nodes and evaluates leaves from contiguous ranges of particles.

A single-precision compute shader groups nearby targets. The Direct3D 12 wave shader opens a node if any active target needs it opened. The portable shader uses the nearest point of a box enclosing up to 16 targets. Both rules can open additional cells, so CPU and GPU trajectories can diverge even with identical θ. A separate logical device on the same SDL backend keeps compute submissions independent of vsynced drawing. Profiles and accuracy reports identify the active traversal as `wave` or `bounds`.

## Measure cloud performance and accuracy

```sh
dotnet run -c Release --project src -- --compute gpu --n 65536 --benchmark 100
dotnet run -c Release --project src -- --compute gpu --n 65536 --profile-steps 1280 --out captures/gpu
dotnet run -c Release --project src -- --compute cpu --n 65536 --profile-steps 1280 --out captures/cpu
dotnet run -c Release --project src -- --n 65536 --compare-steps 0,512,768,844,1024,1280 --out captures/check
dotnet test tests -c Release --filter FullyQualifiedName~GpuGravityTests
```

- `--benchmark` measures simulation steps without rendering after five warm-up steps.
- `--profile-steps` opens the live viewer, runs at 1× and exits. Leave the window visible. The resulting `profile.json` contains frame submission timestamps, per-step timings, estimated energy drift and a summary for the full run and the 240 steps around the minimum potential energy. Shorter profiles use all available steps.
- `--compare-steps` evolves two simulations independently from the same seed. At each checkpoint it also evaluates the CPU tree and sampled direct forces on GPU-run positions. `comparison.json` reports relative RMS errors as fractions. Multiply by 100 for percentages. Each run replaces its report in the chosen output directory.
- The explicit hardware test exercises device switches and buffer resizing. Set `GRAVITY_TEST_BACKEND` to select a different graphics API.

See the [65,536-body performance and accuracy comparison](docs/gpu-scaling.md), [first GPU implementation](docs/gpu-results.md), [original design](DESIGN.md), [native traversal comparison](docs/native-comparison.md) and [initial shader experiment](docs/gpu-walk.md).

## License

Gravity Cloud's code and documentation are available under the [MIT License](LICENSE). Third-party dependencies retain their own licenses.

The bundled soundtrack, *Retribution* by Mehul Choudhary, is licensed separately under [CC BY 3.0](https://creativecommons.org/licenses/by/3.0/). If you publish a video using the track, include the [music credits and details of any edits](tools/retribution/README.md#music).
