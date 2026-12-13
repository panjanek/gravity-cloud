# Should the force solver move to C++?

**Keep the C# solver for now.** The range-based C++ approach works here. The measured gain on this laptop was small for the same traversal algorithm.

## What carries over from polynomial-fractal

In `src/PolyFract/Maths/Solver.cs`, C# distributes work across thread contexts. `Polynomials.cs` probes for the DLL and calls `FindRootsForPolys` over a whole range using preallocated buffers, with a managed fallback. `src/PolyFractFastSolver/dllmain.cpp` exports a C interface. The Release x64 configuration enables fast floating-point optimizations.

An analogous boundary in [Gravity.cs](../src/Physics/Gravity.cs) is the traversal of a range of sorted targets. The tree and source positions are read-only for a full pass. Each worker writes to distinct output indices. Leave scheduling to one layer, pin contiguous arrays for the call, and avoid sending individual particles across the interop boundary.

## Local comparison

I tested a separate x64 MSVC implementation of the traversal in a scratch build. It reused the C# tree builder, arrays and parallel scheduling. The native implementation received ranges of 64 targets through P/Invoke. Both variants used double precision, the same opening test, softened acceleration and potential accumulation, and the same frozen warm sphere with seed 42. Each pair of measurements alternated execution order. Six initial pairs were discarded. Data below are median **tree construction plus traversal** times on the Core Ultra 7 265H. They exclude integration and rendering.

| Particles | Worker limit | Measured pairs | .NET 10 Release | C++ /O2 /arch:AVX2 /fp:precise |
|---:|---:|---:|---:|---:|
| 16,384 | 14 | 80 | 10.61 ms | 10.44 ms |
| 16,384 | 1 | 16 | 65.18 ms | 64.71 ms |
| 65,536 | 14 | 26 | 37.40 ms | 35.57 ms |

The precise build matched the managed accelerations and potential exactly on these snapshots. In a separate run with `/fp:fast`, the native version took 11.72 ms against 10.44 ms managed at 16,384 bodies and 40.17 ms against 37.71 ms at 65,536. Maximum absolute acceleration difference was below 6 × 10⁻¹⁶ in those comparisons. CPU load, clock rates and cloud shape can change these results. The small differences need repeated measurements before relying on them.

## Where to invest next

Profile clustered snapshots as well as the starting sphere. Try grouping nearby targets and vectorizing the direct leaf interactions. Compare managed intrinsics with a native SIMD version using the same numerical tolerances. A future native library should expose a small versioned C interface, keep a managed fallback and ship builds for each target OS and architecture. For much larger particle counts, measure a GPU-resident hierarchy separately. The current GPU work is drawing and compositing.
