"""Inspect or compare complete Custom Transparency attribute values."""

import argparse
import re
import struct
import sys
from itertools import zip_longest
from pathlib import Path

from transparency_trace import MAX_VALUE, display, profile


def device_address(value):
    if re.fullmatch(r"[0-9a-fA-F]{12}|(?:[0-9a-fA-F]{2}:){5}[0-9a-fA-F]{2}", value):
        address = int(value.replace(":", ""), 16)
        if address:
            return address
    raise argparse.ArgumentTypeError("expected the exact 12-digit Bluetooth address of the paired AirPods")


def decode_reply(reply):
    if not reply:
        raise OSError("Parity Bluetooth closed the pipe without a reply. This build may predate the profile reader.")
    if len(reply) < 5 or reply[0] != 0x28:
        raise ValueError("Parity Bluetooth sent an invalid profile reply.")
    status, = struct.unpack_from("<I", reply, 1)
    payload = reply[5:]
    if status:
        detail = "".join(ch if ch.isprintable() else " " for ch in payload.decode("utf-8", "replace")).strip()
        raise OSError(f"Parity Bluetooth profile read failed (Windows status {status})" + (f". {detail}" if detail else "."))
    return payload


def read_device_profile(address):
    if sys.platform != "win32":
        raise OSError("Reading from the Parity Bluetooth service requires Windows.")
    from windows_service_pipe import exchange

    request = struct.pack("<2sQ", b"HT", address)
    try:
        reply = exchange("Parity.Bluetooth.Aap", "ParityBluetoothService", request, 5 + MAX_VALUE)
    except OSError as exc:
        if getattr(exc, "winerror", None) in (109, 232, 233):  # Pipe closed by the service.
            reply = b""
        elif getattr(exc, "winerror", None) == 2:
            raise OSError("The Parity Bluetooth service pipe is unavailable.") from exc
        else:
            raise
    return decode_reply(reply)


def load_profile(path):
    try:
        raw = bytes.fromhex(path.read_text(encoding="ascii"))
    except ValueError as exc:
        raise ValueError(f"{path}: expected hexadecimal attribute value bytes") from exc
    values = profile(raw)
    if values is None:
        raise ValueError(f"{path}: unrecognized Custom Transparency profile ({len(raw)} bytes)")
    return raw, values


def report_comparison(label, baseline, snapshot):
    before, old_values = baseline
    after, new_values = snapshot
    if before == after:
        print(f"{label} matches baseline byte for byte.")
        return True

    print(f"{label} differs from baseline.")
    if len(before) != len(after):
        print(f"  Profile size: {len(before)} -> {len(after)} bytes")
    for name in old_values | new_values:
        old, new = old_values.get(name), new_values.get(name)
        if old != new:
            old_text = "absent" if old is None else display(old)
            new_text = "absent" if new is None else display(new)
            if old_text == new_text:
                old_text, new_text = repr(old), repr(new)
            print(f"  {name}: {old_text} -> {new_text}")
    if before[4:36] != after[4:36] or before[52:84] != after[52:84]:
        print("  EQ data changed.")
    offsets = [str(i) for i, (old, new) in enumerate(zip_longest(before, after)) if old != new]
    print(f"  Changed byte offsets (zero-based): {', '.join(offsets)}")
    return False


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    source = parser.add_mutually_exclusive_group(required=True)
    source.add_argument("value_hex", metavar="VALUE_HEX", nargs="?",
                        help="hex value bytes after ATT reassembly, without response opcodes or headers")
    source.add_argument("--device", type=device_address, metavar="ADDRESS",
                        help="read the profile from one explicitly selected connected pair through Parity Bluetooth")
    source.add_argument("--compare", nargs=2, type=Path, metavar=("BASELINE", "CHANGED"),
                        help="compare two local files containing complete hexadecimal attribute values")
    parser.add_argument("--restored", type=Path, metavar="RESTORED",
                        help="with --compare, require a third hexadecimal value to match the baseline byte for byte")
    args = parser.parse_args()

    if args.restored is not None and args.compare is None:
        parser.error("--restored requires --compare")
    if args.compare is not None:
        try:
            baseline, changed = (load_profile(path) for path in args.compare)
            restored = load_profile(args.restored) if args.restored is not None else None
        except (OSError, ValueError) as exc:
            parser.error(str(exc))
        report_comparison("Changed profile", baseline, changed)
        if restored is not None:
            return int(not report_comparison("Restored profile", baseline, restored))
        return 0
    if args.device is not None:
        try:
            raw = read_device_profile(args.device)
        except (OSError, ValueError) as exc:
            parser.exit(1, f"{exc}\n")
    else:
        try:
            raw = bytes.fromhex(args.value_hex)
        except ValueError:
            parser.error("expected hexadecimal attribute value bytes")

    values = profile(raw)
    if values is None:
        parser.error(f"unrecognized Custom Transparency profile ({len(raw)} bytes)")

    print(f"Compatible Custom Transparency profile ({len(raw)} bytes)")
    for name, value in values.items():
        print(f"  {name}: {display(value)}")


if __name__ == "__main__":
    sys.exit(main())
