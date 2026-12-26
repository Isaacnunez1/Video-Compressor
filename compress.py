#!/usr/bin/env python3
"""Make video files smaller, using ffmpeg.

    python3 compress.py                      open the app in your browser
    python3 compress.py holiday.mov          compress from the command line
    python3 compress.py clip.mp4 --size 10   fit under 10 MB
"""
import argparse
import json
import os
import shutil
import subprocess
import sys
import tempfile
from dataclasses import dataclass
from pathlib import Path
from typing import Callable, Optional

# Lower CRF = better quality, bigger file. The two codecs use different scales.
QUALITY = {
    "high": {"h264": 20, "h265": 23},
    "balanced": {"h264": 25, "h265": 28},
    "small": {"h264": 30, "h265": 33},
}
ENCODERS = {"h264": "libx264", "h265": "libx265"}
RESOLUTIONS = [2160, 1440, 1080, 720, 480, 360]
AUDIO_KBPS = 128
MIN_VIDEO_KBPS = 40
# Below this many bits per pixel, a smaller picture looks better than a blocky one.
MIN_BITS_PER_PIXEL = {"h264": 0.05, "h265": 0.03}


class CompressError(Exception):
    """A problem to show to the user as it is."""


class Cancelled(CompressError):
    pass


@dataclass
class Options:
    quality: str = "balanced"
    codec: str = "h264"
    size_mb: Optional[float] = None       # overrides quality
    max_height: Optional[int] = None      # limit for the picture's shorter side

    def __post_init__(self):
        if self.quality not in QUALITY:
            raise CompressError(f"Unknown quality: {self.quality}")
        if self.codec not in ENCODERS:
            raise CompressError(f"Unknown codec: {self.codec}")
        if self.size_mb is not None and not 0 < self.size_mb < 1e6:
            raise CompressError("The target size must be a number above 0.")
        if self.max_height is not None and not 16 <= self.max_height <= 8640:
            raise CompressError("The maximum resolution must be between 16 and 8640.")


@dataclass
class VideoInfo:
    index: int
    width: int
    height: int
    fps: float
    duration: Optional[float]
    hdr: bool
    audio_channels: int    # 0 when there is no audio


def check_ffmpeg():
    missing = [t for t in ("ffmpeg", "ffprobe") if not shutil.which(t)]
    if missing:
        raise CompressError(
            f"{' and '.join(missing)} not found. Install ffmpeg first: "
            "'brew install ffmpeg' (Mac), 'winget install ffmpeg' (Windows) or "
            "'sudo apt install ffmpeg' (Linux)."
        )


def _number(text, default=None):
    try:
        top, _, bottom = str(text).partition("/")
        value = float(top) / float(bottom or 1)
        return value if value > 0 else default
    except (ValueError, ZeroDivisionError):
        return default


def probe(path: Path) -> VideoInfo:
    result = subprocess.run(
        ["ffprobe", "-v", "error", "-show_streams", "-show_format", "-of", "json", str(path)],
        capture_output=True, text=True, encoding="utf-8", errors="replace",
    )
    if result.returncode:
        raise CompressError("This file could not be read as a video.")
    data = json.loads(result.stdout)
    streams = data.get("streams", [])
    # Cover art is stored as a video stream too; skip it.
    videos = [s for s in streams if s.get("codec_type") == "video"
              and not s.get("disposition", {}).get("attached_pic")]
    if not videos:
        raise CompressError("This file has no video in it.")
    video = videos[0]
    audio = next((s for s in streams if s.get("codec_type") == "audio"), None)
    return VideoInfo(
        index=video["index"],
        width=video["width"],
        height=video["height"],
        fps=_number(video.get("avg_frame_rate"), 30.0),
        duration=_number(data.get("format", {}).get("duration")) or _number(video.get("duration")),
        hdr=video.get("color_transfer") in ("smpte2084", "arib-std-b67"),
        audio_channels=int(audio.get("channels") or 2) if audio else 0,
    )


def plan_bitrate(info: VideoInfo, options: Options):
    """Return (video kbps, audio kbps, height limit) that fit options.size_mb."""
    if not info.duration:
        raise CompressError("This video's length is unknown, so it can't be fitted to a size. "
                            "Use a quality setting instead.")
    total = options.size_mb * 8000 / info.duration * 0.97   # 3% for the container
    audio = 0
    if info.audio_channels:
        audio = next((a for a in (128, 96, 64) if a <= total * 0.15), 32)
    video = total - audio
    if video < MIN_VIDEO_KBPS:
        smallest = (MIN_VIDEO_KBPS + (32 if audio else 0)) * info.duration / 8000 / 0.97
        raise CompressError(f"{options.size_mb:g} MB is too small for a video this long. "
                            f"Try at least {smallest * 1.1:.1f} MB.")
    limit = options.max_height
    if limit is None:
        short, long = sorted((info.width, info.height))
        fps = min(info.fps, 60)
        for candidate in [short] + [r for r in RESOLUTIONS if r < short]:
            limit = candidate
            pixels = candidate * candidate * long / short
            if video * 1000 / (pixels * fps) >= MIN_BITS_PER_PIXEL[options.codec]:
                break
    return video, audio, limit


def _scale_filter(limit):
    # ffmpeg has already applied phone rotation here, so iw/ih are as displayed.
    # Never enlarges, and keeps both sides even as the encoders require.
    limit = limit or 100000
    return (f"scale=w='if(gte(iw,ih),-2,trunc(min(iw,{limit})/2)*2)'"
            f":h='if(gte(iw,ih),trunc(min(ih,{limit})/2)*2,-2)'")


def _run_ffmpeg(args, workdir, duration, on_progress, on_start):
    command = ["ffmpeg", "-y", "-nostdin", "-hide_banner", "-loglevel", "error",
               "-nostats", "-progress", "pipe:1", *args]
    with tempfile.TemporaryFile() as errors:
        with subprocess.Popen(command, cwd=workdir, stdin=subprocess.DEVNULL,
                              stdout=subprocess.PIPE, stderr=errors, text=True) as process:
            try:
                on_start(process)
                for line in process.stdout:
                    key, _, value = line.strip().partition("=")
                    if key == "out_time_us" and duration:
                        seconds = (_number(value) or 0) / 1e6
                        on_progress(min(seconds / duration, 1.0))
            except BaseException:
                process.kill()
                raise
        if process.returncode:
            errors.seek(0)
            detail = errors.read().decode("utf-8", "replace").strip().splitlines()
            raise CompressError("ffmpeg failed: " + (detail[-1] if detail else "unknown error"))


def compress(source, output, options: Options,
             on_progress: Callable[[float], None] = lambda fraction: None,
             on_start: Callable = lambda process: None):
    """Compress source into output (MP4). Output only appears if all went well.

    on_progress gets 0..1; on_start gets each ffmpeg process, so it can be stopped.
    """
    check_ffmpeg()
    source, output = Path(source).resolve(), Path(output).resolve()
    if source == output:
        raise CompressError("The output can't be the same file as the original.")
    info = probe(source)
    original_size = source.stat().st_size
    if options.size_mb and original_size <= options.size_mb * 1e6:
        raise CompressError(f"Already under {options.size_mb:g} MB "
                            f"({original_size / 1e6:.1f} MB). Nothing to do.")

    if options.size_mb:
        video_kbps, audio_kbps, limit = plan_bitrate(info, options)
    else:
        video_kbps, audio_kbps, limit = None, AUDIO_KBPS, options.max_height

    base = ["-i", str(source), "-map", f"0:{info.index}", "-vf", _scale_filter(limit),
            "-c:v", ENCODERS[options.codec], "-preset", "medium",
            "-pix_fmt", "yuv420p10le" if info.hdr and options.codec == "h265" else "yuv420p"]
    if options.codec == "h265":
        base += ["-tag:v", "hvc1"]   # needed for Apple players
    audio = []
    if info.audio_channels:
        audio = ["-map", "0:a:0", "-c:a", "aac", "-b:a", f"{audio_kbps}k"]
        if info.audio_channels > 2:
            audio += ["-ac", "2"]

    # Next to the output, so the final rename is instant and on the same disk.
    with tempfile.TemporaryDirectory(prefix=".compress-", dir=output.parent) as work:
        partial = Path(work) / "out.mp4"
        finish = [*audio, "-movflags", "+faststart", str(partial)]

        def codec_params(extra=""):
            if options.codec != "h265":
                return []
            return ["-x265-params", "log-level=error" + extra]

        if not options.size_mb:
            crf = QUALITY[options.quality][options.codec]
            _run_ffmpeg([*base, "-crf", str(crf), *codec_params(), *finish],
                        work, info.duration, on_progress, on_start)
        else:
            def run_pass(number, kbps, target):
                rate = ["-b:v", f"{int(kbps * 1000)}"]
                if options.codec == "h265":
                    # Relative path: a Windows "C:" would break this option's syntax.
                    rate += codec_params(f":pass={number}:stats=x265.log")
                else:
                    rate += ["-pass", str(number), "-passlogfile", "x264"]
                _run_ffmpeg([*base, *rate, *target], work, info.duration,
                            lambda f: on_progress((number - 1 + f) / 2), on_start)

            run_pass(1, video_kbps, ["-an", "-f", "null", os.devnull])
            for _ in range(4):
                run_pass(2, video_kbps, finish)
                size = partial.stat().st_size
                if size <= options.size_mb * 1e6:
                    break
                # The encoder overshot: lower the bitrate by as much, and a bit more.
                video_kbps *= options.size_mb * 1e6 / size * 0.96
            else:
                raise CompressError(f"Could not get this video under {options.size_mb:g} MB. "
                                    "Try a larger size or a lower resolution.")

        if partial.stat().st_size >= original_size:
            raise CompressError("This video is already well compressed: the result would be "
                                "bigger than the original. Try lower quality, a lower "
                                "resolution or a target size.")
        os.replace(partial, output)
    on_progress(1.0)
    return output


def default_output(source: Path, folder: Optional[Path] = None) -> Path:
    folder = folder or source.parent
    candidate = folder / f"{source.stem}-compressed.mp4"
    number = 2
    while candidate.exists():
        candidate = folder / f"{source.stem}-compressed-{number}.mp4"
        number += 1
    return candidate


def main(argv=None):
    parser = argparse.ArgumentParser(
        description="Make video files smaller. Run without files to open the app in your browser.")
    parser.add_argument("files", nargs="*", type=Path, help="videos to compress")
    parser.add_argument("-q", "--quality", choices=QUALITY, default="balanced")
    parser.add_argument("-s", "--size", type=float, metavar="MB",
                        help="fit under this many megabytes (overrides --quality)")
    parser.add_argument("-r", "--max-height", type=int, metavar="PIXELS",
                        help="shrink the picture, e.g. 1080 or 720")
    parser.add_argument("-c", "--codec", choices=ENCODERS, default="h264",
                        help="h265 gives smaller files but is slower and plays in fewer places")
    parser.add_argument("-o", "--output-dir", type=Path, help="where to save (default: next to the original)")
    parser.add_argument("--port", type=int, default=8765, help="port for the browser app")
    parser.add_argument("--no-browser", action="store_true", help="don't open the browser automatically")
    args = parser.parse_args(argv)

    try:
        check_ffmpeg()
        if not args.files:
            import webapp
            webapp.serve(args.port, open_browser=not args.no_browser)
            return 0
        options = Options(args.quality, args.codec, args.size, args.max_height)
        if args.output_dir:
            args.output_dir.mkdir(parents=True, exist_ok=True)
    except (CompressError, OSError) as error:
        print(f"Error: {error}", file=sys.stderr)
        return 1

    failed = False
    for source in args.files:
        def show(fraction):
            if sys.stderr.isatty():
                print(f"\r{source.name}: {fraction:4.0%}", end="", file=sys.stderr, flush=True)
        try:
            if not source.is_file():
                raise CompressError("File not found.")
            output = compress(source, default_output(source, args.output_dir), options, show)
            before, after = source.stat().st_size, output.stat().st_size
            print(f"\r{source.name}: {before / 1e6:.1f} MB -> {after / 1e6:.1f} MB "
                  f"({1 - after / before:.0%} smaller)  {output}")
        except (CompressError, OSError) as error:
            failed = True
            print(f"\r{source.name}: {error}", file=sys.stderr)
        except KeyboardInterrupt:
            print("\nStopped.", file=sys.stderr)
            return 130
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
