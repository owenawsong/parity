"""Encode transparent AirPods motion as opaque MP4s and transparent WebP frame atlases."""
import argparse
from fractions import Fraction
import json
from pathlib import Path
import subprocess
from PIL import Image, ImageChops, ImageStat


BACKGROUND = '15171b'  # Keep in sync with --panel.
DARK_FINISH_BACKDROP = '393f4b'  # The opaque player cannot use the CSS spotlight.
MODELS = 19
GRID_COLUMNS = 12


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


def encode_grid(source, destination, width, height, transparent_tail=False):
    details = probe(source)
    stream = details["streams"][0]
    rate = Fraction(stream["avg_frame_rate"])
    source_frames = round(float(details["format"]["duration"]) * rate)
    if (stream["codec_name"] != "vp9" or stream.get("tags", {}).get("alpha_mode") != "1"
            or rate != 60 or source_frames <= 0):
        raise ValueError(f"Unexpected transparent VP9 grid input: {source.name}")
    frames = (source_frames + 1) // 2
    rows = (frames + GRID_COLUMNS - 1) // GRID_COLUMNS
    sheet_size = (width * GRID_COLUMNS, height * rows)
    if max(sheet_size) > 4096:
        raise ValueError(f"Atlas exceeds the 4096-pixel limit: {source.name}")

    # Select even-numbered frames in exact playback order. Verify the final
    # frame, or every selected frame for success clips with transparent tails.
    check_filter = "format=rgba" if transparent_tail else f"select='eq(n,{frames - 1})',format=rgba"
    filters = (
        f"[0:v]select='not(mod(n,2))',setpts=N/(30*TB),"
        f"scale={width}:{height}:flags=lanczos,format=yuva420p,split[frames][check];"
        f"[frames]tile={GRID_COLUMNS}x{rows}:color=0x00000000[grid];"
        f"[check]{check_filter}[tail]"
    )
    temporary = destination.with_suffix(".tmp.webp")
    try:
        check_bytes = subprocess.check_output([
            "ffmpeg", "-hide_banner", "-loglevel", "error", "-nostdin", "-y",
            "-threads", "2", "-c:v", "libvpx-vp9", "-i", str(source),
            "-filter_complex_threads", "2", "-filter_complex", filters,
            "-map", "[grid]", "-frames:v", "1", "-an", "-c:v", "libwebp",
            "-compression_level", "3", "-quality", "86", str(temporary),
            "-map", "[tail]", "-frames:v", str(frames if transparent_tail else 1),
            "-an", "-c:v", "rawvideo", "-fps_mode", "passthrough",
            "-threads", "1", "-pix_fmt", "rgba", "-f", "rawvideo", "pipe:1"
        ])
        frame_bytes = width * height * 4
        if len(check_bytes) != frame_bytes * (frames if transparent_tail else 1):
            raise ValueError(f"Expected verification frames missing from source: {source.name}")
        empty_frames = 0
        with Image.open(temporary) as atlas:
            if atlas.format != "WEBP" or atlas.mode != "RGBA" or atlas.size != sheet_size:
                raise ValueError(f"Incorrect atlas dimensions or alpha: {source.name}")
            alpha = atlas.getchannel("A")
            if alpha.getextrema() != (0, 255):
                raise ValueError(f"Atlas has no transparent/opaque pixels: {source.name}")
            for index in range(GRID_COLUMNS * rows):
                x, y = (index % GRID_COLUMNS) * width, (index // GRID_COLUMNS) * height
                box = (x, y, x + width, y + height)
                populated = bool(alpha.crop(box).getbbox())
                if index >= frames:
                    if populated:
                        raise ValueError(f"Unexpected padded frame {index}: {source.name}")
                    continue
                if not transparent_tail and not populated:
                    raise ValueError(f"Unexpected empty frame {index}: {source.name}")
                if transparent_tail or index == frames - 1:
                    offset = index * frame_bytes if transparent_tail else 0
                    expected = Image.frombytes("RGBA", (width, height), check_bytes[offset:offset + frame_bytes])
                    actual = atlas.crop(box)
                    if actual.getchannel("A").tobytes() != expected.getchannel("A").tobytes():
                        raise ValueError(f"Atlas frame {index} alpha differs from selected frame: {source.name}")
                    if not populated:
                        empty_frames += 1
                    elif empty_frames:
                        raise ValueError(f"Noncontiguous transparent tail at frame {index}: {source.name}")
                    # WebP RGB is lossy. Compare the visible, composited colors
                    # to the source frame, ignoring meaningless transparent RGB.
                    backdrop = Image.new("RGBA", (width, height), "black")
                    difference = ImageChops.difference(
                        Image.alpha_composite(backdrop, actual).convert("RGB"),
                        Image.alpha_composite(backdrop, expected).convert("RGB"))
                    if max(ImageStat.Stat(difference).mean) > 8:
                        raise ValueError(f"Atlas frame {index} differs from selected frame: {source.name}")
        temporary.replace(destination)
        print(f"{destination.name}: {frames} frames, {sheet_size[0]}x{sheet_size[1]}, "
              f"{destination.stat().st_size:,} bytes; {source_frames} source frames at {rate} fps "
              f"(alpha and last frame verified; transparent tail {empty_frames} frames)", flush=True)
        return frames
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
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--grids-only", action="store_true", help="Generate the WebP atlases and metadata without modifying MP4s")
    mode.add_argument("--success-grids-only", action="store_true", help="Generate only the lift-out success WebP atlases and update existing metadata")
    args = parser.parse_args()
    intros = {path.name.removeprefix("local-").removesuffix("-intro.webm") for path in args.source.glob("local-*-intro.webm")}
    loops = {path.name.removeprefix("local-").removesuffix("-loop.webm") for path in args.source.glob("local-*-loop.webm")}
    if intros != loops or len(intros) != MODELS:
        parser.error(f"Expected {MODELS} matched intro and loop pairs; found {len(intros)} intros and {len(loops)} loops")
    successes = {path.name.removeprefix("local-").removesuffix("-success.webm") for path in args.source.glob("local-*-success.webm")}
    if successes != {model for model in intros if not model.startswith("max")}:
        parser.error("Expected one success clip for each earbud model and none for AirPods Max")
    available = successes if args.success_grids_only else intros
    selected = set(args.model or available)
    if not selected <= available:
        parser.error(f"Unknown model for this operation: {', '.join(sorted(selected - available))}")
    args.output.mkdir(parents=True, exist_ok=True)
    for model in sorted(selected):
        def motion(part):
            stem = f"local-{model}-{part}"
            return encode(args.source / f"{stem}.webm", args.output / f"{stem}.mp4")

        if not args.grids_only and not args.success_grids_only:
            _, intro_end = motion("intro")
            loop_start, loop_end = motion("loop")
            handoff = frame_difference(intro_end, loop_start)
            restart = frame_difference(loop_end, loop_start)
            print(f"{model}: intro-loop mean RGB difference {handoff:.2f}/255; loop seam {restart:.2f}/255", flush=True)
            if max(handoff, restart) > 5:
                raise ValueError(f"Unexpected motion handoff for {model}")

        width, height = (260, 272) if model.startswith("max") else (320, 248)
        metadata = args.output / f"local-{model}-frames.json"
        if args.success_grids_only:
            counts = json.loads(metadata.read_text(encoding="utf-8"))
            if (counts.get("width") != width or counts.get("height") != height
                    or not isinstance(counts.get("intro"), int) or not isinstance(counts.get("loop"), int)):
                raise ValueError(f"Missing or incompatible existing frame metadata: {metadata.name}")
        else:
            counts = {"width": width, "height": height}
            for part in ("intro", "loop"):
                stem = f"local-{model}-{part}"
                counts[part] = encode_grid(args.source / f"{stem}.webm", args.output / f"{stem}-grid.webp", width, height)
        if model in successes:
            stem = f"local-{model}-success"
            counts["success"] = encode_grid(args.source / f"{stem}.webm", args.output / f"{stem}-grid.webp", width, height, transparent_tail=True)
        metadata.write_text(json.dumps(counts, separators=(",", ":")) + "\n", encoding="utf-8")




if __name__ == "__main__":
    main()
