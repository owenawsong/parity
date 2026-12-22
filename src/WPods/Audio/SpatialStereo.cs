#if PAIRSIDE_LIVE
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace WPods.Audio;

// Two front speakers and four early reflection directions in one screen-relative space.
internal sealed class SpatialStereo
{
    internal const int Rate = 48000;
    private static readonly float Boost = MathF.Pow(10, 1.35f / 20);
    private static readonly float Soft = MathF.Pow(10, -1.5f / 20);
    private const int Taps = 144;
    internal const int Ring = 256;
    private const int Block = 64;
    private const int ResetFrames = Block * 12; // 16 ms, aligned to filter updates
    // The packed grid includes delay-aligned intermediate responses. Keeping
    // the resampling offline leaves the audio thread with its usual bilinear mix.
    private const float AzimuthStep = 1.25f;
    private const int Azimuths = 145;
    private const int Elevations = 14;
    private const float Degrees = MathF.PI / 180;
    private static readonly float[] Measurements = ReadMeasurements();
    private readonly SpeakerPair _front = new(), _walls = new(), _rear = new();
    private readonly Vector2[] _delay = new Vector2[2048];
    private int _index;
    private Vector2 _low, _damped;
    private float _priorFocus = 1, _focus = 1;
    private float _priorFill, _fill;
    private float _sideBass, _mid1, _mid2;
    // The diffuse-field recordings roll off together below 200 Hz. A matched bass
    // shelf restores that band without changing interaural timing or level cues.
    private const float BassCoefficient = .00847232f; // 65 Hz at 48 kHz
    private float _bassLeft, _bassRight;
    private int _write;
    private int _tailFrames;
    private long _target;
    private long _lastTarget;
    private Quaternion _pose = Quaternion.Identity, _goal = Quaternion.Identity;
    private bool _settled = true;
    private bool _moving, _turning;
    private int _resetRemaining;
    private int _targetSpeakerAngle = 30;
    private float _speakerAngle = 30;
    private float _targetLevel = Boost, _level = Boost;
    private float _limiter = 1;
    private readonly StereoLevelMatch _levelMatch = new();
    private bool _fixed;
    private float _immersion = 1, _targetImmersion = 1;

    internal SpatialStereo(bool fixedRoom = false)
    {
        _fixed = fixedRoom;
        OrientFront(_speakerAngle);
        OrientRoom();
    }

    internal void SetFixed(bool active)
    {
        Volatile.Write(ref _fixed, active);
        if (active) Interlocked.Exchange(ref _target, 0);
    }

    internal void SetImmersion(string? value) =>
        Volatile.Write(ref _targetImmersion, value switch { "subtle" => .4f, "spacious" => 1.6f, _ => 1f });

    private Vector2 Tap(int delay) => _delay[(_index - delay) & 2047];

    internal static int SpeakerAngle(int degrees) => degrees is 20 or 55 ? degrees : 30;
    internal void SetSpeakerAngle(int degrees) => Volatile.Write(ref _targetSpeakerAngle, SpeakerAngle(degrees));

    internal static string LevelChoice(string? value) => value is "soft" or "matched" ? value : "boost";
    internal void SetLevel(string? value) =>
        Volatile.Write(ref _targetLevel, LevelChoice(value) switch { "soft" => Soft, "matched" => 1f, _ => Boost });

    // Fixed-point angles at 1/128 degree let the audio thread read the complete
    // sensor sample atomically without taking a lock or allocating on either thread.
    internal void Pose(double yaw, double pitch = 0, double roll = 0)
    {
        if (Volatile.Read(ref _fixed) || !double.IsFinite(yaw) || !double.IsFinite(pitch) || !double.IsFinite(roll)) return;
        static long Pack(double angle) => (ushort)(short)Math.Round(Math.IEEERemainder(angle, 360) * 128);
        Interlocked.Exchange(ref _target, (Pack(yaw) << 32) | (Pack(pitch) << 16) | Pack(roll));
    }

    private static float[][] NewFilters() => [new float[Taps], new float[Taps], new float[Taps], new float[Taps]];

    private static float[] ReadMeasurements()
    {
        using var stream = typeof(SpatialStereo).Assembly.GetManifestResourceStream("Pairside.Kemar48")
            ?? throw new InvalidDataException("Missing spatial response data.");
        float[] data = new float[Elevations * Azimuths * 2 * Taps];
        // The packed resource and the Windows audio pipeline both use little-endian PCM.
        // Decode blocks without issuing a stream read for every tap on first playback.
        Span<short> packed = stackalloc short[2048];
        for (int offset = 0; offset < data.Length; offset += packed.Length)
        {
            var block = packed[..Math.Min(packed.Length, data.Length - offset)];
            stream.ReadExactly(MemoryMarshal.AsBytes(block));
            for (int i = 0; i < block.Length; i++) data[offset + i] = block[i] * (.55f / 32768);
        }
        return data;
    }

    internal void Process(Span<byte> bytes)
    {
        Span<float> data = MemoryMarshal.Cast<byte, float>(bytes);
        float targetLevel = Volatile.Read(ref _targetLevel);
        float targetImmersion = Volatile.Read(ref _targetImmersion);
        bool silent = !data.ContainsAnyExcept(0f);
        if (_tailFrames == 0)
        {
            // With no audible history, start at the selected room and trim.
            // A loopback stream can begin directly with a transient, without
            // first pulling an idle buffer. Ramp changes only within a track.
            _write = 0;
            _level = targetLevel;
            _immersion = targetImmersion;
            if (silent || _resetRemaining > 0 || !_settled || Volatile.Read(ref _fixed))
            {
                UpdatePose(immediate: true);
                _moving = false;
                if (silent) return;
            }
            else
            {
                // Keep a simultaneous sensor turn interpolated from the
                // current pose, independently of the initial speaker angle.
                int angle = Volatile.Read(ref _targetSpeakerAngle);
                if (_speakerAngle != angle) OrientFront(angle);
            }
        }
        if (silent)
        {
            int tail = Math.Min(data.Length / 2, _tailFrames);
            data = data[..(tail * 2)];
            _tailFrames -= tail;
        }
        else _tailFrames = 3072; // More than 24 bass-filter time constants, plus the HRIR.
        for (int i = 0; i + 1 < data.Length; i += 2)
        {
            int phase = _write & (Block - 1);
            if (phase == 0)
            {
                FlushQuietStates();
                UpdatePose();
            }
            // A bad loopback sample would otherwise poison both IIRs and the
            // loudness estimate for the rest of the session. Leave headroom for EQ.
            float inputLeft = ValidInput(data[i]), inputRight = ValidInput(data[i + 1]);
            _immersion += Math.Clamp(targetImmersion - _immersion, -.0004f, .0004f);
            Vector2 source = new((inputLeft + inputRight) * .5f, (inputLeft - inputRight) * .5f);
            _bassLeft += BassCoefficient * (inputLeft - _bassLeft);
            _bassRight += BassCoefficient * (inputRight - _bassRight);
            float blend = _moving ? (phase + 1f) / Block : 1;
            if (_resetRemaining > 0) blend = (ResetFrames - _resetRemaining + 1f) / ResetFrames;
            var front = _front.Render(inputLeft + 2 * _bassLeft, inputRight + 2 * _bassRight, _write, blend);
            // Correct the front image after rendering. Fade this correction as
            // the listener turns so it never steers a lateral or rear source.
            float center = (front.X + front.Y) * .5f;
            float presence = .08465462f * center + _mid1;
            _mid1 = 1.7978136f * presence + _mid2;
            _mid2 = -.08465462f * center - .83069075f * presence;
            float fill = (_moving ? float.Lerp(_priorFill, _fill, blend) : _fill) * presence;
            float side = (front.X - front.Y) * .5f;
            _sideBass += .02329f * (side - _sideBass);
            float width = .24f * _immersion * (side - _sideBass);
            front += new Vector2(fill + width, fill - width) * (_turning ? float.Lerp(_priorFocus, _focus, blend) : _focus);

            // Finite side/rear arrivals at 7–24 ms. Roll off the extremes on
            // reflected paths, keeping dialogue drier than the stereo field.
            _low += .031f * (source - _low);
            _damped += .56f * (source - _low - _damped);
            _delay[_index] = _damped;
            Vector2 a = Tap(337), b = Tap(409), c = Tap(669), d = Tap(787);
            Vector2 e = Tap(1061), f = Tap(1171);
            _index = (_index + 1) & 2047;
            // Speaker spacing changes only the direct path. The wall and rear
            // filters can keep rendering from one bank during that transition.
            float roomBlend = _turning ? blend : 1;
            var walls = _walls.Render(.08f * a.X + .24f * a.Y, .08f * b.X - .24f * b.Y, _write, roomBlend);
            var rear = _rear.Render(.055f * c.X - .16f * c.Y + .032f * e.X + .09f * e.Y,
                                    .055f * d.X + .16f * d.Y + .032f * f.X - .09f * f.Y, _write, roomBlend);
            var field = front + _immersion * (walls + rear);
            if (_resetRemaining > 0)
            {
                // A linear crossfade loses 3 dB halfway between unrelated
                // responses. Split the difference for correlated low frequencies.
                field *= 1 + .75f * blend * (1 - blend);
                _resetRemaining--;
            }
            float left = field.X, right = field.Y;
            // Ramp changes after matching so the trim keeps its effect and shares the peak limiter.
            _level += (targetLevel - _level) * .0015f;
            float gain = _levelMatch.Measure(inputLeft, inputRight, left, right) * _level;
            left *= gain;
            right *= gain;
            // Share headroom across ears to preserve the interaural level difference.
            float peak = MathF.Max(MathF.Abs(left), MathF.Abs(right));
            _limiter += (1 - _limiter) * .00035f;
            if (peak * _limiter > .99f) _limiter = .99f / peak;
            data[i] = left * _limiter;
            data[i + 1] = right * _limiter;
            _write = (_write + 1) & (Ring - 1);
        }
        if (silent && _tailFrames == 0) ClearSignalHistory();
    }

    private static float ValidInput(float sample) => MathF.Abs(sample) <= 32 ? sample : 0;

    private void FlushQuietStates()
    {
        // Mono or one-sided playback can silence just one filter indefinitely.
        // Flush far below the noise floor before subnormals reach the FIRs.
        static float Flush(float state) => MathF.Abs(state) < 1e-25f ? 0 : state;
        _bassLeft = Flush(_bassLeft);
        _bassRight = Flush(_bassRight);
        _sideBass = Flush(_sideBass);
        _mid1 = Flush(_mid1);
        _mid2 = Flush(_mid2);
        _low = new(Flush(_low.X), Flush(_low.Y));
        _damped = new(Flush(_damped.X), Flush(_damped.Y));
    }

    // Called on the render thread before fading in from fully bypassed playback.
    // This renderer missed the intervening samples and head motion.
    internal void ResumeFromBypass()
    {
        ClearSignalHistory();
        _tailFrames = _write = 0;
        _immersion = Volatile.Read(ref _targetImmersion);
        _level = Volatile.Read(ref _targetLevel);
        UpdatePose(immediate: true);
        _moving = false;
    }

    private void ClearSignalHistory()
    {
        _bassLeft = _bassRight = 0;
        _limiter = 1;
        _levelMatch.Drain();
        _front.Clear();
        _walls.Clear();
        _rear.Clear();
        _low = _damped = default;
        _sideBass = _mid1 = _mid2 = 0;
        _index = 0;
        Array.Clear(_delay);
    }

    // Same 3-D transform and 64-frame crossfade for the dry speakers and each
    // reflected pair. The response at each ear changes with the listener, even
    // when a reflection arrives after the head has already started turning.
    internal sealed class SpeakerPair
    {
        private readonly float[][] _history = [new float[Ring * 2], new float[Ring * 2]];
        private float[][] _current = NewFilters(), _previous = NewFilters();

        internal void Clear()
        {
            Array.Clear(_history[0]);
            Array.Clear(_history[1]);
        }

        internal Vector2 Render(float l, float r, int write, float blend)
        {
            _history[0][write] = _history[0][write + Ring] = l;
            _history[1][write] = _history[1][write + Ring] = r;
            int start = write + Ring - Taps + 1;
            Vector2 result = Convolve(_current, start);
            return blend < 1 ? Vector2.Lerp(Convolve(_previous, start), result, blend) : result;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private Vector2 Convolve(float[][] filters, int start)
        {
            // Each history is doubled so all 144 taps are contiguous at every
            // ring position. Cast once per filter to avoid bounds checks per lane.
            var a = MemoryMarshal.Cast<float, Vector<float>>(_history[0].AsSpan(start, Taps));
            var b = MemoryMarshal.Cast<float, Vector<float>>(_history[1].AsSpan(start, Taps));
            var ll = MemoryMarshal.Cast<float, Vector<float>>(filters[0].AsSpan(0, Taps));
            var lr = MemoryMarshal.Cast<float, Vector<float>>(filters[1].AsSpan(0, Taps));
            var rl = MemoryMarshal.Cast<float, Vector<float>>(filters[2].AsSpan(0, Taps));
            var rr = MemoryMarshal.Cast<float, Vector<float>>(filters[3].AsSpan(0, Taps));
            var left = Vector<float>.Zero;
            var right = Vector<float>.Zero;
            for (int tap = 0; tap < a.Length; tap++)
            {
                left += Vector.MultiplyAddEstimate(a[tap], ll[tap], b[tap] * rl[tap]);
                right += Vector.MultiplyAddEstimate(a[tap], lr[tap], b[tap] * rr[tap]);
            }
            return new Vector2(Vector.Sum(left), Vector.Sum(right));
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        internal void Orient(Quaternion pose, float angle, float height)
        {
            (_current, _previous) = (_previous, _current);
            var (side, forward) = MathF.SinCos(angle * Degrees);
            var (up, horizontal) = MathF.SinCos(height * Degrees);
            for (int speaker = 0; speaker < 2; speaker++)
            {
                var direction = Vector3.Transform(new Vector3((speaker == 0 ? -side : side) * horizontal, up, forward * horizontal), pose);
                float elevation = MathF.Asin(Math.Clamp(direction.Y, -1, 1)) / Degrees;
                int lo, hi;
                float lowColumn, highColumn, blend;
                if (elevation >= -40)
                {
                    float azimuth = MathF.Atan2(MathF.Abs(direction.X), direction.Z) / Degrees;
                    lowColumn = highColumn = Math.Min(azimuth / AzimuthStep, Azimuths - 1);
                    float row = (elevation + 40) / 10;
                    lo = (int)row;
                    hi = Math.Min(lo + 1, Elevations - 1);
                    blend = row - lo;
                }
                else
                {
                    // KEMAR ends at -40°. Project onto this ring along the front/back
                    // axis, keeping the true lateral distance. Blend the two endpoints
                    // of that chord. Directly below, all bearings meet at the same
                    // centered response instead of jumping 180° across the pole.
                    float radius = MathF.Cos(40 * Degrees);
                    float lateral = Math.Min(MathF.Abs(direction.X), radius);
                    float depth = MathF.Sqrt(radius * radius - lateral * lateral);
                    lo = hi = 0;
                    lowColumn = MathF.Asin(lateral / radius) / (Degrees * AzimuthStep);
                    highColumn = Azimuths - 1 - lowColumn;
                    blend = depth > 0 ? Math.Clamp(.5f - .5f * direction.Z / depth, 0, 1) : .5f;
                }
                int a = (int)lowColumn, b = Math.Min(a + 1, Azimuths - 1);
                int c = (int)highColumn, d = Math.Min(c + 1, Azimuths - 1);
                var x = new Vector<float>(lowColumn - a);
                var y = new Vector<float>(highColumn - c);
                var z = new Vector<float>(blend);
                for (int ear = 0; ear < 2; ear++)
                {
                    int measuredEar = direction.X < 0 ? 1 - ear : ear;
                    int Offset(int e, int angle) => ((e * Azimuths + angle) * 2 + measuredEar) * Taps;
                    int la = Offset(lo, a), lb = Offset(lo, b), ha = Offset(hi, c), hb = Offset(hi, d);
                    float[] output = _current[speaker * 2 + ear];
                    for (int t = 0; t < Taps; t += Vector<float>.Count)
                    {
                        var low = Vector.Lerp(new Vector<float>(Measurements, la + t), new Vector<float>(Measurements, lb + t), x);
                        var high = Vector.Lerp(new Vector<float>(Measurements, ha + t), new Vector<float>(Measurements, hb + t), y);
                        Vector.Lerp(low, high, z).CopyTo(output, t);
                    }
                }
            }
        }
    }

    private void OrientFront(float angle)
    {
        _speakerAngle = angle;
        _priorFill = _fill;
        _fill = .54f - .012f * MathF.Abs(angle - 30);
        _front.Orient(_pose, angle, 0);
    }

    private void OrientRoom()
    {
        _priorFocus = _focus;
        float z = MathF.Max(0, Vector3.Transform(Vector3.UnitZ, _pose).Z);
        _focus = z * z;
        _walls.Orient(_pose, 75, 10);
        _rear.Orient(_pose, 130, 0);
    }
    private void UpdatePose(bool immediate = false)
    {
        // Keep both filter banks intact for the reset fade. A drained stream
        // can jump directly to the latest sample without an audible transition.
        if (immediate) _resetRemaining = 0;
        else if (_resetRemaining != 0) return;
        long sample = Volatile.Read(ref _fixed) ? 0 : Interlocked.Read(ref _target);
        if (sample != _lastTarget)
        {
            _lastTarget = sample;
            const float unit = Degrees / 128;
            // Inverse listener rotation maps world directions into the ear frame.
            var next = Quaternion.Conjugate(Quaternion.CreateFromYawPitchRoll(
                (short)(sample >> 32) * unit, -(short)(sample >> 16) * unit, -(short)sample * unit));
            // The decoder permits up to 60 degrees per coherent report. A
            // larger discontinuity can be a new origin, not a turn through
            // every intermediate bearing. Fade directly between the two.
            const float jump = .84339f; // cos(65 degrees / 2)
            if (!immediate && Math.Abs(Quaternion.Dot(_goal, next)) < jump &&
                Math.Abs(Quaternion.Dot(_pose, next)) < jump)
                _resetRemaining = ResetFrames;
            _goal = next;
            if (Quaternion.Dot(_pose, _goal) < 0) _goal = -_goal;
            _settled = false;
        }
        int targetAngle = Volatile.Read(ref _targetSpeakerAngle);
        _turning = !_settled;
        _moving = _turning || _speakerAngle != targetAngle;
        if (!_moving) return;
        // Interpolate the orientation as a whole. At either vertical pole a tiny
        // real motion can flip both yaw and roll by 180 degrees in one report.
        float chordSquared = (_pose - _goal).LengthSquared();
        _settled = immediate || _resetRemaining != 0 || chordSquared < 3e-8f; // ~0.02 degrees
        // Follow small turns promptly, but limit large steps to roughly
        // three degrees per block to avoid skipping across several HRIRs.
        const float maxChord = 3 * Degrees / 2;
        _pose = _settled ? _goal : Quaternion.Slerp(_pose, _goal, Math.Min(.22f, maxChord / MathF.Sqrt(chordSquared)));
        OrientFront(immediate || Math.Abs(targetAngle - _speakerAngle) < .025f
            ? targetAngle : float.Lerp(_speakerAngle, targetAngle, .105f));
        if (_turning) OrientRoom();
    }
}
#endif
