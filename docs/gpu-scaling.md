# 65,536 particles through collapse

On the Intel Arc 140T laptop, all three presets averaged about **60 FPS and 60 steps/s** at 65,536 particles with Direct3D 12. For Warm and Spin, 98,304 also left time to spare. Warm at 131,072 reached the target on average, with 68 of the 240 measured steps exceeding 16.67 ms.

![Previous and optimized step times](step-times-65k.svg)

## Live comparison with 758a16d

Windows, Core Ultra 7 265H, Intel Arc 140T, .NET 10 Release, 1280 × 800 live viewer with controls, Direct3D 12, 14 CPU workers, seed 42, GPU gravity, 1× playback. Each interval spans 240 steps around the minimum estimated potential energy of that run. Warm reached that point at step 844 in the previous version and 845 in the new one. Spin peaked at step 825 and At rest at 2,292 in both versions.

| 65,536 particles | FPS before → after | Steps/s before → after | Mean step before → after | Speedup | New p95 | New steps over budget |
|---|---:|---:|---:|---:|---:|---:|
| Warm | 60.10 → 60.01 | 51.70 → 60.01 | 19.34 → 8.38 ms | 2.31× | 9.70 ms | 0 |
| Spin | 59.87 → 60.00 | 50.24 → 60.00 | 19.90 → 8.41 ms | 2.37× | 9.78 ms | 0 |
| At rest | 31.03 → 59.98 | 23.57 → 59.98 | 42.42 → 12.52 ms | 3.39× | 15.87 ms | 7 |

Mean and p95 cover physics work from the first kick through snapshot publication, including all GPU transfers and waiting for the compute fence. Speedup is the ratio of mean work times. Steps/s includes pacing. FPS counts successful frame submissions. Rates are averages and can vary with display timing, temperature and background load. Across the complete runs, including startup, the optimized app averaged 59.56–59.90 FPS and 60.00–60.03 steps/s. The longest step in the At rest collapse took 18.22 ms.

| Additional run | Bodies | FPS | Steps/s | Mean | p95 | Steps over budget |
|---|---:|---:|---:|---:|---:|---:|
| Warm, Direct3D 12 | 98,304 | 60.03 | 60.03 | 12.28 ms | 14.16 ms | 0 |
| Spin, Direct3D 12 | 98,304 | 60.01 | 60.01 | 12.50 ms | 14.21 ms | 1 |
| Warm, Direct3D 12 | 131,072 | 60.24 | 59.99 | 16.01 ms | 18.01 ms | 68 |
| Warm, Vulkan | 65,536 | 59.98 | 59.98 | 12.29 ms | 15.72 ms | 4 |
| At rest, Vulkan | 65,536 | 60.10 | 59.85 | 14.88 ms | 17.98 ms | 37 |

## What changed

- The CPU partitions the root once, builds disjoint octants in parallel and joins them in a fixed order. Relative subtree offsets let each worker build independently. Warm tree construction fell from 4.98 ms to 2.15 ms near peak density.
- The tree stores internal nodes only. Gaps between accepted ranges describe direct interactions. This saves node uploads, merges adjacent leaf ranges and allows the shader to evaluate four nearby sources at a time. Self interactions are excluded.
- On Direct3D 12, a wave of GPU threads takes the same path through the tree. An aggregate is accepted only if every active target can accept it under the original opening criterion. The portable shader uses the nearest point in the bounding box of up to 16 adjacent targets as a conservative distance. Both approaches may open more nodes than an individual target requires. Warm traversal including packing and transfers fell from 13.29 ms to 5.32 ms.
- The CPU still rebuilds the tree and performs double-precision leapfrog integration at every step. The shader uses single precision as before. No force evaluations or integration steps are skipped.

## Accuracy at 65,536 particles

All comparisons used ε = 0.02 and the original presets. Warm and Spin used θ = 0.5 and Δt = 1/512 for 1,280 steps. At rest used θ = 0.3 and Δt = 1/2048 for 2,560 steps. Both versions use a leaf limit of eight and depth limit of 32.

To isolate force accuracy, the comparison saved positions and accelerations from the previous Direct3D 12 build. The new walk evaluated the identical positions. For each snapshot, the reference sums all interactions in double precision for 512 target indices sampled with replacement using .NET Random seed 71. Error is `sqrt(sum(|a − reference|²) / sum(|reference|²))`. The two rightmost columns use independent integrations, each with its own energy baseline. Energy uses the estimated tree potential.

| Preset | Force checkpoint | Previous force error | New force error | Previous peak energy drift | New peak energy drift |
|---|---:|---:|---:|---:|---:|
| Warm | 844 | 0.280624% | 0.194516% | 0.232331% | 0.187615% |
| Spin | 825 | 0.219870% | 0.150070% | 0.241675% | 0.185547% |
| At rest | 2,290 | 0.624761% | 0.489950% | 3.255309% | 2.133940% |

All 16 sampled snapshots showed lower force error. Changing which additional cells are opened changes the trajectory. The new and old runs ended with relative RMS position differences of 0.280% for Warm, 0.244% for Spin and 0.704% for At rest. Near the sharp cold contraction the difference reached 2.485% at step 2,290. These are differences between two approximate trajectories. The direct calculation tests instantaneous acceleration only.

The [checkpoint data](accuracy-65k.csv) gives percentages for every comparison. The velocity difference at the start of At rest is blank because both velocity fields are zero. The initial velocities of Warm and Spin are normalized using each tree's own potential estimate, which accounts for the small initial velocity difference.

## Reproduce the live runs

Run the following commands at both revisions using distinct output directories. For the larger runs change `--n`. For Vulkan change the backend. The [README](../README.md#measure-performance-and-accuracy) also describes the independent CPU/GPU check available in the app.

```sh
dotnet run -c Release --project src -- --backend direct3d12 --compute gpu --n 65536 --preset warm --profile-steps 1280 --out captures/warm65
dotnet run -c Release --project src -- --backend direct3d12 --compute gpu --n 65536 --preset rotating --profile-steps 1280 --out captures/spin65
dotnet run -c Release --project src -- --backend direct3d12 --compute gpu --n 65536 --preset cold --profile-steps 2560 --out captures/cold65
```
