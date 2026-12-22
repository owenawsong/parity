using System.Buffers.Binary;
using System.Numerics;

namespace WPods.Core;

/// <summary>Recognizes a deliberate departure from neutral and return, during a short manual test.</summary>
internal sealed class HeadMotion(bool spatial = false, bool reversePracticePitch = false)
{
    private const int GestureCalibrationSamples = 12;
    private const int GestureSampleGapMs = 8;
    // Some AirPods deliver motion at 5 Hz even after a faster stream was
    // requested. Accept two coherent reports at that cadence with BLE jitter.
    private const int SpatialCenterGapMs = 320;
    private int _count;
    private double _pitchNeutral;
    private double _yawNeutral;
    private double _pitch;
    private double _yaw;
    private double _roll;
    private string? _axis;
    private string? _lastGesture;
    private long _started;
    private long _cooldown;
    private bool _crossAxis;
    private int _direction;
    private bool _departureConfirmed;
    private long? _reverseStarted;
    private bool _reverseConfirmed;
    private int _stableSamples;
    private long _lastSample;
    private long _anchorAt;
    private long _firstOrientationAt;
    private bool _hasFusedVector;
    private bool _spatialReady;
    private int _gestures;
    private double _gestureScale = 1;
    private bool _awaitNeutral;
    private Quaternion _neutral;
    private Quaternion _attitude = Quaternion.Identity, _centerInverse = Quaternion.Identity;
    private Quaternion _filtered = Quaternion.Identity;
    private Quaternion _latestOrientation;
    private (Quaternion Attitude, long At)? _suspectOrientation;
    private Vector3 _forward;
    private Vector3 _right;
    private static readonly byte[] ReportPrefix = [4, 0, 4, 0, 0x17, 0, 0, 0, 0x10, 0];

    internal int Samples => _count;
    internal string? Gesture => _lastGesture;
    internal bool Calibrated => spatial ? _spatialReady : _stableSamples >= GestureCalibrationSamples;
    internal byte? ReportService { get; private set; }
    internal double SpatialYaw => _yaw;
    internal double SpatialPitch => _pitch;
    // Positive bank means the right ear dips toward the shoulder.
    internal double SpatialRoll => _roll;
    internal int Gestures => _gestures;
    internal long LastSample => _lastSample;
    // Only the practice display uses this correction. A nod can start in either
    // direction. The model name and the chosen report service do not set polarity.
    internal bool ReversePracticePitch { get; private set; } = reversePracticePitch;
    internal int GesturePitchUp => (int)Math.Clamp(Math.Round(ReversePracticePitch ? -_pitch : _pitch), -25, 25);
    internal int Yaw => (int)Math.Clamp(Math.Round(_yaw), -25, 25);

    internal string? Alignment { get; private set; }
    private long _alignStarted, _stepStarted, _heldFrom;
    private int _upSign;
    private double _alignCenterPitch, _alignCenterYaw;
    private Quaternion? _gestureOrientation;

    internal void AlignPractice(bool start, long now)
    {
        if (spatial || (start && !Calibrated)) return;
        Alignment = start ? "center" : null;
        _alignStarted = _stepStarted = now;
        _heldFrom = -1;
        _upSign = 0;
        _axis = null;
        _awaitNeutral = true;
    }

    // The host consumes a result once, on its UI thread. A partial attempt,
    // a sideways movement or a paused stream cannot overwrite an earlier result.
    internal bool? TakePracticeAlignment()
    {
        if (Alignment != "complete") return null;
        Alignment = "saved";
        return ReversePracticePitch = _upSign < 0;
    }

    internal void PracticeSaveFailed() => Alignment = "unsaved";

    private bool AlignSample(long now, double rawPitch, double rawYaw, bool neutral)
    {
        if (Alignment == "complete") return true;
        if (Alignment is not ("center" or "lift" or "return")) return false;
        if (now - _alignStarted > 11_000)
        {
            Alignment = "retry";
            return true;
        }
        // Shortcuts may have been active since before the user changed posture.
        // A deliberate alignment establishes today's center from still samples.
        if (Alignment == "center")
        {
            if (_heldFrom < 0 || Math.Abs(rawPitch - _alignCenterPitch) > 2 ||
                Math.Abs(rawYaw - _alignCenterYaw) > 2)
            {
                _alignCenterPitch = rawPitch;
                _alignCenterYaw = rawYaw;
                _heldFrom = now;
            }
            if (now - _heldFrom >= 280)
            {
                _pitchNeutral += _alignCenterPitch;
                _yawNeutral += _alignCenterYaw;
                _pitch = _yaw = 0;
                Alignment = "lift";
                _stepStarted = now;
                _heldFrom = -1;
            }
            return true;
        }
        bool centered = neutral && Math.Abs(rawPitch) < 4 && Math.Abs(rawYaw) < 5;
        bool lifting = Alignment == "lift";
        int sign = Math.Sign(_pitch);
        bool held = lifting ? now - _stepStarted >= 220 &&
            Math.Abs(_pitch) >= 6 && sign * rawPitch >= 6 &&
            Math.Max(Math.Abs(rawYaw), Math.Abs(_yaw)) <= Math.Max(5, Math.Abs(_pitch) * .65) : centered;
        if (!held || (lifting && _upSign != sign))
        {
            _heldFrom = -1;
            if (lifting) _upSign = sign;
            if (!held) return true;
        }
        if (_heldFrom < 0) _heldFrom = now;
        if (now - _heldFrom < 150) return true;
        Alignment = lifting ? "return" : "complete";
        _stepStarted = now;
        _heldFrom = -1;
        return true;
    }

    // SensorDataWX. The protobuf sequence number can change the envelope size.
    internal static bool IsReport(ReadOnlySpan<byte> packet) =>
        packet.Length > 60 &&
        packet[..10].SequenceEqual(ReportPrefix) &&
        (packet[10] is 0x44 or 0x45 && packet[11] == 0 || !MotionBlock(packet, out _).IsEmpty);

    private static ReadOnlySpan<byte> MotionBlock(ReadOnlySpan<byte> packet, out byte service)
    {
        service = 0;
        // The two services requested below return field 7 { 1: service, 3: bytes[58] }.
        // Locate this trailing field relative to the frame end, not to the sequence varint.
        const int blockSize = 58;
        if (packet.Length < 12 + 6 + blockSize || BinaryPrimitives.ReadUInt16LittleEndian(packet[10..]) != packet.Length - 12)
            return default;
        var field = packet[^(6 + blockSize)..];
        if (field[0] != 0x3a || field[1] != 62 || field[2] != 8 || field[3] is not (14 or 16) ||
            field[4] != 0x1a || field[5] != blockSize || field[6] != 1) return default;
        service = field[3];
        return field[6..];
    }

    internal static bool UseAlternateFirst(byte? verifiedService, bool pro3) =>
        verifiedService is 14 or 16 ? verifiedService == 16 : pro3;

    internal static byte[] Command(bool start, bool alternate) => alternate
        ? [4, 0, 4, 0, 0x17, 0, 0, 0, 0x10, 0, 0x0F, 0, 8, start ? (byte)0x73 : (byte)0x75,
            0x42, 0x0B, 8, 0x10, 0x10, 2, 0x1A, 5, 1, start ? (byte)0x40 : (byte)0, start ? (byte)0x9C : (byte)0, 0, 0]
        : start
            ? [4, 0, 4, 0, 0x17, 0, 0, 0, 0x10, 0, 0x10, 0, 8, 0xA1, 2, 0x42, 0x0B, 8, 0x0E, 0x10, 2, 0x1A, 5, 1, 0x40, 0x9C, 0, 0]
            : [4, 0, 4, 0, 0x17, 0, 0, 0, 0x10, 0, 0x11, 0, 8, 0x7E, 0x10, 2, 0x42, 0x0B, 8, 0x4E, 0x10, 2, 0x1A, 5, 1, 0, 0, 0, 0];

    internal bool Observe(ReadOnlySpan<byte> packet, long now)
    {
        if (!IsReport(packet)) return false;
        var block = MotionBlock(packet, out byte service);
        if (spatial)
        {
            if (block.IsEmpty) return false;
            const float q15 = 1f / 32768;
            var vector = new Vector3(BinaryPrimitives.ReadInt16LittleEndian(block[20..]),
                BinaryPrimitives.ReadInt16LittleEndian(block[22..]), BinaryPrimitives.ReadInt16LittleEndian(block[24..])) * q15;
            float lengthSquared = vector.LengthSquared();
            if (lengthSquared > 1.01f) return false;
            var attitude = Quaternion.Normalize(new Quaternion(vector, MathF.Sqrt(MathF.Max(0, 1 - lengthSquared))));
            ObserveOrientation(attitude, service, now);
            return true;
        }

        // Keep the established gesture sensitivities and their legacy packet path.
        var axes = block.IsEmpty ? packet[45..] : block[22..];
        int y = BinaryPrimitives.ReadInt16LittleEndian(axes);
        int z = BinaryPrimitives.ReadInt16LittleEndian(axes[2..]);
        if (!block.IsEmpty)
        {
            // q and -q describe the same pose. Fused reports transmit only the
            // vector and assume nonnegative W, so a small tilt can cross that
            // boundary and reverse all three components at once.
            int x = BinaryPrimitives.ReadInt16LittleEndian(block[20..]);
            var vector = new Vector3(x, y, z) / 32768f;
            if (vector.LengthSquared() > 1.01f) return false;
            var q = new Quaternion(vector, MathF.Sqrt(Math.Max(0, 1 - vector.LengthSquared())));
            bool restart = ReportService != service || now - _lastSample > 400;
            if (restart) _gestureOrientation = null;
            if (ReportService != null && ReportService != service)
            {
                _stableSamples = 0;
                _pitch = _yaw = 0;
                _axis = null;
                AlignPractice(false, now);
            }
            // Identity placeholders must not choose the signs of the first real pose.
            bool preFusion = _gestureOrientation == Quaternion.Identity && q.W < .7f;
            if (preFusion)
            {
                _stableSamples = 0;
                _pitch = _yaw = 0;
                _axis = null;
                _gestureOrientation = null;
                AlignPractice(false, now);
            }
            // Orient the axes once, with a physical right turn as the reference.
            // For a small rotation about world -Z, d(Y-Z)/d(angle) = (W-X)/2.
            // Choosing positive X instead reverses BOTH axes on a half-turn mount.
            // Keep following the same quaternion branch until the stream restarts.
            if (_gestureOrientation is { } previous ? Quaternion.Dot(previous, q) < 0 : q.W < q.X)
            {
                q = -q;
                y = -y;
                z = -z;
            }
            _gestureOrientation = q;
            ReportService = service;
        }
        const double scale = 90d / 32_000;
        ObserveAxes((y + z) * scale, (y - z) * scale, now);
        return true;
    }

    private void ObserveOrientation(Quaternion attitude, byte service, long now)
    {
        long elapsed = now - _lastSample;
        if (_count != 0 && elapsed < 0) return;
        if (_spatialReady && _hasFusedVector && !Coherent(_latestOrientation, attitude, elapsed))
        {
            // A single corrupted or reset pose must not pull sound across the
            // listener, including the first packet after a dropout. Require
            // two mutually coherent reports even when the old pose is stale.
            // A zero burst does not prove a sensor reset.
            if (attitude == Quaternion.Identity) return;
            var previous = _suspectOrientation;
            if (previous is not { } sample || now - sample.At is < 8 or > SpatialCenterGapMs ||
                !Coherent(sample.Attitude, attitude, now - sample.At))
            {
                if (previous is null || now - previous.Value.At >= 8)
                    _suspectOrientation = (attitude, now);
                return;
            }
        }
        _suspectOrientation = null;
        ReportService = service;
        _lastSample = now;
        _latestOrientation = attitude;
        _count++;
        if (_count == 1) _firstOrientationAt = now;
        if (!_hasFusedVector)
        {
            // The sensor can stream exact zeros while its orientation estimate starts.
            // An identity pose is also physically valid, so accept a sustained identity,
            // but check its first departure before using that departure to rotate audio.
            if (attitude == Quaternion.Identity)
            {
                if (now - _firstOrientationAt < 200)
                {
                    _neutral = attitude;
                    _anchorAt = now;
                    return;
                }
            }
            else
            {
                _hasFusedVector = true;
                if (!_spatialReady || !Coherent(Quaternion.Identity, attitude, elapsed))
                {
                    _neutral = attitude;
                    _anchorAt = now;
                    _spatialReady = false;
                    return;
                }
            }
        }
        if (!Calibrated)
        {
            // The packet contains a fused attitude. Two coherent reports establish a
            // fresh forward direction even if the listener is already turning.
            long separation = now - _anchorAt;
            if (_count == 1 || separation < 0 || separation > SpatialCenterGapMs)
            {
                _neutral = attitude;
                _anchorAt = now;
                return;
            }
            if (separation < 8) return; // Several frames can arrive in one Bluetooth delivery.
            bool coherent = Coherent(_neutral, attitude, separation);
            _neutral = attitude;
            _anchorAt = now;
            if (!coherent) return;

            _spatialReady = true;
            // Fused attitude maps the earbud into a world frame with Z up. Estimate the
            // horizontal right axis from the existing chin-up gesture (increasing qY + qZ)
            // at neutral. Pure horizontal turns are independent of this mounting estimate.
            var vector = new Vector3(_neutral.X, _neutral.Y, _neutral.Z);
            var chinUp = new Vector3(0, 1, 1);
            var right = _neutral.W * chinUp + Vector3.Cross(vector, chinUp);
            right.Z = 0;
            _right = right.LengthSquared() > .01f ? Vector3.Normalize(right) : Vector3.UnitX;
            _forward = Vector3.Cross(Vector3.UnitZ, _right);
            return;
        }

        _attitude = attitude * Quaternion.Conjugate(_neutral);
        Quaternion relative = _centerInverse * _attitude;
        // Smooth along the shortest physical arc, before choosing Euler angles.
        // The chord between nearby unit quaternions is half the rotation in
        // radians. Suppress sub-degree jitter at rest, and reduce lag as the
        // listener turns. q and -q encode the same orientation at the rear seam.
        if (Quaternion.Dot(_filtered, relative) < 0) relative = -relative;
        const double degreesPerChord = 360 / Math.PI;
        double errorSquared = (_filtered - relative).LengthSquared() * (degreesPerChord * degreesPerChord);
        // Hold sub-degree sensor noise near the 36 ms rest filter. For a
        // deliberate turn, approach a 4 ms response without extrapolating.
        double timeConstant = 4 + 32 / (1 + errorSquared * errorSquared);
        float alpha = (float)(1 - Math.Exp(-Math.Clamp(elapsed, 1L, 100L) / timeConstant));
        _filtered = Quaternion.Normalize(Quaternion.Slerp(_filtered, relative, alpha));
        Vector3 facing = Vector3.Transform(_forward, _filtered);
        Vector3 earRight = Vector3.Transform(_right, _filtered);
        double horizontal = Math.Sqrt(facing.X * facing.X + facing.Y * facing.Y);
        // Directly overhead the azimuth is undefined. Hold the previous one there.
        double yaw = horizontal < .035 ? _yaw :
            Math.Atan2(Vector3.Dot(facing, _right), Vector3.Dot(facing, _forward)) * (180 / Math.PI);
        // Resolve the ear-to-ear axis around the gaze direction. At the pole this
        // retains the last heading and obtains the remaining rotation from the ears.
        var (sin, cos) = MathF.SinCos((float)(yaw * (Math.PI / 180)));
        double pitch = Math.Atan2(facing.Z, Vector3.Dot(facing, sin * _right + cos * _forward)) * (180 / Math.PI);
        Vector3 levelUp = Vector3.Normalize(Vector3.Cross(cos * _right - sin * _forward, facing));
        Vector3 levelRight = Vector3.Cross(facing, levelUp);
        double roll = Math.Atan2(-Vector3.Dot(earRight, levelUp), Vector3.Dot(earRight, levelRight)) * (180 / Math.PI);
        // A rotation has two equivalent Euler descriptions. Following the nearer
        // one prevents a 180° yaw-and-bank flip when looking through the zenith.
        double turn = Math.IEEERemainder(yaw - _yaw, 360);
        double tilt = Math.IEEERemainder(pitch - _pitch, 360);
        double bank = Math.IEEERemainder(roll - _roll, 360);
        double altTurn = Math.IEEERemainder(turn + 180, 360);
        double altTilt = Math.IEEERemainder(180 - pitch - _pitch, 360);
        double altBank = Math.IEEERemainder(bank + 180, 360);
        if (altTurn * altTurn + altTilt * altTilt + altBank * altBank < turn * turn + tilt * tilt + bank * bank)
            (turn, tilt, bank) = (altTurn, altTilt, altBank);
        _yaw += turn;
        _pitch += tilt;
        _roll += bank;
    }

    private static bool Coherent(Quaternion from, Quaternion to, long intervalMs)
    {
        double maxTurnDegrees = Math.Min(60, 2 + .72 * Math.Max(0, intervalMs));
        return Math.Abs(Quaternion.Dot(from, to)) >= Math.Cos(maxTurnDegrees * Math.PI / 360);
    }

    internal void RecenterSpatial()
    {
        if (!spatial || !Calibrated) return;
        _centerInverse = Quaternion.Conjugate(_attitude);
        _filtered = Quaternion.Identity;
        _yaw = _pitch = _roll = 0;
    }

    internal void SetGestureSensitivity(string sensitivity)
    {
        double scale = sensitivity switch { "high" => .75, "low" => 1.4, _ => 1 };
        if (spatial || scale == _gestureScale) return;
        _gestureScale = scale;
        // Never finish a gesture begun under a previous threshold.
        _axis = null;
        _awaitNeutral = Calibrated;
    }

    internal void ResetGesture()
    {
        AlignPractice(false, 0);
        _lastGesture = _axis = null;
        _gestures = 0;
        _cooldown = 0;
        _awaitNeutral = Calibrated;
    }

    internal void ObserveAxes(double pitch, double yaw, long now)
    {
        _count++;
        if (now - _lastSample > 400)
        {
            if (Alignment is "center" or "lift" or "return" or "complete") Alignment = "retry";
            _stableSamples = 0;
            _axis = null;
            _pitch = _yaw = 0;
        }
        _lastSample = now;
        if (!Calibrated)
        {
            if (_stableSamples == 0 || Math.Abs(pitch - _pitchNeutral) > 4 || Math.Abs(yaw - _yawNeutral) > 4)
            {
                _stableSamples = 0;
                _pitchNeutral = pitch;
                _yawNeutral = yaw;
            }
            _stableSamples++;
            _pitchNeutral += (pitch - _pitchNeutral) / _stableSamples;
            _yawNeutral += (yaw - _yawNeutral) / _stableSamples;
            return;
        }

        double pitchOffset = pitch - _pitchNeutral;
        double yawOffset = yaw - _yawNeutral;
        _pitch = .5 * _pitch + .5 * pitchOffset;
        _yaw = .5 * _yaw + .5 * yawOffset;
        double vertical = Math.Abs(_pitch);
        double horizontal = Math.Abs(_yaw);
        double nodThreshold = 7 * _gestureScale;
        double shakeThreshold = 9 * _gestureScale;
        bool neutral = vertical < 3.5 && horizontal < 4;
        if (AlignSample(now, pitchOffset, yawOffset, neutral)) return;
        if (_awaitNeutral)
        {
            _awaitNeutral = !neutral;
            return;
        }
        if (_axis is null)
        {
            if (now < _cooldown) return;
            if (vertical >= nodThreshold && pitchOffset * Math.Sign(_pitch) >= nodThreshold && vertical >= horizontal * 1.65)
                _axis = "nod";
            else if (horizontal >= shakeThreshold && yawOffset * Math.Sign(_yaw) >= shakeThreshold && horizontal >= vertical * 1.65)
                _axis = "shake";
            else
            {
                if (neutral)
                {
                    _pitchNeutral += (pitch - _pitchNeutral) * .025;
                    _yawNeutral += (yaw - _yawNeutral) * .025;
                }
                return;
            }
            _started = now;
            _crossAxis = false;
            _direction = Math.Sign(_axis == "nod" ? _pitch : _yaw);
            _departureConfirmed = false;
            _reverseStarted = null;
            _reverseConfirmed = false;
            return;
        }
        bool nod = _axis == "nod";
        long elapsed = now - _started;
        _crossAxis |= nod ? horizontal > 8 : vertical > 8;
        // A single report can stay above the gesture threshold while the filter decays.
        double departure = (nod ? pitchOffset : yawOffset) * _direction;
        _departureConfirmed |= elapsed >= GestureSampleGapMs && departure >= (nod ? nodThreshold : shakeThreshold);
        if (!nod && !_reverseConfirmed)
        {
            double reverseThreshold = -6 * _gestureScale;
            if (departure < reverseThreshold)
            {
                _reverseStarted ??= now;
                _reverseConfirmed = now - _reverseStarted.Value >= GestureSampleGapMs && _yaw * _direction < reverseThreshold;
            }
            else _reverseStarted = null;
        }
        bool returned = neutral && (nod || _reverseConfirmed);
        if (returned || elapsed > 1150)
        {
            if (returned && elapsed is >= 95 and <= 1150 && _departureConfirmed && !_crossAxis)
            {
                _lastGesture = _axis;
                _gestures++;
            }
            _axis = null;
            _cooldown = now + 450;
            _awaitNeutral = !neutral;
        }
    }
}
