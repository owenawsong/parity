"""Decode Custom Transparency or Hearing Aid exchanges on the AirPods Classic ATT bearer.

The handle and float layout are documented by LibrePods in ATTManager.kt and
Transparency.kt. Require Classic ATT and AAP on the same connection before
reporting a profile. EQ and extension bytes stay intact during comparisons.
"""
import math
import struct
from uuid import UUID
from dataclasses import dataclass, field

from airpods_trace import ClassicChannels

PROFILE = 0x0018
HEARING = 0x002a
PROFILE_TYPE = "d5621cc1-f7ab-45db-9403-9eaf744d5390"
CCCD_TYPES = {"2902", "00002902-0000-1000-8000-00805f9b34fb"}
NAMES = {PROFILE: "transparency", HEARING: "hearing aid"}
MAX_VALUE = 512  # ATT attribute value size limit.
REQUESTS = {2, 4, 6, 8, 10, 12, 14, 16, 18, 22, 24, 32}


def u16(data, offset=0):
    return int.from_bytes(data[offset:offset + 2], "little")


def discovery_attributes(request, bounds, response, target):
    # ATT Find Information encodes a format, not the entry width used by
    # Read By Type and Read By Group Type. Validate every entry before use.
    if len(response) < 2:
        return []
    if request == 0x04:
        width = {1: 4, 2: 18}.get(response[0])
    else:
        widths = (7, 21) if request == 0x08 else (6, 20)
        width = response[0] if response[0] in widths else None
    if not width or (len(response) - 1) % width:
        return []
    start, end = u16(bounds), u16(bounds, 2)
    matches = []
    previous = 0
    for i in range(1, len(response), width):
        entry = response[i:i + width]
        handle = u16(entry)
        if not start <= handle <= end or handle <= previous:
            return []
        previous = handle
        if request == 0x04:
            if handle not in (target, target + 1):
                continue
            label = "value" if handle == target else "descriptor"
            value = entry[2:]
        elif request == 0x08:
            if u16(entry, 3) <= handle:
                return []
            if u16(entry, 3) != target:
                continue
            label, value = "characteristic", entry[5:]
        else:
            last = u16(entry, 2)
            if last < handle:
                return []
            if not handle <= target <= last:
                continue
            label, value = "primary service", entry[4:]
            previous = last
        identifier = f"{u16(value):04x}" if len(value) == 2 else str(UUID(bytes=value[::-1]))
        matches.append((label, identifier))
    return matches


def profile(raw, target=PROFILE):
    # LibrePods HearingAid.kt and OpenAirCare hearing.rs describe a distinct
    # prefix on the 104-byte Hearing Aid record. It is never an enabled flag.
    if target == HEARING:
        if len(raw) != 104 or raw[:4] not in (b"\x02\x00\x60\0", b"\x02\x02\x60\0", b"\x02\x02\x64\0"):
            return None
    elif target != PROFILE or len(raw) not in (100, 104):
        return None
    v = struct.unpack_from(f"<{len(raw) // 4 - 1}f", raw, 4)
    if not all(map(math.isfinite, v)) or any(v[i] not in (0, 1) for i in (10, 22)):
        return None
    values = {}
    if target == PROFILE:
        enabled, = struct.unpack_from("<f", raw)
        if enabled not in (0, 1):
            return None
        values["enabled"] = bool(enabled)
    values.update({
        "amplification L/R": (v[8], v[20]),
        "tone L/R": (v[9], v[21]),
        "conversation boost L/R": (bool(v[10]), bool(v[22])),
        "ambient reduction L/R": (v[11], v[23]),
    })
    if len(v) == 25:
        values["own voice"] = v[24]
    return values


def display(value):
    if isinstance(value, tuple):
        return "/".join(display(part) for part in value)
    if isinstance(value, bool):
        return "on" if value else "off"
    return format(value, ".5g")


def configuration_line(target, when, source, value):
    flags = u16(value)
    if len(value) != 2 or flags > 3:
        state = f"unrecognized configuration (length {len(value)})"
    else:
        state = f"notify={display(bool(flags & 1))}, indicate={display(bool(flags & 2))}"
    return f"{when:.3f}s  {NAMES[target]}: notification descriptor {source}; {state}"


@dataclass
class Bearer:
    target: int = PROFILE
    request: tuple | None = None
    reading: bytearray | None = None
    read_time: float = 0
    read_superseded: bool = False
    prepared: bytearray = field(default_factory=bytearray)
    prepare_valid: bool = True
    last_device: bytes | None = None
    last_write: bytes | None = None
    conflicting_type: bool = False
    conflicting_descriptor: bool = False

    @property
    def cccd(self):
        # Both descriptors follow their value handle in LibrePods' ATTManager.
        return self.target + 1

    def discover(self, when, request, bounds, response):
        lines = []
        for label, identifier in discovery_attributes(request, bounds, response, self.target):
            handle = self.target
            note = ""
            if label == "descriptor":
                handle = self.cccd
                self.conflicting_descriptor = identifier not in CCCD_TYPES
                if self.conflicting_descriptor:
                    note = "; unexpected descriptor type"
                else:
                    label = "notification descriptor"
            elif label != "primary service" and self.target == PROFILE:
                # Traces with cached discovery may have no UUIDs. A conflicting
                # UUID *in* a trace is affirmative evidence against the mapping.
                self.conflicting_type = identifier != PROFILE_TYPE
                if self.conflicting_type:
                    note = "; UUID mismatch, ignoring profile values"
                    self.last_device = self.last_write = None
                    self.prepared.clear()
                    self.prepare_valid = True
            lines.append(f"{when:.3f}s  {NAMES[self.target]}: discovered {label} UUID {identifier} covering handle 0x{handle:04x}{note}")
        return lines

    def report(self, when, source, raw, from_device, *, superseded=False):
        if self.conflicting_type:
            return []
        raw = bytes(raw)
        values = profile(raw, self.target)
        if values is None:
            if not from_device:
                self.last_write = None
            return [f"{when:.3f}s  {NAMES[self.target]}: {source}, unrecognized profile ({len(raw)} bytes)"]
        # A complete short read may be reported after a newer notification, since the
        # next request establishes whether the host will read a continuation.
        current = self.last_device is not None and not superseded
        previous = profile(self.last_device, self.target) if current else {}
        parts = []
        for name, value in values.items():
            if name not in previous:
                parts.append(f"{name}={display(value)}")
            elif previous[name] != value:
                parts.append(f"{name} {display(previous[name])} -> {display(value)}")
        if current:
            old = self.last_device
            if old[4:36] != raw[4:36] or old[52:84] != raw[52:84]:
                parts.append("audiogram data changed" if self.target == HEARING else "EQ data changed")
            if self.target == HEARING and old[:4] != raw[:4]:
                parts.append("header changed")
            if len(old) != len(raw):
                parts.append(f"profile size {len(old)} -> {len(raw)}")
        if from_device:
            if not superseded:
                self.last_device = raw
                if source != "device read" and self.reading is not None:
                    self.read_superseded = True
            if source == "device read" and self.last_write is not None:
                if self.target == HEARING and self.last_write[:4] != raw[:4] and self.last_write[4:] == raw[4:]:
                    parts.append("payload matches preceding write, header differs")
                else:
                    parts.append("matches preceding write" if self.last_write == raw else "differs from preceding write")
                self.last_write = None
        else:
            self.last_write = raw
        return [f"{when:.3f}s  {NAMES[self.target]}: {source}; " + (", ".join(parts) or "unchanged")]

    def finish_read(self):
        out = []
        if self.reading is not None and self.request is None:
            out = self.report(self.read_time, "device read", self.reading, True, superseded=self.read_superseded)
        self.reading = None
        return out

    def host(self, when, op, body):
        handle = u16(body) if len(body) >= 2 else 0
        if op == 0x52:  # Write commands have no acknowledgement.
            if handle in (self.target, self.cccd):
                lines = self.finish_read() if self.request is None else []
                if handle == self.cccd:
                    if self.conflicting_descriptor or self.conflicting_type:
                        return lines
                    return lines + [configuration_line(self.target, when, "host write command (unacknowledged)", body[2:])]
                return lines + self.report(when, "host write command (unacknowledged)", body[2:], False)
            return []
        if op not in REQUESTS:
            return []
        blob = op == 0x0c and len(body) == 4 and handle == self.target
        out = [] if blob else self.finish_read()
        self.request = None
        if op == 0x04 and len(body) == 4 and 0 < handle <= u16(body, 2):
            self.request = (op, body)
        elif op in (0x0a, 0x0c, 0x12, 0x16) and handle in (self.target, self.cccd) and (
                self.conflicting_type or handle == self.cccd and self.conflicting_descriptor):
            return out
        elif op == 0x0a and len(body) == 2 and handle in (self.target, self.cccd):
            if handle == self.target:
                self.reading = bytearray()
            self.request = (op, body)
        elif (len(body) == 6 and 0 < u16(body) <= u16(body, 2)
              and (op, u16(body, 4)) in ((0x08, 0x2803), (0x10, 0x2800))):
            self.request = (op, body)
        elif blob:
            if self.reading is not None and u16(body, 2) == len(self.reading):
                self.request = (op, body)
            else:
                self.reading = None
        elif op in (0x12, 0x16) and len(body) >= (2 if op == 0x12 else 4) and handle == self.target:
            if len(body) <= MAX_VALUE + 4:
                self.request = (op, body)
        elif op == 0x12 and handle == self.cccd and len(body) <= MAX_VALUE + 2:
            self.request = (op, body)
        elif op == 0x18 and body in (b"\x01", b"\x00"):
            if self.prepared or not self.prepare_valid:
                self.request = (op, body)
        return out

    def buds(self, when, op, body):
        if op in (0x1b, 0x1d):  # These PDUs may be interleaved with the reply to a request.
            if len(body) >= 2 and u16(body) == self.target:
                # A 100-byte read prefix could still be the start of a 104-byte value.
                kind = "device notification" if op == 0x1b else "device indication"
                return self.report(when, kind, body[2:], True)
            return []
        if self.request is None:
            return []
        req, expected = self.request
        request_handle = u16(expected)
        if op == 1 and len(body) == 4 and body[0] == req:
            handle = u16(body, 1)
            if req in (0x0a, 0x0c, 0x12, 0x16) and handle not in (0, request_handle):
                return []
            self.request = None
            if req == 0x0c and handle == self.target and body[3] in (0x07, 0x0b):
                return self.finish_read()
            if req in (0x0a, 0x0c):
                self.reading = None
            if req == 0x16:
                self.prepare_valid = False
            if req == 0x18:
                self.prepared.clear()
                self.prepare_valid = True
            if req in (0x04, 0x08, 0x10):
                return []
            label = "notification descriptor " if req in (0x0a, 0x12) and request_handle == self.cccd else ""
            return [f"{when:.3f}s  {NAMES[self.target]}: {label}ATT request 0x{req:02x} rejected (0x{body[3]:02x})"]
        if op != req + 1:
            return []
        self.request = None
        if req == 0x0a and request_handle == self.cccd:
            return [configuration_line(self.target, when, "device read", body)]
        elif req in (0x0a, 0x0c) and self.reading is not None:
            self.read_time = when
            self.read_superseded = False
            if len(self.reading) + len(body) <= MAX_VALUE:
                self.reading.extend(body)
            else:
                self.reading = None
        elif req in (0x04, 0x08, 0x10):
            return self.discover(when, req, expected, body)
        elif req == 0x12 and not body:
            if request_handle == self.cccd:
                return [configuration_line(self.target, when, "host write acknowledged", expected[2:])]
            return self.report(when, "host write acknowledged", expected[2:], False)
        elif req == 0x16:
            if body == expected and u16(body, 2) == len(self.prepared) and len(self.prepared) + len(body) - 4 <= MAX_VALUE:
                self.prepared.extend(body[4:])
            else:
                self.prepare_valid = False
        elif req == 0x18:
            out = []
            if expected == b"\x01" and not body and self.prepare_valid and self.prepared:
                out = self.report(when, "host prepared write acknowledged", self.prepared, False)
            self.prepared.clear()
            self.prepare_valid = True
            return out
        return []


class TransparencyTrace:
    def __init__(self, target=PROFILE):
        if target not in NAMES:
            raise ValueError("Unsupported hearing profile")
        self.target = target
        self.channels = ClassicChannels()
        self.bearers = {}
        self.aap_connections = set()
        self.deferred = {}
        self.deferred_count = 0

    def observe(self, direction, elapsed, connection, cid, payload):
        route = self.channels.port(direction, elapsed, connection, cid, payload)
        if not route or not payload:
            return []
        if route[0] == 0x1001 and len(payload) >= 6 and payload.startswith(b"\x04\x00\x04\x00"):
            self.aap_connections.add(connection)
            out = self.deferred.pop(connection, [])
            self.deferred_count -= len(out)
            return out
        if route[0] != 0x1f:
            return []
        key = (connection, route[1])
        if key not in self.bearers:
            self.bearers[key] = Bearer(self.target)
        bearer = self.bearers[key]
        op, body = payload[0], payload[1:]
        lines = bearer.host(elapsed, op, body) if direction == 2 else bearer.buds(elapsed, op, body)
        if connection in self.aap_connections:
            return lines
        if lines:
            # Initial profile reads can precede AAP setup. Another GATT device
            # can use handle 0x18 for an entirely unrelated characteristic.
            self.deferred_count += len(lines)
            if self.deferred_count > 25000:
                raise ValueError("Too many unverified ATT events in one trace")
            self.deferred.setdefault(connection, []).extend(lines)
        return []

    def finish(self):
        return [line for (connection, _), bearer in self.bearers.items()
                if connection in self.aap_connections for line in bearer.finish_read()]
