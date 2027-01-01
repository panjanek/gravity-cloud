"""Reproduce the two 1B Retribution cuts and covers. See README.md."""

import argparse
import ctypes
import json
import os
from pathlib import Path
import subprocess
import tempfile

import numpy as np


HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
NAME = "glass-to-galaxy-retribution-1b"
TRACK = HERE / "retribution.mp3"
# Sequence.cs hashes the resolved settings without the machine-specific output path.
FINGERPRINT = "F5EC67764CDBC2D83DADB2F5A61E817FEFBC02F783A1E754101EA7020D6D88B3"
FFMPEG = ["ffmpeg", "-n", "-nostdin", "-xerror", "-v", "error", "-stats_period", "15"]
BT709 = ["-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709"]
CROP = "crop=1215:2160:1312:0:exact=1"
AAC = ["-c:a", "aac", "-b:a", "320k"]


def render(frames, dry_run):
    command = [
        "dotnet", "run", "-c", "Release", "--project", "cli", "--", "render",
        "--config", "examples/retribution-128m-local-1080p.json", "--n", "1000000000",
        "--backend", "direct3d12", "--size", "3840x2160", "--out", frames, "--resume",
    ]
    if dry_run:
        command.append("--dry-run")
    subprocess.run(command, cwd=ROOT, check=True)


def video(title, preset):
    return ["-c:v", "libx264", "-preset", preset, "-crf", "13", *BT709,
            "-movflags", "+faststart", "-map_metadata", "-1", "-metadata", f"title={title}",
            "-metadata", "comment=Music by Mehul Choudhary - Retribution"]


def film(frames, out):
    filters = ("format=gbrp,fade=t=in:s=0:n=20,fade=t=out:s=4734:n=35,"
               "scale=out_color_matrix=bt709:out_range=tv,format=yuv420p,"
               "setparams=colorspace=bt709:range=limited,ass=opening.ass")
    title = "Cosmic Web - From Glass to Galaxy | Retribution - 1B Adaptive with local damping"
    # The titled film copied an existing AAC track. Encode it first so
    # FFmpeg records its measured bitrate in the final MP4.
    with tempfile.TemporaryDirectory(dir=out) as temp:
        track = Path(temp) / "film.m4a"
        subprocess.run([
            *FFMPEG, "-i", TRACK, "-t", "159", "-map", "0:a",
            "-af", "aresample=48000,volume=-6.5dB,afade=t=out:st=157.8:d=1.2",
            *AAC, track,
        ], check=True)
        subprocess.run([
            *FFMPEG, "-stats", "-framerate", "30", "-start_number", "0",
            "-i", frames / "frame-%06d.png", "-i", track, "-map", "0:v", "-map", "1:a",
            "-t", "159", "-vf", filters, *video(title, "medium"),
            "-x264-params", "colorprim=bt709:transfer=bt709:colormatrix=bt709",
            "-c:a", "copy", out / f"{NAME}-4k.mp4",
        ], cwd=HERE, check=True)


def loop_audio(path):
    """Blend back onto the lead-in to 0:20 so the loop crosses adjacent samples."""
    pcm = subprocess.check_output([
        *FFMPEG, "-i", TRACK, "-t", "52", "-ar", "48000", "-ac", "2", "-f", "f32le", "-",
    ])
    source = np.frombuffer(pcm, "<f4").reshape(-1, 2)
    start = 20 * 48000
    loop = source[start:start + 32 * 48000].copy()
    fade = 19200  # 400 ms equal-power crossfade followed by 400 ms of the lead-in.
    phase = np.linspace(0, np.pi / 2, fade, endpoint=False, dtype=np.float32)[:, None]
    loop[-2*fade:-fade] = (loop[-2*fade:-fade] * np.cos(phase)
                           + source[start-2*fade:start-fade] * np.sin(phase))
    loop[-fade:] = source[start-fade:start]
    loop *= 10 ** (-6.5 / 20)
    # Encode with surrounding samples so AAC doesn't start or end against silence.
    padded = np.concatenate((loop[-10240:], loop, loop[:2048]))
    subprocess.run([*FFMPEG, "-f", "f32le", "-ar", "48000", "-ac", "2", "-i", "-",
                    *AAC, path], input=padded.tobytes(), check=True)


def short(frames, out):
    # (first PNG, count, timeline start, dissolve length), all in frames.
    # The last 24 frames use a 21-frame dissolve followed by three clean
    # frames of the spiral. Playback loops directly from PNG 2522 to 2523.
    shots = [(2523, 33, 0, 0), (1110, 180, 21, 12), (1710, 300, 174, 27),
             (3210, 300, 447, 27), (4500, 240, 720, 27), (2499, 24, 936, 21)]
    inputs, filters = [], []
    previous = "shot0"
    for i, (start, count, offset, fade) in enumerate(shots):
        inputs.extend(["-framerate", "30", "-start_number", str(start),
                       "-t", f"{count / 30:.6f}", "-i", frames / "frame-%06d.png"])
        filters.append(
            f"[{i}:v]trim=end_frame={count},settb=1/30,setpts=N,{CROP},"
            "scale=1080:1920:flags=lanczos:out_color_matrix=bt709:out_range=tv,"
            "setsar=1,format=yuv444p,setparams=colorspace=bt709:range=limited:"
            f"color_primaries=bt709:color_trc=bt709[shot{i}]")
        if i:
            filters.append(f"[{previous}][shot{i}]xfade=transition=fade:"
                           f"duration={fade / 30:.6f}:offset={offset / 30:.6f}[cut{i}]")
            previous = f"cut{i}"
    filters.append(f"[{previous}]ass=loop.ass,format=yuv420p[out]")
    with tempfile.TemporaryDirectory() as temp:
        track = Path(temp) / "padded.m4a"
        cut = Path(temp) / "loop.mp4"
        loop_audio(track)
        # Skip nine AAC frames, retaining the tenth as decoder pre-roll.
        subprocess.run([
            *FFMPEG, "-stats", *inputs, "-ss", "0.192", "-itsoffset", "-0.0213333333",
            "-i", track, "-filter_complex", ";".join(filters), "-map", "[out]", "-map", f"{len(shots)}:a",
            "-t", "32", *video("1 Billion Particles Under Gravity", "slow"),
            "-fps_mode", "passthrough", "-c:a", "copy", cut,
        ], cwd=HERE, check=True)
        # The published MP4 was remuxed. Copying both streams restores its
        # measured video bitrate in the MP4 header without another encode.
        subprocess.run([*FFMPEG, "-i", cut, "-c", "copy", "-movflags", "+faststart",
                        out / f"{NAME}-short-loop.mp4"], check=True)


def covers(frames, out):
    for frame, name, filters in [
        (1050, "thumbnail", "setpts=PTS+35/TB,format=gbrp,scale=out_color_matrix=bt709:"
         "out_range=tv,format=yuv444p,setparams=colorspace=bt709:range=limited,ass=thumbnail.ass"),
        (2523, "short-loop-thumbnail", f"setpts=PTS+3/TB,{CROP},scale=2160:3840:flags=lanczos:"
         "out_color_matrix=bt709:out_range=tv,setsar=1,format=yuv444p,"
         "setparams=colorspace=bt709:range=limited,ass=loop.ass"),
    ]:
        subprocess.run([
            *FFMPEG, "-framerate", "30", "-i", frames / f"frame-{frame:06d}.png",
            "-vf", filters + ",scale=in_color_matrix=bt709:in_range=tv,format=rgb24",
            "-frames:v", "1", "-update", "1", out / f"{NAME}-{name}.png",
        ], cwd=HERE, check=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("frames", type=Path, help="directory for the 4,770 original PNGs")
    parser.add_argument("--out", type=Path, default=ROOT / "renders" / "publish")
    action = parser.add_mutually_exclusive_group()
    action.add_argument("--render", action="store_true", help="run or resume the GPU simulation first")
    action.add_argument("--dry-run", action="store_true", help="show the CLI plan and exit")
    targets = {"film": film, "short": short, "covers": covers}
    parser.add_argument("--only", choices=targets, help="default: export both MP4s and both covers")
    args = parser.parse_args()
    frames, out = args.frames.resolve(), args.out.resolve()
    if args.render or args.dry_run:
        render(frames, args.dry_run)
    if args.dry_run:
        return
    manifest = json.loads((frames / "manifest.json").read_text(encoding="utf-8-sig"))
    if (manifest["status"] != "complete" or manifest["fps"] != 30 or
            manifest["frameCount"] != 4770 or manifest["fingerprint"] != FINGERPRINT):
        parser.error("Expected the complete 1B Retribution sequence. Run --render in a fresh directory.")
    # FFmpeg's image sequence input can silently stop at the first missing PNG.
    for i in range(manifest["frameCount"]):
        if not (frames / f"frame-{i:06d}.png").is_file():
            parser.error(f"Missing frame {i}. Use --render to resume the sequence.")
    out.mkdir(parents=True, exist_ok=True)
    for name, export in targets.items():
        if args.only is None or args.only == name:
            export(frames, out)


if __name__ == "__main__":
    # The 1B run can take all night. The display may still turn off.
    if os.name == "nt":
        set_state = ctypes.windll.kernel32.SetThreadExecutionState
        if not set_state(0x80000001):
            raise OSError("Could not request that Windows stay awake")
    try:
        main()
    finally:
        if os.name == "nt":
            set_state(0x80000000)
