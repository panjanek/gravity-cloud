# Rebuild the 1B Retribution film and Short

Run these commands from the repository root in PowerShell. Choose an empty output directory. The script never overwrites an existing export.

The original machine used Windows, an Intel Arc 140T with 64 GB system RAM, Direct3D 12, the .NET 10 SDK, Python 3.14 with NumPy 2.5.2, and FFmpeg 8.0.1 with libass, libx264 and AAC. Put `dotnet`, `python` and `ffmpeg` on PATH. The title tracks use Windows' Segoe UI Regular, Semibold and Bold. Allow at least 50 GiB free for this sequence. The 1B simulation used about 23 GiB of shared GPU memory.

```powershell
python -m pip install numpy==2.5.2
python tools/retribution/export.py D:/tmp/retribution-frames --dry-run
python tools/retribution/export.py D:/tmp/retribution-frames --render --out D:/tmp/retribution-export
```

`--dry-run` prints the plan without allocating the GPU buffers. `--render` runs the CLI with resume enabled. It reuses the [camera and timeline preset](../../examples/retribution-128m-local-1080p.json) with overrides for 1,000,000,000 particles, 3840 × 2160 and Direct3D 12. The physics, shaders, music and title files all come from this checkout. The script requests that Windows stay awake while it runs.

The original 4,770 PNGs took about 10 hours 40 minutes to render. If interrupted during rendering, repeat the command. The simulator replays the physics and skips verified images. After rendering, omit `--render` to encode directly from the complete sequence. The script checks the original configuration fingerprint before encoding. GPU drivers, fonts, encoder builds and thread counts can change output bytes.

```powershell
python tools/retribution/export.py D:/tmp/retribution-frames --only film --out D:/tmp/another-export
python tools/retribution/export.py D:/tmp/retribution-frames --only short --out D:/tmp/another-export
python tools/retribution/export.py D:/tmp/retribution-frames --only covers --out D:/tmp/another-export
```

| Output | Source and edit |
|---|---|
| 4K film | 159 seconds at 30 fps. [Opening](opening.ass) fades out at 6.13 seconds. |
| Vertical Short | 32 seconds at 30 fps. The central 1215 × 2160 crop is scaled to 1080 × 1920. [Three-line title](loop.ass) appears from 1 to 4.8 seconds. |
| Landscape cover | Frame 1050 at 35 seconds with [larger lettering](thumbnail.ass). |
| Portrait cover | Frame 2523 with the Short's title placed over the spiral. |

The Short opens on the spiral for 0.7 seconds, then dissolves through the four intervals 0:37–0:43, 0:57–1:07, 1:47–1:57 and 2:30–2:38. The last shot blends into the spiral just before the opening frame. The cut list in [export.py](export.py) uses zero-based frame numbers.

## Original MP4 checksums

Use `Get-FileHash -Algorithm SHA256` to verify a copy of the published files.

| File | SHA-256 |
|---|---|
| `glass-to-galaxy-retribution-1b-4k.mp4` | `FB71F278AF7A5BAA3393D881CD053B511BAEB5F32847DC10741656B3EEAF68E1` |
| `glass-to-galaxy-retribution-1b-short-loop.mp4` | `F457A873CFE64958AE7C6DEAC7A836D6B275D2584A49C352AA4ADFE615F93DB1` |

## Music

[Retribution](https://soundcloud.com/mehulchoudhary/retribution) by [Mehul Choudhary](https://soundcloud.com/mehulchoudhary) is licensed under [Creative Commons Attribution 3.0 Unported](https://creativecommons.org/licenses/by/3.0/). [Audio Library](https://www.audiolibrary.com.co/mehul-choudhary/retribution) promotes the track. [Track license and credits](https://breakingcopyright.com/song/mehul-choudhary-retribution).

[retribution.mp3](retribution.mp3) is the supplied recording with attribution metadata added. The compressed audio was copied without re-encoding. Its license applies to the recording. Keep the artist, source, license links and description of changes with each published cut.

- Both cuts synchronize the recording to the animation, reduce the level by 6.5 dB and encode stereo AAC at 48 kHz.
- The film uses the first 159 seconds and fades out over the final 1.2 seconds.
- The Short starts at 0:20. A 400 ms crossfade near the end returns to the lead-in at 0:19.2 so the audio continues across the replay boundary.
