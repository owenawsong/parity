#if PAIRSIDE_LIVE
namespace WPods.Audio;

// One loopback writer and one render reader at 48 kHz. A stalled reader drops
// the oldest audio so recovering playback cannot get progressively further behind.
internal sealed class SpatialPlaybackBuffer(int capacityFrames)
{
    private const int Channels = 2;
    private const int RampFrames = 48;
    private const int MaxShortGapFrames = 4800; // 100 ms at 48 kHz
    private readonly float[] _samples = new float[capacityFrames * Channels];
    private readonly Lock _gate = new();
    private int _head, _count;
    private long _pendingDiscardedFrames;
    // Only the render thread uses the ramp state.
    private bool _starved = true;
    private int _ramp;
    private float _lastLeft, _lastRight, _rampLeft, _rampRight;
    private int _gapFrames;
    private bool _gapAtBoundary;
    private long _shortGaps, _boundaryGaps, _missingFrames, _overflows, _discardedFrames;

    internal readonly record struct Diagnostics(long ShortGaps, long BoundaryGaps, long MissingFrames, long Overflows, long DiscardedFrames);
    // Read after the render client stops. Only the render thread updates these totals.
    internal Diagnostics Totals => new(_shortGaps, _boundaryGaps, _missingFrames, _overflows, _discardedFrames);

    private static bool HasSignal(float left, float right) => Math.Abs(left) > .0001f || Math.Abs(right) > .0001f;

    internal void Push(ReadOnlySpan<float> data)
    {
        data = data[..(data.Length / Channels * Channels)];
        lock (_gate)
        {
            int overflow = Math.Max(0, _count + data.Length - _samples.Length);
            if (overflow > 0)
            {
                int discard = Math.Min(_count, overflow);
                _head = (_head + discard) % _samples.Length;
                _count -= discard;
                data = data[(overflow - discard)..];
                _pendingDiscardedFrames += overflow / Channels;
            }
            int tail = (_head + _count) % _samples.Length;
            int first = Math.Min(data.Length, _samples.Length - tail);
            data[..first].CopyTo(_samples.AsSpan(tail));
            data[first..].CopyTo(_samples);
            _count += data.Length;
        }
    }

    internal void Read(Span<float> destination)
    {
        long discarded;
        int available;
        lock (_gate)
        {
            available = Math.Min(destination.Length / Channels * Channels, _count);
            discarded = _pendingDiscardedFrames;
            if (available > 0) _pendingDiscardedFrames = 0;
            int first = Math.Min(available, _samples.Length - _head);
            _samples.AsSpan(_head, first).CopyTo(destination);
            _samples.AsSpan(0, available - first).CopyTo(destination[first..]);
            _head = (_head + available) % _samples.Length;
            _count -= available;
        }
        destination[available..].Clear();
        if (available > 0 && (discarded > 0 || _starved))
        {
            // Count a gap only once signal returns. Startup, silence and long pauses
            // cannot turn a series of empty callbacks into reported interruptions.
            if (HasSignal(destination[0], destination[1]))
            {
                if (_gapFrames > 0)
                {
                    _shortGaps++;
                    if (_gapAtBoundary) _boundaryGaps++;
                    _missingFrames += _gapFrames;
                }
                if (discarded > 0 && !_starved && HasSignal(_lastLeft, _lastRight))
                {
                    _overflows++;
                    _discardedFrames += discarded;
                }
            }
            _gapFrames = 0;
            _starved = false;
            BeginRamp();
        }
        Blend(destination[..available]);
        if (available < destination.Length)
        {
            // The first missing frame can fall at the start of this callback.
            int missing = (destination.Length - available) / Channels;
            if (!_starved)
            {
                _gapAtBoundary = available == 0;
                _gapFrames = HasSignal(_lastLeft, _lastRight) ? missing : 0;
                BeginRamp();
            }
            else if (_gapFrames > 0) _gapFrames += missing;
            if (_gapFrames > MaxShortGapFrames) _gapFrames = 0;
            _starved = true;
            Blend(destination[available..]);
        }
    }

    private void BeginRamp()
    {
        _ramp = RampFrames;
        (_rampLeft, _rampRight) = (_lastLeft, _lastRight);
    }

    private void Blend(Span<float> samples)
    {
        int frames = samples.Length / Channels;
        for (int i = 0; i < frames && _ramp > 0; i++, _ramp--)
        {
            float mix = _ramp / (float)RampFrames;
            samples[i * Channels] = float.Lerp(samples[i * Channels], _rampLeft, mix);
            samples[i * Channels + 1] = float.Lerp(samples[i * Channels + 1], _rampRight, mix);
        }
        if (frames > 0) (_lastLeft, _lastRight) = (samples[frames * Channels - 2], samples[frames * Channels - 1]);
    }
}
#endif
