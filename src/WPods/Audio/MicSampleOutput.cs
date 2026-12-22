using System.Runtime.InteropServices;
using static WPods.Audio.AudioEndpoints;

namespace WPods.Audio;

// On Pro 3 the first mic-off report can still show the *old* stereo stream.
// Observe the subsequent 02 -> 00 -> 02 transition, without sending any packets.
// Nothing is held open, and a device without this sequence cannot stall playback.
internal struct MicStereoTransition
{
    private const int SuspendWindowMs = 350;
    private long _started;
    private bool _pending, _suspended, _hadStereo;

    internal void Observe(bool previousMic, byte state, long now)
    {
        bool stereo = (state & 2) != 0;
        bool call = (state & 1) != 0;
        if ((state & 0x20) != 0 || call)
        {
            // Stereo can disappear one report before mic-off. Remember the first
            // drop, without starting a wait while another client is recording.
            if (!call && previousMic && _hadStereo && !stereo)
            {
                if (!_suspended) _started = now;
                _suspended = true;
                return;
            }
            this = default;
            _hadStereo = !call && stereo;
            return;
        }
        if (previousMic)
        {
            // A much earlier pause is unrelated. A combined mic-off and
            // suspension report still counts even after a long recording.
            _pending = stereo || (_hadStereo && (!_suspended || now - _started < SuspendWindowMs));
            _started = now;
            _suspended = !stereo;
        }
        else if (_pending)
        {
            if (!stereo) _suspended = true;
            else if (_suspended) _pending = false;
        }
    }

    // A pair that never suspends should not pay the full restart budget.
    internal bool Pending(long now) => _pending && now - _started < (_suspended ? 950 : SuspendWindowMs);
}

internal readonly record struct MicSampleRelease(bool Capturing, bool MicOn, bool Restarting = false)
{
    internal bool WaitingForOff => !Capturing && MicOn;
    // The last shared client can close while Windows verifies the player or output.
    internal bool HandoffPending => !Capturing && (MicOn || Restarting);

    internal static async Task WaitAsync(Func<MicSampleRelease> read, long? closedAt, CancellationToken token)
    {
        // Closing WASAPI can precede the virtual USB mic's idle callback, which sends STOP.
        // Only wait for idle just after our own capture. Another app may keep recording.
        const int idleTimeoutMs = 450;
        token.ThrowIfCancellationRequested();
        var state = read();
        while (state.Capturing && closedAt is long closed && Environment.TickCount64 - closed < idleTimeoutMs)
        {
            await Task.Delay(25, token).ConfigureAwait(false);
            state = read();
        }
        // The service retries an unacknowledged STOP once at 500 ms. Exit as soon as
        // mic-off arrives, leaving time for the retry if the first STOP was ignored.
        long releaseBy = Environment.TickCount64 + 1000;
        while (state.WaitingForOff && Environment.TickCount64 < releaseBy)
        {
            await Task.Delay(25, token).ConfigureAwait(false);
            state = read();
        }
        // The last client can be a browser, even minutes after our own recording.
        // Time the observed handoff, not the age of the sample being replayed.
        long restartBy = Environment.TickCount64 + 950;
        while (!state.Capturing && state.Restarting && Environment.TickCount64 < restartBy)
        {
            await Task.Delay(20, token).ConfigureAwait(false);
            state = read();
        }
        token.ThrowIfCancellationRequested();
    }
}

internal static class MicSampleOutput
{
    private const int Rate = 48_000;
    private const int BytesPerFrame = 4;
    private const int NoPersist = 0x00080000;
    private const int ConvertPcm = unchecked((int)0x88000000);
    private static readonly Guid ReplaySession = new("2814EEF8-C8D3-42C3-A3D2-E751269AE24D");

    internal readonly record struct PlaybackStart(bool NativeStereo);

    // Playback ownership lives on the UI thread. The worker keeps its own token
    // until it reports completion, even if a new recording replaced the sample.
    internal sealed class PlaybackOwner
    {
        private CancellationTokenSource? _current;
        private (int Revision, int PositionMs, bool Channels) _last;

        internal CancellationTokenSource Begin(int revision, int positionMs, bool channels)
        {
            _last = (revision, positionMs, channels);
            return _current = new CancellationTokenSource();
        }

        internal bool IsCurrent(CancellationTokenSource source) => _current == source;

        internal bool Progress(CancellationTokenSource source, int positionMs)
        {
            if (!IsCurrent(source)) return false;
            _last.PositionMs = positionMs;
            return true;
        }

        internal (int Revision, int PositionMs, bool Channels)? Cancel()
        {
            CancellationTokenSource? source = _current;
            if (source is null) return null;
            _current = null;
            source.Cancel();
            return _last;
        }

        internal bool Complete(CancellationTokenSource source)
        {
            bool current = IsCurrent(source);
            if (current) _current = null;
            source.Dispose();
            return current;
        }
    }

    internal static void Play(byte[] wave, int startMs, CancellationToken token, Action<int> progress,
        string? endpoint = null, Action<PlaybackStart>? onStart = null)
    {
        token.ThrowIfCancellationRequested();
        PlayPcm(MemoryMarshal.Cast<byte, short>(wave.AsSpan(44)), startMs, token, progress, endpoint, onStart, 0);
    }

    internal static void CheckChannels(ulong address, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (address == 0) throw new ArgumentOutOfRangeException(nameof(address));
        PlayPcm(ChannelSignal(), 0, token, static _ => { }, null, null, address);
    }

    // Allow the Bluetooth output to wake before the first note. Identical
    // 300 ms tones with 20 ms raised-cosine edges, peak below -24 dBFS.
    internal static short[] ChannelSignal()
    {
        const int length = Rate * 3 / 10, ramp = Rate / 50;
        var stereo = new short[Rate * 4];
        for (int i = 0; i < length; i++)
        {
            float phase = Math.Min(ramp, Math.Min(i, length - i - 1)) * MathF.PI / ramp;
            short value = (short)(1000 * (1 - MathF.Cos(phase)) * MathF.Sin(2 * MathF.PI * 660 * i / Rate));
            stereo[2 * (Rate / 2 + i)] = value;
            stereo[2 * (Rate * 3 / 2 + i) + 1] = value;
        }
        return stereo;
    }

    private static unsafe void PlayPcm(ReadOnlySpan<short> samples, int startMs, CancellationToken token, Action<int> progress,
        string? endpoint, Action<PlaybackStart>? onStart, ulong checkPair)
    {
        int channels = checkPair == 0 ? 1 : 2;
        int total = samples.Length / channels;
        int position = Math.Clamp(startMs * (Rate / 1000), 0, total);
        if (position == total) return;
        var enumerator = CreateEnumerator();
        IMMDevice? device = null;
        IAudioClient? client = null;
        IAudioRenderClient? stream = null;
        bool started = false;
        try
        {
            if (checkPair != 0)
                endpoint = FindPairPlaybackEndpoint(enumerator, checkPair) ??
                    throw new InvalidOperationException("No unambiguous AirPods playback endpoint.");
            int result = endpoint is null
                ? enumerator.GetDefaultAudioEndpoint(ERender, EMultimedia, out device)
                : enumerator.GetDevice(endpoint, out device);
            Marshal.ThrowExceptionForHR(result);
            if (checkPair != 0 && !IsActivePairPlaybackEndpoint(device, checkPair))
                throw new InvalidOperationException("The AirPods output changed.");
            Guid iid = typeof(IAudioClient).GUID;
            Marshal.ThrowExceptionForHR(device.Activate(ref iid, 0x17, 0, out object instance));
            client = (IAudioClient)instance;
            bool nativeStereo = Initialize(client, checkPair != 0);
            Marshal.ThrowExceptionForHR(client.GetBufferSize(out int capacity));
            iid = typeof(IAudioRenderClient).GUID;
            Marshal.ThrowExceptionForHR(client.GetService(ref iid, out object render));
            stream = (IAudioRenderClient)render;

            int first = Math.Min(capacity, total - position);
            Queue(stream, samples.Slice(position * channels, first * channels), nativeStereo, channels);
            position += first;
            token.ThrowIfCancellationRequested();
            Marshal.ThrowExceptionForHR(client.Start());
            started = true;
            onStart?.Invoke(new PlaybackStart(nativeStereo));
            progress(startMs);
            long reportAfter = Environment.TickCount64 + 80;
            long deadline = Environment.TickCount64 + 2000 + (long)total * 1000 / Rate - startMs;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (Environment.TickCount64 > deadline) throw new InvalidOperationException("The playback endpoint stopped consuming audio.");
                Marshal.ThrowExceptionForHR(client.GetCurrentPadding(out int queued));
                if (position == total && queued == 0) break;
                if (Environment.TickCount64 >= reportAfter)
                {
                    progress(Math.Max(startMs, (int)((long)(position - queued) * 1000 / Rate)));
                    reportAfter = Environment.TickCount64 + 80;
                }
                int frames = Math.Min(capacity - queued, total - position);
                if (frames > 0)
                {
                    Queue(stream, samples.Slice(position * channels, frames * channels), nativeStereo, channels);
                    position += frames;
                }
                token.WaitHandle.WaitOne(12);
            }
        }
        finally
        {
            if (started) client!.Stop();
            if (stream is not null) Marshal.ReleaseComObject(stream);
            if (client is not null) Marshal.ReleaseComObject(client);
            if (device is not null) Marshal.ReleaseComObject(device);
            Marshal.ReleaseComObject(enumerator);
        }
    }

    private static unsafe bool Initialize(IAudioClient client, bool requireStereo)
    {
        Guid session = ReplaySession;
        Marshal.ThrowExceptionForHR(client.GetMixFormat(out nint mix));
        try
        {
            int rate = ReadStereoFloatRate(mix);
            if (requireStereo && rate == 0) throw new InvalidOperationException("No stereo output available.");
            if (rate == Rate)
            {
                Marshal.ThrowExceptionForHR(client.Initialize(0, NoPersist, 800_000, 0, mix, (nint)(&session)));
                return true;
            }
        }
        finally { Marshal.FreeCoTaskMem(mix); }

        // Other outputs can still rely on Windows for rate or channel conversion.
        WaveFormat format = new() { Tag = 1, Channels = 2, Rate = Rate, BytesPerSecond = Rate * BytesPerFrame, Alignment = BytesPerFrame, Bits = 16 };
        Marshal.ThrowExceptionForHR(client.Initialize(0, NoPersist | ConvertPcm, 800_000, 0, (nint)(&format), (nint)(&session)));
        return false;
    }

    private static unsafe void Queue(IAudioRenderClient stream, ReadOnlySpan<short> samples, bool nativeStereo, int channels)
    {
        int frames = samples.Length / channels;
        Marshal.ThrowExceptionForHR(stream.GetBuffer(frames, out nint data));
        if (nativeStereo) CopyStereoFloat(samples, new Span<float>((void*)data, frames * 2), channels);
        else CopyStereo(samples, new Span<short>((void*)data, frames * 2), channels);
        Marshal.ThrowExceptionForHR(stream.ReleaseBuffer(frames, 0));
    }

    internal static void CopyStereo(ReadOnlySpan<short> mono, Span<short> stereo, int channels = 1)
    {
        if (channels == 2) { mono.CopyTo(stereo); return; }
        for (int i = 0; i < mono.Length; i++)
            stereo[i * 2] = stereo[i * 2 + 1] = mono[i];
    }

    internal static void CopyStereoFloat(ReadOnlySpan<short> mono, Span<float> stereo, int channels = 1)
    {
        if (channels == 2)
        {
            for (int i = 0; i < mono.Length; i++) stereo[i] = mono[i] / 32768f;
            return;
        }
        for (int i = 0; i < mono.Length; i++)
            stereo[i * 2] = stereo[i * 2 + 1] = mono[i] / 32768f;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat
    {
        internal ushort Tag, Channels;
        internal int Rate, BytesPerSecond;
        internal ushort Alignment, Bits, ExtraBytes;
    }
}
