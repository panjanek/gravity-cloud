# Can we double the particle count?

**Target 32,768 bodies at 60 physics steps/s and 60 rendered frames/s.** This note describes the original standalone experiment before integration. See the [live application results](gpu-results.md) for measurements with rendering, integration and controls active. At 1× each physics step has 16.67 ms. The experiment moves the Barnes–Hut force calculation to the Intel GPU while retaining the CPU tree builder.

## Measurements

Times in milliseconds on a Core Ultra 7 265H with Intel Arc 140T graphics, 14 CPU workers and .NET 10 Release. The collapsed cloud is the more demanding of the two snapshots.

| Warm cloud | Particles | CPU build + walk | GPU walk incl. transfers | Estimated CPU build + GPU walk | Estimate p95 | RMS error vs direct | p95 error vs direct |
|---|---:|---:|---:|---:|---:|---:|---:|
| Initial | 16,384 | 18.65 | 3.81 | 6.08 | 11.69 | 0.486% | 1.098% |
| Initial | 32,768 | 20.25 | 5.25 | 7.77 | 11.17 | 0.511% | 1.045% |
| Initial | 65,536 | 38.47 | 8.97 | 13.11 | 16.39 | 0.516% | 1.060% |
| Initial | 131,072 | 91.57 | 19.41 | 28.46 | 33.58 | 0.510% | 1.033% |
| Step 768 | 32,768 | 29.87 | 7.43 | **9.68** | **12.14** | 0.198% | 0.323% |
| Step 768 | 65,536 | 70.33 | 15.80 | **20.72** | **24.52** | 0.207% | 0.331% |

The warm start uses seed 42, θ = 0.5 and Plummer softening ε = 0.02. The CPU advances the denser snapshot with leapfrog at Δt = 1/512 to t = 1.5. Each case repeats a frozen snapshot for five warm-ups and 30 timed trials. Timing columns give medians unless marked p95. System load and power limits can affect the measurements.

In each trial the CPU rebuilds the flat octree and evaluates it in double precision. The GPU then reuses that tree. Its timer includes packing sorted positions and nodes into single precision, upload, compute dispatch, waiting on a fence, readback and scattering results to their original particle order. Each group has 128 threads. Each thread computes acceleration and potential for one particle, skipping entire subtrees by index and opening every node containing that particle.

The hybrid estimate adds the measured CPU build and GPU times **within each trial** before taking percentiles. It excludes integration, diagnostics, graphics, and competition for GPU time from the live renderer. A complete simulation running at the target rate still needs verification.

## Accuracy

For each snapshot, the reference sums all interactions in double precision for 512 randomly sampled target indices with the same softening. Relative RMS is `sqrt(sum(|a_gpu − a_ref|²) / sum(|a_ref|²))`. The p95 error is the 95th percentile of the per-target relative vector error. Against CPU Barnes–Hut on all targets, GPU relative RMS stayed at or below 0.000155%. The larger error against direct gravity comes primarily from the tree approximation. These tests cover instantaneous acceleration. They do not measure energy or momentum drift across a GPU-driven orbit.

## Next iteration

1. Add an opt-in GPU walk behind the existing solver interface. Keep CPU tree construction and double-precision leapfrog, with a CPU fallback. Reuse buffers and coordinate compute and drawing on the SDL GPU device.
2. Exercise Warm and Spin through collapse with graphics enabled on Direct3D 12 and Vulkan. Compare 16,384 CPU bodies with 32,768 hybrid bodies at 1×. Track frame rate, actual steps/s and p95 full-step time against 16.67 ms. Test At rest separately because it uses a tighter opening angle.
3. Keep the CPU and sampled direct checks. Compare energy, center of mass, linear and angular momentum over long runs at the same simulated times. Repeat with half the integration step to distinguish integration error from force error.
4. Profile the 65,536-body collapse before pursuing larger counts. Test shared traversal for nearby targets or keeping more state on the GPU if transfers dominate. At this density the median force calculation alone already exceeds the budget.

For the controls, show achieved and requested steps/s together when playback falls behind. Put spin strength and axis tilt beside the Spin preset. Group θ and ε under Advanced with a restart button so changing the force model starts a fresh energy baseline.

## Reproduce

Extract `gpu-tree-probe.zip` and run the following command in its directory on Windows with .NET 10 and Direct3D 12. Each argument is a particle count with an optional slash and number of CPU steps before sampling. The archive includes the HLSL shader, the matching CPU physics source, the benchmark and its original output in `measurements.txt`.

```powershell
dotnet run -c Release -- 16384 32768 65536 131072 32768/768 65536/768
```
