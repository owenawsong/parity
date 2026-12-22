"""Synthetic PacketLogger fixtures only. Values and stimulus labels are invented."""

import hashlib
import json
import struct
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

from test_airpods_trace import ACCEPT, REQUEST, TOOLS, acl, archive_bytes, l2


PREFIX = bytes.fromhex("04 00 04 00 21 00")
START = PREFIX + bytes.fromhex("01 01 00 00")
ACK = PREFIX + bytes.fromhex("01 02 02 00 00 00")


def block(confidence, coherence, inputs):
    return [confidence, coherence, 8, 9, *inputs, *range(15)]


AMBIENT = block(99, 0, (90, 91, 92))
LEFT = block(17, 0.5, (1.25, 2.5, 3.75))
RIGHT = block(31, 0.75, (-6, 1, 4))


def result(right, left):
    return PREFIX + bytes.fromhex("01 03 b2 00 00 00") + struct.pack("<44f", *right, *left)


def exchange(time, response):
    return [(2, time, 0x50, START), (3, time + 1, 0x41, ACK), (3, time + 6, 0x41, response)]


def recording(frames, with_setup=True):
    setup = [(2, 0, 1, REQUEST), (3, 0, 1, ACCEPT)] if with_setup else []
    records = []
    for direction, seconds, cid, body in [*setup, *frames]:
        data = bytes([direction]) + acl(l2(cid, body))
        records.append(struct.pack(">III", 8 + len(data), 1000 + seconds, 0) + data)
    return b"".join(records)


class SealMeasurementTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.path = Path(directory.name) / "synthetic.pklg"
        self.left = exchange(1, result(AMBIENT, LEFT))
        self.right = exchange(17, result(RIGHT, AMBIENT))

    def cli(self, *args):
        return subprocess.run([sys.executable, str(TOOLS / "inspect-seal-trace.py"), str(self.path), *args],
                              capture_output=True, text=True)

    def read_run(self, frames, selection="1:1:1:2", model="pro2", setup=True):
        self.path.write_bytes(recording(frames, setup))
        args = ["--seal-run", selection]
        if model:
            args.extend(("--model", model))
        call = self.cli(*args)
        self.assertEqual(call.returncode, 0, call.stderr)
        return json.loads(call.stdout)

    def no_result(self, report):
        self.assertEqual(report["status"], "no_result")
        self.assertNotIn("ears", report)
        self.assertTrue(report["reason"])

    def test_selected_side_values_and_provenance(self):
        report = self.read_run(self.left + self.right)
        self.assertEqual(report["status"], "decoded")
        left, right = report["ears"]["left"], report["ears"]["right"]
        self.assertEqual((left["confidence"], left["coherence"], left["seal_inputs"]), (17, .5, [1.25, 2.5, 3.75]))
        self.assertEqual((right["confidence"], right["coherence"], right["seal_inputs"]), (31, .75, [-6, 1, 4]))
        self.assertEqual(left["frame_sha256"], hashlib.sha256(result(AMBIENT, LEFT)).hexdigest())
        self.assertEqual((right["arm_s"], right["ack_s"], right["result_s"]), (17, 18, 23))
        self.assertEqual((report["model_source"], report["stimulus_side_source"]), ("operator", "operator"))
        # Physical routing evidence, rather than arm parity, determines the selected block.
        reversed_ears = exchange(1, result(RIGHT, AMBIENT)) + exchange(17, result(AMBIENT, LEFT))
        self.assertEqual(self.read_run(reversed_ears, "1:1:2:1")["ears"]["left"]["confidence"], 17)

    def test_unsupported_models_and_missing_labels(self):
        for model in ("pro3", "unknown", None):
            self.no_result(self.read_run(self.left + self.right, model=model))
        self.no_result(self.read_run(self.left + self.right, selection="1:2:1:2"))
        self.no_result(self.read_run(self.left + self.right, selection="1:1:1:3"))
        self.assertEqual(self.cli("--seal-run", "1:1:1:1").returncode, 2)

    def test_records_fail_closed(self):
        good = result(RIGHT, AMBIENT)
        for bad in (good[:-1], good + b"\0", good[:8] + b"\0\0" + good[10:],
                    good[:10] + b"\1\0" + good[12:], PREFIX + bytes.fromhex("01 04 00 00"),
                    result(block(10, 0, (1, 2, 3)), AMBIENT),
                    result(block(float("nan"), 1, (1, 2, 3)), AMBIENT),
                    result(block(10, 1, (float("inf"), 2, 3)), AMBIENT)):
            with self.subTest(packet=bad[:12]):
                self.no_result(self.read_run(self.left + exchange(17, bad)))

    def test_incomplete_duplicate_wrong_direction_and_stale_responses(self):
        for frames in (self.left, self.left + self.right[:-1], self.left + self.right[::2],
                       self.left + self.right + [self.right[-1]],
                       self.left + self.right[:1] + [(3, 18, 0x41, ACK[:-1] + b"\1")] + self.right[2:],
                       self.left + self.right[:2] + [(2, 23, 0x50, result(RIGHT, AMBIENT))],
                       self.left + self.right[:2] + [(3, 33, 0x41, result(RIGHT, AMBIENT))],
                       self.left + exchange(4, result(RIGHT, AMBIENT)),
                       self.left[:2] + exchange(3, result(RIGHT, AMBIENT))):
            with self.subTest(frames=len(frames)):
                self.no_result(self.read_run(frames))
        self.no_result(self.read_run(self.left + self.right, setup=False))

    def test_inventory_and_archive_trace_isolation(self):
        self.path = self.path.with_suffix(".tar.gz")
        self.path.write_bytes(archive_bytes([("left.pklg", recording(self.left)), ("right.pklg", recording(self.right))]))
        entries = [json.loads(line) for line in self.cli("--seal-passes").stdout.splitlines()]
        self.assertEqual([(e["trace"], e["arm"], e["exchange"]) for e in entries],
                         [(1, 1, "complete"), (2, 1, "complete")])
        self.no_result(json.loads(self.cli("--seal-run", "1:1:1:2", "--model", "pro2").stdout))


if __name__ == "__main__":
    unittest.main()
