import importlib.util
import struct
import subprocess
import sys
import unittest
from pathlib import Path
from tempfile import TemporaryDirectory
from types import SimpleNamespace
from unittest.mock import Mock, patch

TOOLS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(TOOLS))
from transparency_trace import TransparencyTrace


TARGET = b"\x18\x00"
# Published Pro 3 value type, ATT little-endian order. No user profile data.
TRANSPARENCY_TYPE = bytes.fromhex("90534d74af9e0394db45abf7c11c62d5")


def settings(size=104, amp=0, tone=0, eq=0, *, boost=(0, 0), own_voice=0):
    fields = [0.0] * (size // 4)
    fields[0] = 1.0
    fields[9] = fields[21] = amp
    fields[10] = fields[22] = tone
    fields[11], fields[23] = boost
    fields[14] = eq
    if size == 104:
        fields[25] = own_voice
    return struct.pack(f"<{len(fields)}f", *fields)


class TransparencyTests(unittest.TestCase):
    def setUp(self):
        self.trace = TransparencyTrace()
        self.lines = []
        self.t = 0
        self.identify()
        self.connect(31)

    def packet(self, direction, cid, data, connection=1):
        self.t += 1
        self.lines.extend(self.trace.observe(direction, self.t, connection, cid, data))

    def connect(self, psm):
        self.packet(2, 1, struct.pack("<BBHHH", 2, 9, 4, psm, 0x40))
        self.packet(3, 1, struct.pack("<BBHHHHH", 3, 9, 8, 0x41, 0x40, 0, 0))

    def identify(self, connection=1):
        self.packet(2, 1, struct.pack("<BBHHH", 2, 3, 4, 0x1001, 0x50), connection)
        self.packet(3, 1, struct.pack("<BBHHHHH", 3, 3, 8, 0x51, 0x50, 0, 0), connection)
        self.packet(3, 0x50, b"\x04\x00\x04\x00\x06\x00", connection)

    def host(self, data):
        self.packet(2, 0x41, data)

    def buds(self, data):
        self.packet(3, 0x40, data)

    def read(self, raw):
        self.host(b"\x0a" + TARGET)
        self.buds(b"\x0b" + raw[:56])
        self.host(b"\x0c" + TARGET + struct.pack("<H", 56))
        self.buds(b"\x0d" + raw[56:])

    def prepare(self, raw, echo=True):
        for offset in range(0, len(raw), 44):
            fragment = TARGET + struct.pack("<H", offset) + raw[offset:offset + 44]
            self.host(b"\x16" + fragment)
            self.buds(b"\x17" + (fragment if echo else fragment[:-1]))

    def test_acknowledged_write_then_matching_fragmented_readback(self):
        self.read(settings())
        changed = settings(amp=.25, tone=-.125)
        self.host(b"\x12" + TARGET + changed)
        self.buds(b"\x13")
        self.read(changed)
        self.lines.extend(self.trace.finish())
        self.assertEqual(3, len(self.lines))
        self.assertIn("host write acknowledged", self.lines[1])
        self.assertIn("amplification L/R 0/0 -> 0.25/0.25", self.lines[1])
        self.assertIn("tone L/R 0/0 -> -0.125/-0.125", self.lines[1])
        self.assertIn("matches preceding write", self.lines[2])

    def test_notification_does_not_end_a_fragmented_read_at_100_bytes(self):
        raw = settings(own_voice=-.5)
        self.host(b"\x0a" + TARGET)
        self.buds(b"\x0b" + raw[:100])
        self.buds(b"\x1b" + TARGET + raw[:98])  # Notification value limited by the bearer MTU.
        self.host(b"\x0c" + TARGET + struct.pack("<H", 100))
        self.buds(b"\x0d" + raw[100:])
        self.lines.extend(self.trace.finish())

        self.assertEqual(2, len(self.lines))
        self.assertIn("device notification, unrecognized profile (98 bytes)", self.lines[0])
        self.assertIn("device read;", self.lines[1])
        self.assertIn("own voice=-0.5", self.lines[1])

    def test_late_read_report_does_not_replace_a_newer_notification(self):
        self.host(b"\x0a" + TARGET)
        self.buds(b"\x0b" + settings(100, boost=(1, 0)))
        updated = settings(100, amp=.5)
        self.t -= 1  # The capture records both packets with the same timestamp.
        self.buds(b"\x1b" + TARGET + updated)
        self.host(b"\x12" + TARGET + updated)
        self.buds(b"\x13")

        self.assertEqual(3, len(self.lines))
        self.assertIn("host write acknowledged; unchanged", self.lines[-1])

    def test_notification_descriptor_reports_only_the_matching_read_or_acknowledgment(self):
        changed = settings(104, boost=(1, 1))
        self.host(b"\x12" + TARGET + changed)
        self.buds(b"\x13")
        self.host(bytes.fromhex("0a 1900"))
        self.buds(bytes.fromhex("0b 0000"))
        self.host(bytes.fromhex("12 1900 0100"))
        self.buds(bytes.fromhex("01 12 1b00 03"))  # Error names a different attribute.
        self.assertEqual(2, len(self.lines))
        self.buds(b"\x13")
        self.buds(b"\x1b" + TARGET + changed)
        self.host(bytes.fromhex("52 1900 0000"))
        self.read(changed)
        self.lines.extend(self.trace.finish())

        self.assertEqual(6, len(self.lines))
        self.assertIn("notification descriptor device read; notify=off, indicate=off", self.lines[1])
        self.assertIn("notification descriptor host write acknowledged; notify=on, indicate=off", self.lines[2])
        self.assertIn("device notification;", self.lines[3])
        self.assertIn("notification descriptor host write command (unacknowledged); notify=off", self.lines[4])
        self.assertIn("device read; matches preceding write", self.lines[5])

    def test_invalid_descriptor_configuration_and_rejection_remain_distinct(self):
        self.host(bytes.fromhex("12 1900 01"))
        self.buds(b"\x13")
        self.host(bytes.fromhex("0a 1900"))
        self.buds(bytes.fromhex("01 0a 1900 0e"))
        self.assertEqual(2, len(self.lines))
        self.assertIn("host write acknowledged; unrecognized configuration (length 1)", self.lines[0])
        self.assertIn("notification descriptor ATT request 0x0a rejected (0x0e)", self.lines[1])

    def test_unacknowledged_command_differs_from_subsequent_read(self):
        self.read(settings(100))
        self.host(b"\x52" + TARGET + settings(100, eq=99.125))
        self.read(settings(100))
        self.lines.extend(self.trace.finish())
        self.assertEqual(3, len(self.lines))
        self.assertIn("unacknowledged", self.lines[1])
        self.assertIn("EQ data changed", self.lines[1])
        self.assertNotIn("99.125", " ".join(self.lines))
        self.assertIn("differs from preceding write", self.lines[2])

    def test_echoed_long_write_requires_successful_execution(self):
        self.prepare(settings())
        self.host(b"\x18\x00")  # Cancel.
        self.buds(b"\x19")
        self.prepare(settings(), echo=False)
        self.host(b"\x18\x01")
        self.buds(b"\x19")
        self.assertFalse(self.lines)
        self.prepare(settings(100))
        self.host(b"\x18\x01")
        self.assertFalse(self.lines)
        self.buds(b"\x19")
        self.assertIn("prepared write acknowledged", self.lines[0])

    def test_unrelated_channels_handles_and_unfinished_reads(self):
        self.host(b"\x0a\x42\x00")
        self.buds(b"\x0b" + settings())
        self.packet(2, 0x41, b"\x0a" + TARGET, connection=2)
        self.packet(3, 0x40, b"\x0b" + settings(), connection=2)
        self.host(b"\x0a" + TARGET)
        self.buds(b"\x0b" + settings()[:42])
        self.host(b"\x0c" + TARGET + b"\x2b\x00")  # Gap.
        self.buds(b"\x0d" + settings()[43:])
        self.connect(0x27)  # Reuse the same CID for another service.
        self.read(settings())
        self.assertFalse(self.lines + self.trace.finish())

    def test_rejected_write_never_marked_as_readback(self):
        self.host(b"\x12" + TARGET + settings())
        self.buds(b"\x01\x12" + TARGET + b"\x03")
        self.read(settings())
        self.lines.extend(self.trace.finish())
        self.assertEqual(2, len(self.lines))
        self.assertIn("rejected", self.lines[0])
        self.assertNotIn("preceding write", self.lines[1])

    def test_unsupported_size_and_nonfinite_values_are_sanitized(self):
        self.buds(b"\x1b" + TARGET + b"private")
        self.buds(b"\x1d" + TARGET + settings(amp=float("nan")))
        self.assertEqual(2, len(self.lines))
        self.assertTrue(all("unrecognized profile" in line for line in self.lines))
        self.assertNotIn("private", " ".join(self.lines))

    def test_discovery_reports_characteristic_and_enclosing_service(self):
        self.host(bytes.fromhex("10 0100 ffff 0028"))
        self.buds(bytes.fromhex("11 06 0100 1000 0118 1100 2200 f0ff"))
        self.host(bytes.fromhex("08 1100 2200 0328"))
        self.buds(bytes.fromhex("09 15 1700 12 1800 ffeeddccbbaa99887766554433221100"))
        self.assertIn("primary service UUID fff0", self.lines[0])
        self.assertIn("characteristic UUID 00112233-4455-6677-8899-aabbccddeeff", self.lines[1])

    def test_unrelated_or_malformed_discovery_does_not_identify_profile(self):
        self.host(bytes.fromhex("08 2100 2300 0328"))
        self.buds(bytes.fromhex("09 07 1700 12 1800 1234"))
        self.host(bytes.fromhex("10 0100 ffff 0028"))
        self.buds(bytes.fromhex("11 06 1100 2200 f0ff 00"))
        self.assertFalse(self.lines)

    def test_find_information_distinguishes_identity_subscription_and_failed_value_read(self):
        self.host(bytes.fromhex("04 1800 1800"))
        self.buds(bytes.fromhex("05 02 1800") + TRANSPARENCY_TYPE)
        self.host(bytes.fromhex("04 1900 1b00"))
        self.buds(bytes.fromhex("05 01 1900 0229 1a00 0328"))
        self.host(bytes.fromhex("0a 1800"))
        self.buds(bytes.fromhex("01 0a 1800 0e"))
        self.assertEqual(3, len(self.lines))
        self.assertIn("d5621cc1-f7ab-45db-9403-9eaf744d5390", self.lines[0])
        self.assertIn("notification descriptor UUID 2902", self.lines[1])
        self.assertIn("rejected (0x0e)", self.lines[2])
        self.assertNotIn("notify=on", " ".join(self.lines))

    def test_find_information_validates_entire_response_before_identifying_an_attribute(self):
        for invalid in (
            b"\x05\x02" + TARGET + TRANSPARENCY_TYPE[:-1],
            b"\x05\x02" + TARGET + TRANSPARENCY_TYPE + b"\x00",
            bytes.fromhex("05 01 1900 0229 1800 0129"),
            bytes.fromhex("05 01 1900 0229 1900 0229"),
            bytes.fromhex("05 01 1900 0229 1a00 0328"),
            bytes.fromhex("05 03 1900 0229"),
        ):
            self.host(bytes.fromhex("04 1800 1900"))
            self.buds(invalid)
        self.buds(bytes.fromhex("05 01 1900 0229"))  # No outstanding request.
        self.assertFalse(self.lines)

    def test_conflicting_attribute_type_blocks_profile_until_identity_reestablished(self):
        self.host(bytes.fromhex("04 1800 1800"))
        self.buds(bytes.fromhex("05 02 1800") + bytes(16))
        self.read(settings(amp=.25))
        self.buds(b"\x1b" + TARGET + settings(boost=(1, 0)))
        self.assertIn("UUID mismatch", self.lines[0])
        self.assertNotIn("amplification", " ".join(self.lines))
        self.host(bytes.fromhex("08 1100 2200 0328"))
        self.buds(bytes.fromhex("09 15 1700 16 1800") + TRANSPARENCY_TYPE)
        self.read(settings(amp=.5))
        self.lines.extend(self.trace.finish())
        self.assertIn("amplification L/R=0.5/0.5", self.lines[-1])
        self.assertNotIn("0.25", " ".join(self.lines))

    def test_non_cccd_is_not_reported_as_a_subscription(self):
        self.host(bytes.fromhex("04 1900 1900"))
        self.buds(bytes.fromhex("05 01 1900 0129"))
        self.host(bytes.fromhex("52 1900 0100"))
        self.host(bytes.fromhex("0a 1900"))
        self.buds(bytes.fromhex("0b 0100"))
        self.assertEqual(1, len(self.lines))
        self.assertIn("unexpected descriptor type", self.lines[0])
        # ATT permits expansion of a 16-bit UUID into the Bluetooth base UUID.
        self.host(bytes.fromhex("04 1900 1900"))
        self.buds(bytes.fromhex("05 02 1900 fb349b5f800000800010000002290000"))
        self.host(bytes.fromhex("0a 1900"))
        self.buds(bytes.fromhex("0b 0100"))
        self.assertEqual(3, len(self.lines))
        self.assertIn("notification descriptor device read; notify=on", self.lines[-1])

    def test_generic_att_device_requires_aap_on_same_connection(self):
        self.trace = TransparencyTrace()
        self.connect(31)
        self.buds(b"\x1b" + TARGET + settings())
        self.identify(connection=7)
        self.assertFalse(self.lines + self.trace.finish())
        self.identify(connection=1)
        self.assertIn("device notification", self.lines[0])


class TransparencyProfileCliTests(unittest.TestCase):
    def inspect(self, *args):
        command = [sys.executable, str(TOOLS / "inspect-transparency-profile.py"), *args]
        return subprocess.run(command, capture_output=True, text=True, check=False)

    def compare(self, baseline, changed, restored=None):
        with TemporaryDirectory() as directory:
            snapshots = []
            for name, value in (("baseline", baseline), ("changed", changed), ("restored", restored)):
                if value is not None:
                    path = Path(directory) / f"{name}.hex"
                    path.write_text(value, encoding="ascii")
                    snapshots.append(str(path))
            if restored is not None:
                snapshots.insert(2, "--restored")
            return self.inspect("--compare", *snapshots)

    def test_compare_boost_and_verify_exact_restoration(self):
        baseline = settings()
        changed = settings(boost=(1, 1))
        result = self.compare(baseline.hex(), changed.hex("\n"), baseline.hex(" "))
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertIn("conversation boost L/R: off/off -> on/on", result.stdout)
        self.assertIn("Changed byte offsets (zero-based): 46, 47, 94, 95", result.stdout)
        self.assertIn("Restored profile matches baseline byte for byte.", result.stdout)

    def test_compare_detects_eq_and_other_byte_only_differences(self):
        baseline = settings()
        restored = settings(amp=-0.0, eq=17.25)
        result = self.compare(baseline.hex(), baseline.hex(), restored.hex())
        self.assertEqual(1, result.returncode, result.stderr)
        self.assertIn("Changed profile matches baseline byte for byte.", result.stdout)
        self.assertIn("Restored profile differs from baseline.", result.stdout)
        self.assertIn("EQ data changed.", result.stdout)
        self.assertIn("Changed byte offsets (zero-based): 39, 58, 59, 87", result.stdout)
        self.assertNotIn("17.25", result.stdout)

    def test_compare_reports_optional_own_voice_and_rejects_invalid_snapshots(self):
        baseline = settings(100).hex()
        changed = settings(own_voice=.25).hex()
        result = self.compare(baseline, changed)
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertIn("Profile size: 100 -> 104 bytes", result.stdout)
        self.assertIn("own voice: absent -> 0.25", result.stdout)
        self.assertIn("Changed byte offsets (zero-based): 100, 101, 102, 103", result.stdout)
        for invalid in ("bad hex", "0000"):
            with self.subTest(invalid=invalid):
                result = self.compare(baseline, changed, invalid)
                self.assertEqual(2, result.returncode)
                self.assertFalse(result.stdout)
                self.assertIn("restored.hex", result.stderr)

    def test_compare_and_live_device_are_mutually_exclusive(self):
        result = self.inspect("--compare", "baseline.hex", "changed.hex", "--device", "02:12:34:56:78:9a")
        self.assertEqual(2, result.returncode)
        self.assertIn("not allowed with argument", result.stderr)
        result = self.inspect(settings().hex(), "--restored", "restored.hex")
        self.assertEqual(2, result.returncode)
        self.assertIn("--restored requires --compare", result.stderr)

    def test_reads_each_ear_and_optional_extension(self):
        for size in (100, 104):
            with self.subTest(size=size):
                result = self.inspect(settings(size, amp=.25, boost=(1, 0), own_voice=-.5).hex(" "))
                self.assertEqual(0, result.returncode, result.stderr)
                self.assertIn(f"Compatible Custom Transparency profile ({size} bytes)", result.stdout)
                self.assertIn("amplification L/R: 0.25/0.25", result.stdout)
                self.assertIn("conversation boost L/R: on/off", result.stdout)
                if size == 104:
                    self.assertIn("own voice: -0.5", result.stdout)
                else:
                    self.assertNotIn("own voice", result.stdout)

    def test_rejects_unassembled_and_unrecognized_input(self):
        raw = settings()
        for value, message in (
            ("not hex", "expected hexadecimal attribute value bytes"),
            (raw[:22].hex(), "unrecognized Custom Transparency profile (22 bytes)"),
            ((b"\x0b" + raw).hex(), "unrecognized Custom Transparency profile (105 bytes)"),
            (settings(boost=(.5, 1)).hex(), "unrecognized Custom Transparency profile (104 bytes)"),
        ):
            with self.subTest(message=message):
                result = self.inspect(value)
                self.assertEqual(2, result.returncode)
                self.assertFalse(result.stdout)
                self.assertIn(message, result.stderr)

    def test_device_mode_requires_an_exact_address_and_excludes_hex(self):
        command = [sys.executable, str(TOOLS / "inspect-transparency-profile.py")]
        for args, message in (
            (["--device", "AirPods"], "expected the exact 12-digit Bluetooth address"),
            (["--device", "000000000000"], "expected the exact 12-digit Bluetooth address"),
            (["--device", "02:12:34:56:78:9a", "0000"], "not allowed with argument"),
        ):
            with self.subTest(args=args):
                result = subprocess.run(command + args, capture_output=True, text=True, check=False)
                self.assertEqual(2, result.returncode)
                self.assertIn(message, result.stderr)

    def test_device_pipe_contract(self):
        spec = importlib.util.spec_from_file_location("profile_cli", TOOLS / "inspect-transparency-profile.py")
        cli = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(cli)
        raw = settings()
        exchange = Mock(return_value=b"\x28\0\0\0\0" + raw)
        transport = SimpleNamespace(exchange=exchange)
        with patch.object(sys, "platform", "win32"), patch.dict(sys.modules, windows_service_pipe=transport):
            address = cli.device_address("02:12:34:56:78:9a")
            self.assertEqual(raw, cli.read_device_profile(address))
            exchange.assert_called_once_with(
                "Parity.Bluetooth.Aap", "ParityBluetoothService", b"HT\x9a\x78\x56\x34\x12\x02\0\0", 517)

            exchange.return_value = b""
            with self.assertRaisesRegex(OSError, "closed the pipe without a reply"):
                cli.read_device_profile(address)

            exchange.return_value = b"\x28" + struct.pack("<I", 1167) + b"Disconnected.\x1b"
            with self.assertRaisesRegex(OSError, r"Windows status 1167\)\. Disconnected\.$"):
                cli.read_device_profile(address)

            exchange.return_value = b"\x02\0\0\0\0"
            with self.assertRaisesRegex(ValueError, "invalid profile reply"):
                cli.read_device_profile(address)


if __name__ == "__main__":
    unittest.main()
