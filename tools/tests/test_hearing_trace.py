"""Synthetic ATT packets only. No Bluetooth device or service is opened."""

import struct
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

from test_airpods_trace import ACCEPT, REQUEST, TOOLS, acl, l2, record
from transparency_trace import HEARING, profile


def hearing_record(header="02 02 60 00", amp=.125, private=35.25):
    raw = bytearray(104)
    raw[:4] = bytes.fromhex(header)
    struct.pack_into("<f", raw, 4, private)
    struct.pack_into("<4f", raw, 36, amp, -.5, 1, .75)
    struct.pack_into("<f", raw, 52, 59.125)
    struct.pack_into("<5f", raw, 84, -.25, .5, 0, .25, -.125)
    return bytes(raw)


class HearingCaptureTests(unittest.TestCase):
    def inspect(self, packets, features="hearing", identified=True):
        frames = [(2, 1, bytes.fromhex("02 02 0400 1f00 4200")),
                  (3, 1, bytes.fromhex("03 02 0800 5200 4200 0000 0000"))]
        if identified:
            frames.extend([(2, 1, REQUEST), (3, 1, ACCEPT), (2, 0x50, bytes.fromhex("040004000600"))])
        frames.extend((side, 0x52 if side == 2 else 0x42, data) for side, data in packets)
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "hearing.pklg"
            path.write_bytes(b"".join(record(side, acl(l2(cid, data)), millis=i)
                                      for i, (side, cid, data) in enumerate(frames)))
            result = subprocess.run([sys.executable, str(TOOLS / "inspect-seal-trace.py"), str(path),
                                     "--features", features], capture_output=True, text=True, check=False)
        self.assertEqual(0, result.returncode, result.stderr)
        return result.stdout

    def test_opt_in_only_on_identified_airpods_and_expected_handle(self):
        packets = [(3, b"\x1b\x2a\0" + hearing_record("02 00 60 00"))]
        self.assertFalse(self.inspect(packets, "both"))
        self.assertFalse(self.inspect(packets, "transparency"))
        self.assertFalse(self.inspect(packets, identified=False))
        self.assertFalse(self.inspect([(3, b"\x1b\x18\0" + hearing_record())]))
        output = self.inspect(packets)
        self.assertIn("hearing aid: device notification", output)
        self.assertIn("amplification L/R=0.125/-0.25", output)
        self.assertIn("tone L/R=-0.5/0.5", output)
        self.assertIn("conversation boost L/R=on/off", output)
        self.assertIn("ambient reduction L/R=0.75/0.25", output)
        self.assertIn("own voice=-0.125", output)
        for hidden in ("enabled", "35.25", "59.125"):
            self.assertNotIn(hidden, output)

    def test_ack_and_readback_distinguish_header_from_actual_payload_change(self):
        for amp, comparison in ((.125, "payload matches preceding write, header differs"),
                                (0, "differs from preceding write")):
            with self.subTest(amp=amp):
                raw = hearing_record(amp=amp)
                output = self.inspect([
                    (2, b"\x12\x2a\0" + hearing_record("02 02 64 00")), (3, b"\x13"),
                    (2, b"\x0a\x2a\0"), (3, b"\x0b" + raw[:60]),
                    (2, b"\x0c\x2a\0\x3c\0"), (3, b"\x0d" + raw[60:]),
                ])
                self.assertIn("host write acknowledged", output)
                self.assertIn(f"device read; amplification L/R={amp}/-0.25", output)
                self.assertIn(comparison, output)

    def test_discovery_descriptor_and_rejected_read(self):
        output = self.inspect([
            (2, bytes.fromhex("08 1200 2b00 0328")), (3, bytes.fromhex("09 07 2900 12 2a00 1234")),
            (2, bytes.fromhex("0a 2b00")), (3, bytes.fromhex("0b 0100")),
            (2, bytes.fromhex("0a 2a00")), (3, bytes.fromhex("01 0a 2a00 0e")),
        ])
        self.assertIn("characteristic UUID 3412 covering handle 0x002a", output)
        self.assertIn("notification descriptor device read; notify=on", output)
        self.assertIn("ATT request 0x0a rejected (0x0e)", output)

    def test_invalid_header_length_or_fields_are_never_decoded(self):
        raw = hearing_record()
        self.assertIsNone(profile(raw))
        for malformed in (raw[:100], raw + b"\0", hearing_record("00 00 80 3f"),
                          hearing_record("02 03 60 00"), hearing_record(private=float("inf"))):
            self.assertIsNone(profile(malformed, HEARING))


if __name__ == "__main__":
    unittest.main()
