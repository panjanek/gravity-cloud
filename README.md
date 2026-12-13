# Gravity Cloud

A desktop 3D simulation of an isolated cloud of mutually gravitating particles. The CPU integrates equal masses in double precision. SDL3 renders the particles on the GPU. Blue particles move slowly and gold particles move quickly in the default view.

![16,384 rotating particles at step 880](docs/rotating.png)

## Run

Install the .NET 10 SDK and start from this directory. Use Release for interactive performance.

```sh
dotnet run -c Release --project src
dotnet run -c Release --project src -- --compute gpu --n 65536
dotnet test GravityCloud.slnx -c Release -m:1
```

The Windows x64 single-file build needs the .NET 10 runtime. Double-click `GravityCloud.exe` or build a fresh copy with the following command.

```sh
dotnet publish src -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o .artifacts/win-x64
```

SDL selects a GPU backend automatically. Use `--backend vulkan`, `--backend direct3d12` or `--backend metal` to select one explicitly. Windows was tested on an Intel Arc 140T with both D3D12 and Vulkan. Linux and macOS remain untested. The repository includes SPIR-V, DXIL and Metal shader sources. To regenerate them after HLSL changes, run `dotnet run -c Release --project tools/Shaders` on Windows, then rebuild the app. Regenerating the Direct3D wave shader requires `dxc.exe` from the Windows SDK. The tool looks in the installed SDKs and PATH, or you can set `DXC_PATH` to the executable.

## Explore

The main view contains only particles. Move the separate [controls window](docs/controls.png) onto a second monitor or hide it with **H**. It requests 94% opacity on desktops that support transparency. Closing the controls hides them. Closing the main view quits the application.

Try **3** to give the cloud a gentle spin, then **F** for fullscreen. Entering fullscreen hides the controls. Returning to windowed mode restores their previous visibility. Use `--fullscreen` or `--no-config` to change startup behavior.

| Input | Effect |
|---|---|
| Left drag | Orbit the current pivot |
| Right or middle drag | Pan in the camera plane |
| Wheel | Travel forward or backward toward the cursor |
| Double-click a particle | Center the orbit on its current position |
| Home | Fit the inner 95% of the cloud and reset orientation |
| F | Enter or leave fullscreen |
| Esc | Leave fullscreen, dismiss a menu or hide the controls |
| Space or period | Toggle pause or advance one fixed step |
| `[` and `]` | Halve or double the requested playback rate |
| 1, 2 or 3 | Restart with warm velocities, at rest or with spin |
| R or Shift+R | Replay this seed or generate a new one |
| C | Cycle speed, radial motion and ice colors |
| Minus or equals | Adjust exposure |
| P | Save a clean cloud PNG and simulation JSON in the capture directory |
| Shift+P | Also save the visible controls as a separate PNG |
| H | Show or hide the controls |
| ? or F1 | Show keyboard and mouse shortcuts |
| Tab, Enter, arrows | Select, activate and adjust controls |

The particle dropdown restarts the current preset with the same seed. It offers 1,024 to 131,072 bodies with Barnes–Hut and 128 to 8,192 with direct gravity. Selecting a preset restores its default integration step and opening angle unless overridden on the command line. **R** keeps the current settings.

Select **CPU** or **GPU** in the **Gravity** row to switch the Barnes–Hut force calculation at the next evaluation. The switch preserves positions, velocities, camera, time and the original energy baseline. The selection survives restarts in this session. The default is CPU. The direct solver supports CPU only. If GPU compute initialization or dispatch fails, interactive playback reports the fallback and continues on the CPU. Automated runs fail on a GPU error so timings cannot silently include CPU work.

**Playback speed** controls the requested number of steps per second from ⅛× to 16×. At 1× the target is 60. Compare STEPS/S with FPS to see whether physics keeps up. **Integration step** changes how much simulated time each future step advances, from 1/8192 to 1/64. For repeatable comparisons leave this fixed and use playback speed to slow down or speed up. Captures store the current step size without a history of slider adjustments.

Color, apparent particle size and exposure affect only rendering. The camera remains live while paused. Interpolation smooths the live display between physics updates.

## Reproduce a view

```sh
dotnet run -c Release --project src -- --seed 42 --n 16384 --size 1280x800 --hud --capture-steps 0,512,768 --out captures/warm
dotnet run -c Release --project src -- --n 4096 --camera orbit-test.json --capture-steps 0,64,128,192,256 --out captures/orbit
dotnet run -c Release --project src -- --preset cold --n 4096 --camera fit-cold.json --capture-steps 2048,2304 --out captures/cold
dotnet run -c Release --project src -- --preset rotating --seed 42 --n 16384 --particle-size 1 --capture-steps 880 --out captures/spin
```

Capture runs render off-screen through the same GPU pipelines, then exit. A graphics device and SDL video driver are required. The optional `--hud` adds labels. Files use the names `step-000000.png` and `step-000000.json`, with the requested step number. Reusing an output directory replaces matching files. The JSON includes the model, camera, backend, dimensions, exposure, color index (0 ice, 1 speed, 2 radial), momentum and energy diagnostics.

[The example camera file](orbit-test.json) uses viewport fractions measured from the top left. Actions run in step order, including between captured steps. Orbit and pan use drag deltas. Dolly takes an amount in wheel ticks. Focus picks the nearest projected particle within a small radius. Home fits the cloud. Use numerical tolerances for image regression. Two D3D12 replays with 2 and 14 workers produced identical simulation diagnostics and a maximum difference of one intensity level per 8-bit channel.

## Physics and performance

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

## Measure performance and accuracy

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
