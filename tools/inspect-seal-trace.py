"""Inspect a local iPad Bluetooth trace or a sysdiagnose archive.

    python tools/inspect-seal-trace.py --features both recording.tar.gz

Use --seal-passes to index attempts or --seal-run to extract a labeled Pro 2
measurement pair. See docs/ipad-bluetooth-capture.md for the evidence required.
"""

import argparse
import sys
import tarfile
from pathlib import Path

from airpods_trace import ClassicChannels, SEND_ACL, iter_traces, l2cap_packets
from seal_measurement import SEAL_PREFIX, inspect_measurements


def seal_line(direction, elapsed, cid, payload):
    if cid < 0x40 or not payload.startswith(SEAL_PREFIX):
        return None
    data = payload[len(SEAL_PREFIX):]
    route = "host -> buds" if direction == SEND_ACL else "buds -> host"
    description = "raw"
    if direction == SEND_ACL and len(data) >= 4 and int.from_bytes(data[2:4], "little") == len(data)-4:
        setup, operation = data[:2]
        description = f"setup=0x{setup:02x} op=0x{operation:02x} data"
        data = data[4:]
    # Keep unexpected large payloads local; only short diagnostic fields are useful here.
    value = data.hex(" ") if len(data) <= 128 else f"[{len(data)} bytes omitted]"
    return f"{elapsed:.3f}s  {route}  {description}={value}"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("recording", type=Path, help="a .pklg or Apple sysdiagnose .tar.gz")
    parser.add_argument("--features", choices=("seal", "transparency", "both", "hearing"), default="seal",
                        help="both selects seal and transparency. Hearing Aid analysis requires hearing.")
    research = parser.add_mutually_exclusive_group()
    research.add_argument("--seal-passes", action="store_true", help="list recorded seal attempts and their timing")
    research.add_argument("--seal-run", metavar="TRACE:BEARER:LEFT_ARM:RIGHT_ARM",
                          help="select the two arms from one test using independent stimulus-side notes")
    parser.add_argument("--model", choices=("pro2", "pro3", "unknown"),
                        help="model confirmed by the operator for the selected exchange (default: unknown)")
    args = parser.parse_args()
    if args.model and not args.seal_run:
        parser.error("--model applies to --seal-run")
    if args.seal_passes or args.seal_run is not None:
        if args.features != "seal":
            parser.error("--seal-passes and --seal-run require --features seal")
        try:
            inspect_measurements(args.recording, args.seal_run, args.model or "unknown")
        except (OSError, EOFError, tarfile.TarError, ValueError) as error:
            parser.exit(2, f"{error}\n")
        return
    rows = seal_count = profile_count = 0

    def emit(trace_number, line):
        nonlocal rows
        rows += 1
        if rows > 25000:
            raise ValueError("Output limit reached; use a shorter Bluetooth recording")
        print(f"trace {trace_number}  {line}")

    try:
        for number, stream in iter_traces(args.recording):
            profiles = None
            channels = ClassicChannels()
            if args.features in ("transparency", "both", "hearing"):
                from transparency_trace import HEARING, PROFILE, TransparencyTrace
                profiles = TransparencyTrace(HEARING if args.features == "hearing" else PROFILE)
            for direction, at, connection, cid, payload in l2cap_packets(stream):
                if args.features in ("seal", "both"):
                    bearer = channels.port(direction, at, connection, cid, payload)
                    line = seal_line(direction, at, cid, payload) if bearer and bearer[0] == 0x1001 else None
                    if line is not None:
                        emit(number, line)
                        seal_count += 1
                if profiles is not None:
                    for line in profiles.observe(direction, at, connection, cid, payload):
                        emit(number, line)
                        profile_count += 1
            if profiles is not None:
                for line in profiles.finish():
                    emit(number, line)
                    profile_count += 1
    except (OSError, EOFError, tarfile.TarError, ValueError) as error:
        parser.exit(2, f"{error}\n")
    if args.features in ("seal", "both"):
        print(f"{seal_count} candidate acoustic seal frame(s).", file=sys.stderr)
        if not seal_count:
            print("No test exchange was identified on a confirmed AirPods channel. The trace must include the AirPods connection setup.", file=sys.stderr)
    if args.features != "seal":
        name = "Hearing Aid" if args.features == "hearing" else "Custom Transparency"
        print(f"{profile_count} {name} diagnostic line(s).", file=sys.stderr)


if __name__ == "__main__":
    main()
