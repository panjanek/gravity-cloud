# Gravity Cloud • prototype design

Start with **C# on .NET 10, one SDL3 window, GPU rendering, and a CPU Barnes–Hut octree**. Aim for 16,384 mutually gravitating bodies with a responsive camera. Keep a direct CPU calculation for checking the physics. Choose the fastest solver for the interactive preset after measuring this Intel machine.

The proposed first version treats the cloud as a collisionless distribution of matter in empty space. The interesting behavior is collective collapse, mixing and ejection. Resolving stellar impacts or tight binaries would call for a different physical model.

## Why this stack

The previous `particle-gravity` app has useful rendering and capture ideas. Its `OpenGlRenderer.cs` selects `solver_rk4.comp`, which loops over a small list of attractors in 2D. For a million particles and 15 attractors that is 15 million contributions per force evaluation. Mutual 3D gravity at the same count needs **999,999,000,000 directed contributions** per direct evaluation. Even counting each pair once leaves roughly 500 billion pairs.

- **Window and input.** Use [ppy.SDL3-CS](https://github.com/ppy/SDL3-CS/blob/master/README_nuget.md) on [.NET 10 LTS](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core). SDL suits a full-window viewport with a small overlay. [WPF runs only on Windows](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/overview/). Choose [Avalonia](https://docs.avaloniaui.net/docs/supported-platforms) if docked inspectors, forms and standard desktop controls become central.
- **Rendering and future compute.** Use [SDL GPU](https://wiki.libsdl.org/SDL3/CategoryGPU) with Vulkan on Windows and Linux, Metal on macOS, and D3D12 as a Windows alternative. Build one HLSL source per shader into the required formats with [SDL_shadercross](https://github.com/libsdl-org/SDL_shadercross). Test one draw, one compute dispatch and a readback on each target before investing in GPU tree code. The old GLSL 4.30 compute path exceeds [macOS OpenGL support](https://wikis.khronos.org/opengl/Programming_OpenGL_on_macOS).
- **Local checks.** This machine has .NET SDK 10.0.303, a Core Ultra 7 265H and an integrated Intel Arc 140T. Its Vulkan driver reports `shaderFloat64 = false`. Use CPU doubles for reference and validate GPU floats against them. Treat GPU and CPU memory bandwidth as shared.

## What the first window should feel like

Open directly on a slowly contracting sphere, with a dark background and a small hideable overlay. Draw soft camera-facing particles in one instanced draw, accumulate brightness additively in a floating-point target, then tone-map it. Keep the dense core readable and the faint halo visible. Offer fixed exposure for comparisons and optional coloring by speed or radial motion.

| Input | Behavior |
|---|---|
| Left drag | Orbit a pivot using a quaternion arcball. |
| Right or middle drag | Pan in the camera plane, scaled to the depth of the pivot. |
| Wheel or trackpad scroll | Move the camera forward or backward toward the cursor at fixed field of view. Slow down near the focus and allow travel inside the cloud. |
| Double-click / Home | Focus a particle or return to the bulk of the cloud. Fit about 95% of the mass so an outlier cannot ruin the view. |
| Space / period / [ and ] | Pause, step once, or change simulated time per second. Keep camera controls active while paused. |
| R / Shift+R / H / P | Replay this seed, try a new seed, toggle diagnostics, or save a capture. |

Show particle count, simulation time, solver, **physics steps/s** and **render FPS** separately. Offer *warm collapse* and *from rest* presets first. A rotating disc and a two-cloud encounter are useful next scenes for depth and angular momentum checks.

## Physics and numerical stability

Use dimensionless units with initial radius `R = 1`, total mass `M = 1`, `G = 1`, particle mass `1/N`, and dynamical time `sqrt(R³/GM) = 1`. Seed a uniform volume by rejecting cube samples outside the sphere. Subtract the initial center of mass and mean velocity once. For warm collapse, draw isotropic velocities and rescale until kinetic energy is a quarter of the magnitude of the gravitational potential energy (`K/|U| = 0.25`). Estimate the initial potential during the tree walk at large N. Set all velocities to zero for the cold preset.

**Close encounters.** Use fixed Plummer softening, initially `ε = 0.02 R`. For displacement `d = x[j] − x[i]`, excluding the target itself, use

```text
a[i] = G Σ m[j] d / (|d|² + ε²)^(3/2)
U    = −G Σ over i<j of m[i] m[j] / sqrt(|d|² + ε²)
```

This smooths gravity below the chosen resolution and removes the singularity. Particles pass through each other. Sprite size has no physical effect. If a later preset needs sticky impacts, define physical radii, find nearby pairs with a spatial index, merge at the center of mass, conserve mass and momentum, and account for dissipated energy and spin.

**Time integration.** Use fixed-step kick–drift–kick leapfrog (velocity Verlet). Cache the initial acceleration. Each step needs one new force evaluation, compared with four for classical RK4. See [Dehnen and Read on leapfrog, softening and gravity solvers](https://arxiv.org/pdf/1105.1082).

```text
vHalf = v + 0.5 h a
xNext = x + h vHalf
aNext = gravity(all xNext)
vNext = vHalf + 0.5 h aNext
```

Finish every drift before evaluating any new forces. On the GPU, [separate dependent passes](https://wiki.libsdl.org/SDL3/SDL_DispatchGPUCompute) and keep the source positions immutable throughout the force pass. If FP32 summation error is significant, compare partial sums per tile and compensated accumulation. Fixed-step leapfrog is symplectic for the direct softened potential. A one-sided tree can break pair symmetry and introduce momentum and energy drift.

Start with `h = 1/512` for warm collapse and `h = 1/2048` for cold collapse. Check these values again at the actual particle count. Warn when the largest distance traveled per step exceeds about a quarter of ε. Check for nonfinite values and save a failing snapshot. Retry with half the step, avoiding silent velocity or acceleration clamps.

**Escape.** Keep open boundaries. A particle can legitimately become unbound. Retain its mass, expand the tree root by powers of two as needed, and cull only for drawing. Use camera-relative coordinates for rendering. Optionally flag distant outward particles with positive specific energy in the center-of-mass frame, using the softened potential of all other masses. This is a candidate escape because the field still evolves. Never wrap, reflect or silently delete them.

## Solver and rendering plan

1. **First visible build.** Run a direct FP64 reference on 1,024–2,048 bodies. Compute each pair once with opposite forces. Keep the simulation independent of SDL. Use one worker to publish immutable completed snapshots through a small buffer pool. The window thread handles input, uploads the latest snapshot and redraws independently. Interpolate adjacent snapshots only for display. Limit catch-up steps and slow playback under load, keeping `h` fixed.
2. **Interactive prototype.** Add a parallel [Barnes–Hut octree](https://www.nature.com/articles/324446a0). Rebuild after each drift. Store nodes and particles in reusable contiguous arrays, compute mass and center of mass bottom-up, and divide independent target walks among CPU workers. Stop at 8 bodies per leaf or a depth limit, including coincident points. Sum leaf particles directly. Accept an internal node only when it excludes the target and `cell side / distance to center of mass < θ`. Start at **θ = 0.5**. Smaller values open more nodes. Typical work is O(N log N), with quadratic worst cases.
3. **GPU comparison.** Once the camera and reference tests work, compare a [tiled all-pairs compute shader](https://developer.nvidia.com/gpugems/gpugems3/part-v-physics-simulation/chapter-31-fast-n-body-simulation-cuda) at 4,096–32,768 bodies. Reuse source tiles in workgroup memory. Try 128 and 256 threads per group. Regular memory access may win at modest N despite quadratic scaling. Store position/mass, velocity and cached acceleration in three 16-byte vectors per particle, about 48 MB per million before extra buffers. Render from GPU storage directly. Read back only diagnostics and captures.
4. **Million-body path.** If larger counts are the priority, keep spatial sorting by Morton code, tree construction, traversal, integration and rendering on the GPU. Group nearby targets to reduce divergent walks. [Bonsai](https://arxiv.org/abs/1204.2280) is a useful design reference. Evaluate particle–mesh or [TreePM](https://arxiv.org/abs/2010.03567) if a fixed spatial resolution is acceptable. For isolated gravity the mesh needs an isolated-boundary solve. A periodic FFT changes the problem.

Uniform bins are useful for collision candidates. Summing only adjacent bins discards long-range attraction. An adaptive tree handles the dense core and diffuse halo together.

After the machine is idle, compare Release builds with the same seeds, time step, display size and accuracy budget. Record median and p95 step time, tree build, force evaluation, transfers, drawing and frame time through collapse. Aim for 60 FPS while navigating and measure whether 60 physics steps/s is sustainable at 16,384 bodies. At that rate one warm dynamical time takes about 8.5 seconds. These are targets.

## What the local experiment showed

Run the [standalone C# check](experiments/Accuracy.cs) from this directory. The optional `--large` adds million-body snapshots and finer time-step comparisons. It uses one CPU thread for the numerical loops and no external packages.

```powershell
dotnet run --file experiments/Accuracy.cs -c Release -- --large
```

The force test used .NET 10, doubles, seed 42, ε = 0.02 and the same softened kernel in both solvers. It evaluated direct sums against **all** sources for 512 targets per scene, reduced to 128 at 1,048,576 bodies. The two-clump case uses equal masses in spheres of radii 0.18 and 0.35 with centers 0.9 apart.

| Scene | θ | Mean tree terms per target | Normalized RMS error | p95 relative error |
|---|---:|---:|---:|---:|
| 32,768 sphere | 0.4 | 1,611 | 0.28% | 0.50% |
| 32,768 sphere | 0.5 | 934 | 0.52% | 1.05% |
| 32,768 sphere | 0.7 | 416 | 1.09% | 2.62% |
| 32,768 two clumps | 0.5 | 1,009 | 0.63% | 1.03% |
| 1,048,576 sphere | 0.5 | 1,791 | 0.51% | 0.91% |
| 1,048,576 two clumps | 0.5 | 1,468 | 0.73% | 0.89% |

A term is one accepted node or one direct particle contribution. The p95 column gives the error at or below which 95% of the sampled targets fell. The million-body sphere still implies roughly **1.88 billion terms per step**, plus tree construction and traversal. At that size the experiment evaluated frozen snapshots only. It gives no GPU speedup or frame-rate measurement.

For 1,024 bodies falling from rest, the script also checked every target at 16 snapshots along a direct trajectory. With θ = 0.5, the highest snapshot p95 was 1.04%, while one particle reached 8.63%. The opening angle sets a tradeoff and gives no per-particle error guarantee.

The separate leapfrog test used direct forces over two dynamical times. Peak relative energy errors were as follows.

| Initial conditions | h = 1/512 | h = 1/1024 | h = 1/2048 |
|---|---:|---:|---:|
| 256 warm | 0.00564% | 0.00140% | 0.00035% |
| 256 from rest | 0.09285% | 0.02317% | 0.00585% |
| 1,024 warm | 0.00182% | — | — |
| 1,024 from rest | — | 0.10443% | 0.02613% |

## How to verify each build

- **Force error.** Freeze identical positions and masses. For each target compute `δa = a_test − a_direct`. Report `sqrt(Σ|δa|² / Σ|a_direct|²)`, median, p95 and worst `|δa|/|a_direct|`. Near cancellation, inspect absolute errors too. Check random targets plus the core and halo separately. Start with a proposed goal of normalized RMS below 1% and p95 below 2% across multiple seeds and stages of collapse. Tighten θ if needed. Repeat with GPU direct versus CPU direct to isolate floating-point error.
- **Integration and model error.** Verify a circular two-body orbit using the softened force, a symmetric pair at rest and coincident particles. Halve `h` at fixed ε and compare equal simulation times. Then vary ε and N separately. The direct sum gives a reference for instantaneous softened acceleration. Trajectories still have integration error. Monitor total momentum, angular momentum, center of mass and energy. Use exact potential energy in small tests and clearly label tree estimates in the live overlay. For long chaotic runs compare half-mass radius, density profile and escape fraction across seeds.
- **Visual checks.** Provide a capture mode that runs the normal renderer at a fixed size, seed, camera and step count. Copy the tone-mapped target to a readback buffer, wait on a fence for captures only, and save PNG plus JSON with parameters, camera, backend and diagnostics. Codex can inspect these files directly, compare runs and exercise the live window for input problems. Replay orbit, pan, dolly, resize and reset while paused. Check for blank frames, a clipped core, exposure changes and focus jumps. Use tolerant image comparisons across GPUs. For shader faults, [SDL recommends RenderDoc on Windows/Linux and Xcode GPU Frame Capture on Metal](https://wiki.libsdl.org/SDL3/CategoryGPU#debugging).

The future application could expose this command for repeatable captures.

```text
GravityCloud --seed 42 --preset warm --n 4096 --solver tree --theta 0.5 --camera orbit-test.json --size 1280x720 --capture-steps 0,256,512,768 --out captures
```
