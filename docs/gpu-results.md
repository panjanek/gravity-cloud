# GPU Barnes–Hut in the live viewer

**32,768 bodies sustained 60 rendered frames and 60 physics steps per second through the Warm and Spin collapses.** At rest fell short of the physics target. All tests used the preset defaults, including the tighter opening angle for At rest.

![Step times for Warm and At rest](gpu-timings.svg)

## Live timing

Windows, Intel Core Ultra 7 265H, Intel Arc 140T, .NET 10 Release, 1280 × 800, controls visible, seed 42, 1× playback. The CPU reference used 14 workers. Warm and Spin ran 1,280 steps at θ = 0.5 and Δt = 1/512. At rest ran 2,560 steps at θ = 0.3 and Δt = 1/2048. Softening was 0.02 throughout.

The table covers the 240 steps centered on minimum estimated potential energy, at step 850 for Warm, 828 for Spin and 2,298 for At rest. Each physics time includes integration, tree construction, traversal, transfers, diagnostics and the render snapshot. Times exclude idle waits between steps. Rates include those waits. FPS counts successful frame submissions to the live swapchain. The display's scanout was not measured.

| Preset | Gravity | Graphics API | FPS | Steps/s | Mean step | p95 step | Steps over 16.67 ms |
|---|---|---|---:|---:|---:|---:|---:|
| Warm | CPU | Direct3D 12 | 59.94 | 36.89 | 27.11 ms | 34.66 ms | 240 |
| Warm | GPU | Direct3D 12 | 60.01 | 60.01 | 9.11 ms | 10.75 ms | 0 |
| Warm | GPU | Vulkan | 60.01 | 60.01 | 8.57 ms | 10.06 ms | 0 |
| Spin | GPU | Direct3D 12 | 60.01 | 60.01 | 10.00 ms | 11.57 ms | 0 |
| At rest | GPU | Direct3D 12 | 59.40 | 54.62 | 17.85 ms | 22.06 ms | 158 |
| At rest | GPU | Vulkan | 59.69 | 58.48 | 15.74 ms | 19.96 ms | 90 |

During Warm collapse the GPU cut mean step time by a factor of 2.97 on Direct3D 12. The CPU spent 2.34 ms building the tree and the GPU path used 6.31 ms including data transfers and CPU packing. The remaining 0.47 ms covered integration and other work. Over the entire packaged Warm run, including startup, the GPU averaged 59.51 FPS and 60.02 steps/s, with one physics step over budget. Spin averaged 59.79 FPS and 60.02 steps/s. Averages near 60 can include frame jitter.

The first implementation queued compute and presentation on the same SDL GPU device. The physics worker waited behind vsynced presentation and managed only 21.99 steps/s in the Direct3D 12 collapse interval. Limiting frames in flight to one gave 21.92 steps/s. Creating a second logical GPU device for the compute worker removed that queue dependency. Both devices use the same backend. The physics worker waits only for its own compute and readback fence.

## Accuracy

The Direct3D 12 comparison runs CPU and GPU trajectories separately. At each checkpoint it also rebuilds the CPU tree at the GPU-run positions. This separates instantaneous force differences from trajectory divergence. Relative RMS is `sqrt(sum(|actual − reference|²) / sum(|reference|²))`. We use all 32,768 particles for the CPU/GPU comparison and a reproducible sample of 512 target indices for double-precision direct summation with the same softening. Energy drift uses each tree's estimated potential.

| Warm checkpoint | GPU vs CPU acceleration | CPU vs direct | GPU vs direct | GPU vs CPU positions |
|---|---:|---:|---:|---:|
| 0 | 0.000111% | 0.510526% | 0.510528% | 0% |
| 512 | 0.000077% | 0.152681% | 0.152679% | 0.000003% |
| 850 | 0.000094% | 0.253283% | 0.253283% | 0.000014% |
| 1,280 | 0.000096% | 0.162297% | 0.162295% | 0.000057% |

Across ten Warm checkpoints, the largest relative RMS acceleration difference was 0.000160%. The peak absolute estimated energy drift was 0.219073% on CPU and 0.219071% on GPU. At t = 2.5 the relative RMS velocity difference was 0.000069%. Total linear momentum magnitudes were 0.00002641 on each path. The sampled tree approximation error was much larger than the difference introduced by single-precision traversal.

For At rest, the nine checkpoints through step 2,560 showed a maximum relative RMS acceleration difference of 0.000186%. At peak contraction (step 2,298) the CPU and GPU tree forces differed by 0.000122%. Their respective sampled errors against direct gravity were 0.557653% and 0.557649%. Estimated energy drift peaked at 2.53999% on CPU and 2.54003% on GPU, then fell to 0.32531% and 0.32538% by the end. The close match on both devices suggests that single-precision traversal contributes little to the drift. A smaller timestep and a separate opening-angle sweep would help distinguish integration error from tree approximation error.

## Reproduce

See the [run commands](../README.md#measure-performance-and-accuracy). For Spin add `--preset rotating`. For At rest use `--preset cold --profile-steps 2560` or `--preset cold --compare-steps 0,1024,2048,2179,2250,2298,2350,2418,2560`. Use a separate output directory per run. Timings vary with system load, display and power settings. Metal shaders were generated but macOS and Linux were not tested.

[Controls during the run](controls.png) · [Warm collapse near the peak](gpu-collapse.png)
