using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;
using WPods.Audio;

// Measures the format and content at the virtual endpoint where Parity captures.
// The six source tones are quiet and go only to an unused virtual output.
internal static class SurroundInputProbe
{
    private const int Rate = 48000;
    private static readonly int[] Tones = [320, 460, 620, 80, 780, 940];
    private static readonly string[] Labels = ["front left", "front right", "center", "LFE", "back left", "back right"];

    internal static bool SeparatesSix(double[,] matrix)
    {
        int channels = matrix.GetLength(0);
        if (channels < 6 || matrix.GetLength(1) != 6) return false;
        var destinations = new HashSet<int>();
        for (int source = 0; source < 6; source++)
        {
            int best = 0;
            for (int ch = 0; ch < channels; ch++)
            {
                if (!double.IsFinite(matrix[ch, source])) return false;
                if (matrix[ch, source] > matrix[best, source]) best = ch;
            }
            double signal = matrix[best, source];
            if (signal < .00005 || !destinations.Add(best)) return false;
            for (int ch = 0; ch < channels; ch++)
                if (ch != best && matrix[ch, source] > signal * .10) return false;
        }
        return true;
    }

    internal static void Run(MMDevice endpoint)
    {
        if (!AudioEndpoints.IsSpatialVirtualOutput(endpoint.FriendlyName))
            throw new InvalidOperationException("The selected device is not Parity’s virtual input.");
        string?[] Defaults() => Enumerable.Range(0, 3).Select(AudioEndpoints.DefaultPlaybackRole).ToArray();
        var defaults = Defaults();
        if (defaults.Any(id => id == null || WindowsSpatialMix.Same(id, endpoint.ID)))
            throw new InvalidOperationException("The probe needs an idle virtual endpoint and verified Windows defaults.");
        var relays = Process.GetProcessesByName("AudioRelay");
        foreach (var relay in relays) relay.Dispose();
        if (relays.Length != 0) throw new InvalidOperationException("AudioRelay is running.");
        void CheckExclusiveUse()
        {
            var sessions = endpoint.AudioSessionManager?.Sessions ??
                throw new InvalidOperationException("Windows did not expose the virtual device’s audio sessions in this user session.");
            for (int i = 0; i < sessions.Count; i++)
            {
                using var session = sessions[i];
                if (session.State == AudioSessionState.AudioSessionStateActive && session.GetProcessID != Environment.ProcessId)
                    throw new InvalidOperationException("Another app is using the virtual endpoint.");
            }
        }
        CheckExclusiveUse();
        using var render = endpoint.AudioClient;
        var native = render.MixFormat;
        int channels = native.Channels;
        if (channels is not (2 or 6 or 8)) throw new InvalidOperationException($"Unexpected endpoint layout ({channels} channels).");
        var format = new WaveFormatExtensible(Rate, 32, 6);
        render.Initialize(AudioClientShareMode.Shared, AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.NoPersist,
            600_000, 0, format, Guid.NewGuid());
        using var capture = new VirtualCapture(endpoint)
        {
            WaveFormat = channels == 2 ? WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2) : new WaveFormatExtensible(Rate, 32, channels)
        };
        // Each 50 ms block covers an integer number of periods of every source tone.
        // Accumulating magnitudes per block tolerates startup and capture discontinuities.
        const int period = Rate / 20;
        var cos = new double[6, period];
        var sin = new double[6, period];
        for (int tone = 0; tone < 6; tone++)
            for (int frame = 0; frame < period; frame++)
                (sin[tone, frame], cos[tone, frame]) = Math.SinCos(2 * Math.PI * Tones[tone] * frame / Rate);
        var real = new double[channels, 6];
        var imag = new double[channels, 6];
        var magnitudes = new double[channels, 6];
        int sampleOffset = 0, blocks = 0;
        using var stopped = new ManualResetEventSlim();
        Exception? captureError = null;
        capture.RecordingStopped += (_, args) => { captureError = args.Exception; stopped.Set(); };
        capture.DataAvailable += (_, args) =>
        {
            var data = MemoryMarshal.Cast<byte, float>(args.Buffer.AsSpan(0, args.BytesRecorded));
            for (int frame = 0; frame + channels <= data.Length; frame += channels)
            {
                for (int channel = 0; channel < channels; channel++)
                    for (int tone = 0; tone < 6; tone++)
                    {
                        real[channel, tone] += data[frame + channel] * cos[tone, sampleOffset];
                        imag[channel, tone] += data[frame + channel] * sin[tone, sampleOffset];
                    }
                if (++sampleOffset < period) continue;
                if (++blocks > 4)
                    for (int channel = 0; channel < channels; channel++)
                        for (int tone = 0; tone < 6; tone++)
                            magnitudes[channel, tone] += Math.Sqrt(Math.Pow(real[channel, tone], 2) + Math.Pow(imag[channel, tone], 2));
                Array.Clear(real);
                Array.Clear(imag);
                sampleOffset = 0;
            }
        };
        int written = 0;
        var pcm = new float[render.BufferSize * 6];
        var writer = render.AudioRenderClient;
        void Fill()
        {
            int frames = render.BufferSize - render.CurrentPadding;
            if (frames <= 0) return;
            for (int i = 0; i < frames; i++)
                for (int tone = 0; tone < 6; tone++)
                    pcm[i * 6 + tone] = .001f * (float)sin[tone, (written + i) % period];
            var destination = writer.GetBuffer(frames);
            try { Marshal.Copy(pcm, 0, destination, frames * 6); }
            finally { writer.ReleaseBuffer(frames, AudioClientBufferFlags.None); }
            written += frames;
        }
        Fill();
        capture.StartRecording();
        try
        {
            render.Start();
            try
            {
                var clock = Stopwatch.StartNew();
                while (clock.ElapsedMilliseconds < 1900 && !stopped.IsSet) { Fill(); Thread.Sleep(4); }
                CheckExclusiveUse();
            }
            finally { render.Stop(); }
        }
        finally
        {
            capture.StopRecording();
            if (!stopped.Wait(TimeSpan.FromSeconds(3))) throw new TimeoutException("Loopback did not stop.");
            if (!defaults.SequenceEqual(Defaults())) throw new InvalidOperationException("Windows output choices changed during measurement.");
        }
        if (captureError != null) throw new InvalidOperationException("Loopback capture failed.", captureError);
        if (blocks < 24) throw new InvalidOperationException("Too little audio reached loopback for a valid measurement.");
        double scale = 2.0 / ((blocks - 4) * period);
        Console.WriteLine($"Endpoint: {endpoint.FriendlyName}; Windows mix: {channels} channels at {native.SampleRate} Hz.");
        for (int ch = 0; ch < channels; ch++)
        {
            var present = new List<string>();
            for (int tone = 0; tone < 6; tone++)
            {
                magnitudes[ch, tone] *= scale;
                if (magnitudes[ch, tone] >= .00005) present.Add(Labels[tone]);
            }
            Console.WriteLine($"Captured {ch + 1}: {string.Join(", ", present.DefaultIfEmpty("silent"))}");
        }
        if (magnitudes.Cast<double>().Max() < .00005) throw new InvalidOperationException("No test signal reached loopback.");
        Console.WriteLine(SeparatesSix(magnitudes) ? "Six discrete channels verified." :
            channels == 2 ? "Windows supplied a stereo mix. Discrete surround is unavailable on this route." :
                "This measurement did not verify six isolated channels.");
    }
}
