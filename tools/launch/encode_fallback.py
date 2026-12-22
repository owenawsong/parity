"""Encode the packaged transparent AirPods motion as silent, opaque phone-compatible MP4s."""
import argparse
from fractions import Fraction
import json
from pathlib import Path
import subprocess


BACKGROUND = '15171b'  # Keep in sync with --panel.
DARK_FINISH_BACKDROP = '393f4b'  # The opaque player cannot use the CSS spotlight.
MODELS = 19


def probe(path):
    result = subprocess.check_output([
        "ffprobe", "-v", "error", "-show_streams", "-show_format", "-of", "json", str(path)
    ])
    return json.loads(result)


def encode(source, destination):
    details = probe(source)
    stream = details["streams"][0]
    width, height = stream["width"], stream["height"]
    rate = Fraction(stream["avg_frame_rate"])
    expected_frames = round(float(details["format"]["duration"]) * rate)
    if (stream["codec_name"] != "vp9" or stream.get("tags", {}).get("alpha_mode") != "1"
            or width % 2 or height % 2 or rate <= 0 or expected_frames <= 0):
        raise ValueError(f"Unexpected transparent VP9 input: {source.name}")

    # Decode via libvpx so the VP9 alpha plane is retained. Composite in RGB,
    # then convert to limited-range BT.709 exactly once for H.264 output.
    dark = source.stem.startswith(("local-max-midnight-", "local-max-space-gray-"))
    backdrop = DARK_FINISH_BACKDROP if dark else BACKGROUND
    filters = (
        f"color=c=0x{backdrop}:s={width}x{height}:r={rate},format=rgba[bg];"
        f"[0:v]settb={1 / rate},setpts=N,format=rgba[fg];[bg][fg]overlay=eof_action=repeat:format=rgb,"
        "scale=out_color_matrix=bt709:out_range=tv,format=yuv420p,"
        "setparams=range=limited:color_primaries=bt709:color_trc=bt709:colorspace=bt709[out]"
    )
    temporary = destination.with_suffix(".tmp.mp4")
    try:
        subprocess.run([
            "ffmpeg", "-hide_banner", "-loglevel", "error", "-nostdin", "-y",
            "-threads", "2", "-c:v", "libvpx-vp9", "-i", str(source),
            "-filter_complex_threads", "2", "-filter_complex", filters, "-map", "[out]",
            "-frames:v", str(expected_frames), "-an", "-map_metadata", "-1", "-map_chapters", "-1",
            "-c:v", "libx264", "-threads", "3", "-preset", "medium", "-crf", "17",
            "-profile:v", "high", "-level:v", "4.1", "-colorspace", "bt709",
            "-color_trc", "bt709", "-color_primaries", "bt709", "-color_range", "tv",
            "-movflags", "+faststart+write_colr", str(temporary)
        ], check=True)
        output = probe(temporary)
        videos = output["streams"]
        video = videos[0]
        if (len(videos) != 1 or video["codec_name"] != "h264" or video["pix_fmt"] != "yuv420p"
                or (video["width"], video["height"]) != (width, height)
                or Fraction(video["avg_frame_rate"]) != rate
                or int(video["nb_frames"]) != expected_frames
                or abs(float(video["duration"]) - expected_frames / rate) > 0.001
                or any(video.get(key) != "bt709" for key in ("color_space", "color_transfer", "color_primaries"))):
            raise ValueError(f"Unexpected encoded format or timing: {source.name}")
        first = read_frame(temporary)
        # One-pixel YUV rounding is normal. Preserve the intended dark backdrop.
        corner = tuple(first[:3])
        if any(abs(actual - target) > 3 for actual, target in zip(corner, bytes.fromhex(backdrop))):
            raise ValueError(f"Incorrect backdrop for {source.name}: {corner}")
        last = read_frame(temporary, float(Fraction(2 * expected_frames - 3, 2) / rate))
        destination.parent.mkdir(parents=True, exist_ok=True)
        temporary.replace(destination)
        print(f"{destination.name}: {width}x{height}, {expected_frames} frames at {rate}, "
              f"{destination.stat().st_size:,} bytes, background {corner}", flush=True)
        return first, last
    finally:
        temporary.unlink(missing_ok=True)


def read_frame(path, seconds=0):
    return subprocess.check_output([
        "ffmpeg", "-v", "error", "-nostdin", "-threads", "2", "-i", str(path),
        "-ss", f"{seconds:.6f}", "-frames:v", "1", "-threads", "1",
        "-pix_fmt", "rgb24", "-f", "rawvideo", "pipe:1"
    ])


def frame_difference(first, second):
    if len(first) != len(second) or not first:
        raise ValueError("Cannot compare motion handoff frames")
    return sum(abs(left - right) for left, right in zip(first, second)) / len(first)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path, help="Extracted ParityDesktop/app/web directory")
    parser.add_argument("output", type=Path, help="Destination art directory")
    parser.add_argument("--model", action="append", help="Encode a single model ID for a local sample; repeat as needed")
    args = parser.parse_args()
    intros = {path.name.removeprefix("local-").removesuffix("-intro.webm") for path in args.source.glob("local-*-intro.webm")}
    loops = {path.name.removeprefix("local-").removesuffix("-loop.webm") for path in args.source.glob("local-*-loop.webm")}
    if intros != loops or len(intros) != MODELS:
        parser.error(f"Expected {MODELS} matched intro and loop pairs; found {len(intros)} intros and {len(loops)} loops")
    selected = set(args.model or intros)
    if not selected <= intros:
        parser.error(f"Unknown model: {', '.join(sorted(selected - intros))}")
    args.output.mkdir(parents=True, exist_ok=True)
    for model in sorted(selected):
        def motion(part):
            stem = f"local-{model}-{part}"
            return encode(args.source / f"{stem}.webm", args.output / f"{stem}.mp4")

        _, intro_end = motion("intro")
        loop_start, loop_end = motion("loop")
        handoff = frame_difference(intro_end, loop_start)
        restart = frame_difference(loop_end, loop_start)
        print(f"{model}: intro-loop mean RGB difference {handoff:.2f}/255; loop seam {restart:.2f}/255", flush=True)
        if max(handoff, restart) > 5:
            raise ValueError(f"Unexpected motion handoff for {model}")


if __name__ == "__main__":
    main()
