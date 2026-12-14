# From glass to a rotating galaxy

Galaxy is a [Cosmic Web](cosmic-web.md) run with one tracked halo, an optional finer gravity calculation around it, and a disk of massless particles. The disk represents a luminous component whose initial shape and angular momentum we supply. There is no gas cooling, star formation or self-gravity of the disk. The experiment asks how a rotating disk responds to the evolving matter around it.

![Spiral arms at 69 seconds in the movie](galaxy.png)

## Try it in the viewer

```sh
dotnet run -c Release --project src -- --mode galaxy
```

Press **5** for Galaxy or **4** for Cosmic Web. Switching modes starts a new run. Galaxy uses Shell by default and inherits the web seed, particle count, layout, mesh, contrast and integration resolution when switching from Cosmic Web.

- **Jump to disk** simulates ahead and pauses shortly after birth. It can take a minute or more at eight million particles. The expansion slider shows the seek target and marks disk birth in gold. Scrubbing back replays from the seed.
- In **Halo & camera**, choose one of four density peaks, a birth step and standard or finer gravity. **Track halo** centers the target and zooms in. Drag to orbit, pan with the right mouse button and zoom with the wheel. **Home** resets your manual adjustments. **Free** removes the automatic framing.
- In **Rotating disk**, change the outer radius, thickness, tilt, azimuth and rotation speed. Negative rotation reverses the initial spin. Editing an existing disk rewinds the simulation. Click **Jump to disk** again to compare.
- Adjust **Web light** and **Disk light** during playback or while paused. Turn disk light down to zero to inspect the surrounding matter. Press **E** to export the scene and camera for the [CLI](rendering.md).

For the same encounter and disk as the movie, launch with the settings below. The movie also animates camera orientation, zoom, exposure and playback speed.

```sh
dotnet run -c Release --project src -- --mode galaxy --seed 42 --anchor 0.111,0.726,0.975 --tracers 393216 --disk-light 2.35 --web-light 0.12
```

## What happens in the movie

The [movie configuration](../examples/galaxy.json) runs one simulation from step 0 through step 782. The camera moves through periodic copies of the same volume. The time keys slow the simulation during the encounter. Times below are rounded.

| Elapsed | Step | Event |
|---|---:|---|
| 0 s | 0 | Eight million particles start from the displaced glass at scale factor 0.025. |
| 29 s | 501 | The web has formed. Filaments feed dense knots. |
| 45 s | 610 | The tracker selects a density peak near the supplied anchor. The camera begins to follow it and local refinement ramps up. |
| 63 s | 706 | The program adds 393,216 tracers in a smooth rotating disk around the moving core. |
| 66 s | 716 | The disk reaches its requested brightness. The original web remains visible. |
| 69–80 s | 724–754 | Arms wind up and stretch in the changing field. The camera angles stay fixed from 64 to 75 seconds so the disk's own motion is easy to see. |
| 88 s | 782 | The shot ends as a nearby clump crosses the field. |

**Halo selection.** The CPU ranks occupied cells by the mass in a periodic 3×3×3 neighborhood on a 128³ grid of sampled particles. It suppresses nearby candidates to give distinct choices. An optional anchor biases that search toward a region of the box. Subsequent tracking predicts the core position and recenters it using shrinking spheres. Coordinates can pass outside [0,1] to keep motion continuous across box faces. The anchor chooses a starting region only. It never sets an orbit.

**Visibility during the zoom.** The automatic approach keeps the wide shell at its original center and radius. This prevents its far side from sweeping over unrelated strands. As the camera closes in, the renderer gradually transfers the light to a soft sphere around the tracked halo. The sphere's weight decreases with distance from the core and stays the same as the camera orbits. Both views share one projection and the renderer combines their contributions before tone mapping. The original web continues evolving at every depth.

**Local forces.** The parent mesh continues to evolve the entire web. The GPU solves the same tapered neighborhood on 32³ and 128³ grids and adds the difference between their forces to the parent force. This reduces double counting and provides four times the spatial resolution near the core. The correction grows over 52 steps at the default integration resolution. From selection onward the solver takes six smaller ticks per step with refinement, or three without it, at that resolution. Refinement and smaller time steps can change the web's subsequent trajectory. Comparing two spins with the same refinement isolates the disk's response.

**Disk birth.** The full particle state supplies a refined center, a bulk velocity and an enclosed mass profile. Tracers start in a truncated exponential disk with Gaussian thickness, tangential velocities estimated from the enclosed mass, and a small random velocity dispersion. A ten-step fade at default resolution brings up their separate light channel. Tracers feel the same gravity as the matter particles and never deposit mass. The initial disk is an assumption. Its arms develop through orbital motion in the simulated field. They are transient and vary with the halo, orientation and time of insertion.

## CLI and JSON controls

Set `simulation.mode` to `"galaxy"` and place the fields below in `simulation.galaxy`. The usual web initialization controls apply. Use Shell or Volume. The default resolution is 512 steps to scale factor one. The default birth and the interval between selection and birth scale with that resolution. An explicit birth step is absolute.

| JSON field | CLI | Default | Meaning |
|---|---|---|---|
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
| `webLight` | `--web-light` | 0.035 | Web brightness multiplier after disk fade, 0–1 |
| `diskLight` | `--disk-light` | 1 | Independent disk brightness, 0–5 |

Radius and thickness use units of 1/128 of the box width on both parent meshes. Use `on` or `off` for CLI toggles and JSON booleans in a file.

## Render the 720p sequence

Run these commands from the repository root with .NET 10 and FFmpeg. The first writes 2,640 PNGs. The second applies a centered three-frame temporal filter, short fades and H.264 encoding at 30 fps. Use another output name to keep an existing video.

```sh
dotnet run -c Release --project cli -- render --config examples/galaxy.json
ffmpeg -v error -n -framerate 30 -start_number 0 -i renders/galaxy-720p-v2/frame-%06d.png -vf "format=gbrp,tpad=stop=1:stop_mode=clone,tmix=frames=3:weights='1 2 1',trim=start_frame=1,setpts=N/(30*TB),fade=t=in:s=0:n=20,fade=t=out:s=2604:n=35,scale=out_color_matrix=bt709:out_range=tv,format=yuv420p" -an -c:v libx264 -preset medium -crf 14 -colorspace bt709 -color_primaries bt709 -color_trc bt709 -movflags +faststart -metadata title="Cosmic Web - From Glass to Galaxy" renders/glass-to-galaxy-720p-v2.mp4
```

For a quick check, append `--preview-frames 0,750,1440,1885,2080,2490` to the render command. The example enables resume. It verifies and reuses matching frames on a subsequent full run. Use a separate `--out` folder after changing the scene or upgrading the renderer, since a previous run can have the same settings and different shaders.
