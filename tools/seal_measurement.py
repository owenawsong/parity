"""Offline inspection of the two-pass AirPods Pro 2 result layout."""

from __future__ import annotations

import hashlib
import json
import math
import struct
from dataclasses import dataclass

from airpods_trace import ClassicChannels, RECEIVE_ACL, SEND_ACL, iter_traces, l2cap_packets


SEAL_PREFIX = bytes.fromhex("04 00 04 00 21 00")
ARM = SEAL_PREFIX + bytes.fromhex("01 01 00 00")
ACK = SEAL_PREFIX + bytes.fromhex("01 02 02 00 00 00")
RESULT = SEAL_PREFIX + bytes.fromhex("01 03 b2 00 00 00")
UPSTREAM = "https://github.com/raab-ing/librepods-windows/tree/83d57ea750cd20824b1c6d4dd67f23af24ef04cd/windows/shared"


@dataclass
class Attempt:
    trace: int
    bearer: int
    arm: int
    started: float
    ack: float | None = None
    ended: float | None = None
    packet: bytes | None = None
    error: str | None = None

    def observe(self, direction, at, packet):
        if self.error:
            return
        if at < (self.ack if self.ack is not None else self.started) or at - self.started > 15:
            self.error = "out-of-window seal frame"
        elif direction != RECEIVE_ACL or self.packet is not None:
            self.error = "unexpected or duplicate seal frame"
        elif packet == ACK and self.ack is None:
            self.ack = at
        elif self.ack is not None and len(packet) == 188 and packet.startswith(RESULT):
            self.ended = at
            self.packet = packet
        else:
            self.error = "missing acknowledgement, error or unrecognized seal frame"

    def problem(self):
        if self.error:
            return self.error
        if self.packet is None:
            return "incomplete arm/acknowledgement/result exchange"
        return None

    def location(self):
        return dict(trace=self.trace, bearer=self.bearer, arm=self.arm,
                    arm_s=self.started, ack_s=self.ack, result_s=self.ended)


def read_attempts(path):
    attempts = {}
    frame_count = 0
    for trace, stream in iter_traces(path):
        channels = ClassicChannels()
        latest = {}
        for direction, at, connection, cid, packet in l2cap_packets(stream):
            bearer = channels.port(direction, at, connection, cid, packet)
            if not bearer or bearer[0] != 0x1001 or not packet.startswith(SEAL_PREFIX):
                continue
            frame_count += 1
            if frame_count > 25000:
                raise ValueError("Seal frame limit reached; use a shorter recording")
            channel = bearer[1]
            prior = latest.get(channel)
            if direction == SEND_ACL and packet == ARM:
                number = prior.arm + 1 if prior else 1
                current = Attempt(trace, channel, number, at)
                # With no transaction ID, a delayed response could belong to either arm.
                if prior and at < (prior.ended if prior.ended is not None else prior.started):
                    current.error = "arm timestamp precedes the previous exchange"
                elif prior and prior.packet is None and at - prior.started <= 15:
                    current.error = "overlapping arms"
                latest[channel] = attempts[trace, channel, number] = current
            elif prior is not None:
                prior.observe(direction, at, packet)
    return attempts


def parse_selection(value):
    try:
        trace, channel, left, right = (int(field) for field in value.split(":"))
    except ValueError:
        raise ValueError("--seal-run expects four positive integers TRACE:BEARER:LEFT_ARM:RIGHT_ARM") from None
    if min(trace, channel, left, right) < 1 or left == right:
        raise ValueError("Select a positive trace, bearer and two distinct arm numbers")
    return trace, channel, left, right


def measurements(attempts, selection, model):
    trace, channel, left, right = selection
    report = dict(status="no_result", model=model, model_source="operator" if model != "unknown" else "unknown",
                  trace=trace, bearer=channel, left_arm=left, right_arm=right, decoder_source=UPSTREAM)
    if model != "pro2":
        return dict(report, reason="decoder requires a confirmed AirPods Pro 2 model")
    if abs(left - right) != 1:
        return dict(report, reason="only two consecutive, independently labeled passes are supported")
    ears = {}
    for side, arm, block in (("left", left, 22), ("right", right, 0)):
        attempt = attempts.get((trace, channel, arm))
        problem = attempt.problem() if attempt else "selected arm absent"
        if problem:
            return dict(report, reason=f"{side}: {problem}")
        fields = struct.unpack_from("<44f", attempt.packet, 12)
        if not all(math.isfinite(field) for field in fields):
            return dict(report, reason=f"{side}: non-finite result record")
        if fields[block + 1] < 0.1:
            return dict(report, reason=f"{side}: no usable stimulus by upstream coherence check")
        ears[side] = dict(**attempt.location(), frame_sha256=hashlib.sha256(attempt.packet).hexdigest(),
                         confidence=fields[block], coherence=fields[block + 1],
                         seal_inputs=list(fields[block + 4:block + 7]))
    return dict(report, status="decoded", stimulus_side_source="operator", ears=ears)


def inspect_measurements(path, run, model):
    selection = parse_selection(run) if run is not None else None
    attempts = read_attempts(path)
    if selection is not None:
        print(json.dumps(measurements(attempts, selection, model), indent=2, allow_nan=False))
        return
    if not attempts:
        print("No seal arms on a confirmed AirPods channel.")
    for attempt in attempts.values():
        print(json.dumps(dict(**attempt.location(), exchange=attempt.problem() or "complete")))
