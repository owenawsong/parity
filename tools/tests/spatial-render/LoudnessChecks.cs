using System.Runtime.InteropServices;
using WPods.Audio;

internal static class LoudnessChecks
{
    private const int Rate = SpatialStereo.Rate;
    private const int Frames = Rate * 5;

    private static float[] Fixture(string kind)
    {
        var pcm = new float[2 * Frames];
        var rng = new Random(823);
        double l = 0, r = 0;
        for (int i = 0; i < Frames; i++)
        {
            double t = i / (double)Rate;
            l += .14 * (rng.NextDouble() - .5 - l);
            r += .14 * (rng.NextDouble() - .5 - r);
            double mono = .08 * Math.Sin(2 * Math.PI * 160 * t) +
                .04 * Math.Sin(2 * Math.PI * 830 * t) + .018 * Math.Sin(2 * Math.PI * 2330 * t);
            double beat = .07 * Math.Exp(-7 * (t % .43)) * Math.Sin(2 * Math.PI * 70 * t);
            (double left, double right) = kind switch
            {
                "voice" => (mono, mono),
                "noise" => (l, r),
                _ => (.42 * l + mono + beat, .42 * r + .75 * mono + beat),
            };
            double envelope = .55 + .45 * Math.Sin(2 * Math.PI * 1.7 * t);
            pcm[2 * i] = (float)(envelope * left);
            pcm[2 * i + 1] = (float)(envelope * right);
        }
        return pcm;
    }

    // BS.1770 K-weighted, summed channel power. The fixtures stay above the gate.
    private static double Power(float[] samples, int firstFrame, int endFrame)
    {
        double sum = 0;
        for (int c = 0; c < 2; c++)
        {
            double a1 = 0, a2 = 0, b1 = 0, b2 = 0;
            for (int i = 0; i < endFrame; i++)
            {
                double a = samples[2 * i + c] + 1.69065929318241 * a1 - .73248077421585 * a2;
                double shelf = 1.53512485958697 * a - 2.69169618940638 * a1 + 1.19839281085285 * a2;
                a2 = a1; a1 = a;
                double b = shelf + 1.99004745483398 * b1 - .99007225036621 * b2;
                double k = b - 2 * b1 + b2;
                b2 = b1; b1 = b;
                if (i >= firstFrame) sum += k * k;
            }
        }
        return sum;
    }

    private static void FirstAttackChecks()
    {
        static float[] Attack(int angle, string immersion, string level, bool preRoll, bool fixedMode, bool afterDrain)
        {
            var dsp = new SpatialStereo(fixedRoom: fixedMode);
            if (afterDrain)
            {
                // End on a partial filter block and drain the previous track without
                // relying on another silent callback before the next one starts.
                float[] previous = new float[2 * 157];
                previous[0] = .2f;
                dsp.Process(MemoryMarshal.AsBytes(previous.AsSpan()));
                dsp.Process(new byte[3072 * 2 * sizeof(float)]);
            }
            dsp.SetSpeakerAngle(angle);
            dsp.SetImmersion(immersion);
            dsp.SetLevel(level);
            if (preRoll) dsp.Process(new byte[480 * 2 * sizeof(float)]);
            var attack = new float[2 * 2048];
            attack[0] = .2f;
            dsp.Process(MemoryMarshal.AsBytes(attack.AsSpan()));
            return attack;
        }

        int failed = 0;
        double overshoot = 0, difference = 0;
        foreach (bool fixedMode in new[] { true, false })
        foreach (bool afterDrain in new[] { false, true })
        foreach (int angle in new[] { 20, 30, 55 })
        foreach (string immersion in new[] { "subtle", "natural", "spacious" })
        foreach (string level in new[] { "soft", "matched", "boost" })
        {
            var cold = Attack(angle, immersion, level, false, fixedMode, afterDrain);
            var settled = Attack(angle, immersion, level, true, fixedMode, afterDrain);
            if (!cold.AsSpan().SequenceEqual(settled)) failed++;
            double error = 0, power = 0;
            for (int i = 0; i < cold.Length; i++)
            {
                error += Math.Pow(cold[i] - settled[i], 2);
                power += settled[i] * settled[i];
            }
            difference = Math.Max(difference, Math.Sqrt(error / power));
            if (angle == 30 && level == "soft")
                overshoot = Math.Max(overshoot, 20 * Math.Log10(cold.Max(Math.Abs) / settled.Max(Math.Abs)));
        }
        Console.WriteLine($"Immediate attacks vs pre-roll: {failed}/108 mismatches, peak Softer overshoot {overshoot:F2} dB, worst relative waveform error {difference:P2}.");
        if (failed != 0) throw new InvalidOperationException("Startup sound depended on a silent callback before the first attack.");

        // A late sensor reset in the last silent block cannot drag the previous
        // track's crossfade into a fresh attack.
        static float[] DuringReset(bool preRoll)
        {
            var dsp = new SpatialStereo();
            var audio = new float[256];
            audio[0] = .2f;
            dsp.Process(MemoryMarshal.AsBytes(audio.AsSpan()));
            dsp.Process(new byte[3008 * 2 * sizeof(float)]);
            dsp.Pose(180);
            dsp.Process(new byte[64 * 2 * sizeof(float)]);
            if (preRoll) dsp.Process(new byte[480 * 2 * sizeof(float)]);
            Array.Clear(audio);
            audio[0] = .2f;
            dsp.Process(MemoryMarshal.AsBytes(audio.AsSpan()));
            return audio;
        }
        if (!DuringReset(false).AsSpan().SequenceEqual(DuringReset(true)))
            throw new InvalidOperationException("An interrupted reset leaked into the next attack.");
    }

    private static void FixedRoomChecks()
    {
        static void Render(SpatialStereo dsp, float[] data) =>
            dsp.Process(MemoryMarshal.AsBytes(data.AsSpan()));
        static double Width(float[] samples)
        {
            double mid = 0, side = 0;
            for (int i = Rate * 2; i < samples.Length; i += 2)
            {
                mid += Math.Pow(samples[i] + samples[i + 1], 2);
                side += Math.Pow(samples[i] - samples[i + 1], 2);
            }
            return 10 * Math.Log10(side / mid);
        }
        foreach (int angle in new[] { 20, 30, 55 })
        {
            float[] song = Fixture("music"), prior = (float[])song.Clone();
            var front = new SpatialStereo();
            front.SetSpeakerAngle(angle);
            front.SetImmersion("subtle");
            Render(front, prior);
            foreach (var (level, target) in new[] { ("boost", 1.35), ("matched", 0d), ("soft", -1.5) })
            {
                var dsp = new SpatialStereo(fixedRoom: true);
                dsp.SetSpeakerAngle(angle);
                dsp.SetLevel(level);
                var wet = (float[])song.Clone();
                Render(dsp, wet);
                double delta = 10 * Math.Log10(Power(wet, Rate, Frames) / Power(song, Rate, Frames));
                double width = Width(wet) - Width(prior);
                Console.WriteLine($"Fixed {angle}° {level}: {delta:F2} LU vs Stereo, side/mid {width:+0.00;-0.00} dB vs Subtle.");
                if (Math.Abs(delta - target) > .15 || width < .8 || width > 4)
                    throw new InvalidOperationException("Fixed lost its intended width or level.");
            }
        }

        var voice = Fixture("voice");
        var room = new SpatialStereo(fixedRoom: true);
        Render(room, voice);
        double voiceWidth = Width(voice);
        Console.WriteLine($"Fixed voice: side/mid {voiceWidth:F1} dB.");
        if (!double.IsFinite(voiceWidth) || voiceWidth > -22)
            throw new InvalidOperationException("The room pulled centered vocals too far apart.");
        var drain = new float[8192];
        Render(room, drain);
        Array.Clear(drain);
        Render(room, drain);
        if (drain.Any(x => x != 0)) throw new InvalidOperationException("Room tail persisted through silence.");
        var impulse = new float[4096];
        impulse[0] = impulse[1] = .2f;
        Render(room, impulse);
        // Left/right SIMD fused multiply-adds round in a different order.
        float earlyError = Enumerable.Range(0, 320).Max(i => Math.Abs(impulse[2*i] - impulse[2*i+1]));
        float reflection = Enumerable.Range(330, 1050).Max(i => Math.Abs(impulse[2*i] - impulse[2*i+1]));
        Console.WriteLine($"Fixed mono difference peak: direct {earlyError:G3}, reflected {reflection:G3}.");
        if (earlyError > .000001f || reflection < .0001f)
            throw new InvalidOperationException("Direct mono must stay centered and the reflections must arrive later.");

        var reference = Fixture("music");
        var chunked = (float[])reference.Clone();
        var streaming = new SpatialStereo(fixedRoom: true);
        Render(new SpatialStereo(fixedRoom: true), reference);
        for (int i = 0; i < chunked.Length; i += 254)
            streaming.Process(MemoryMarshal.AsBytes(chunked.AsSpan(i, Math.Min(254, chunked.Length - i))));
        if (!reference.SequenceEqual(chunked)) throw new InvalidOperationException("Fixed depends on callback size.");

        // Warm the exact fixture (including the harness's mode strings, fill
        // and peak scan) before measuring the steady-state callback. Use a
        // separate renderer so the measured stream still sees every switch.
        var repeated = new float[960];
        _ = Transitions(new SpatialStereo(fixedRoom: true), repeated, 100);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        long before = GC.GetAllocatedBytesForCurrentThread();
        float peak = Transitions(streaming, repeated, 500);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        timer.Stop();
        if (bytes != 0 || !(peak is > 0 and <= .99001f))
            throw new InvalidOperationException($"Fixed mode switching allocated {bytes} bytes or exceeded headroom ({peak}).");
        Console.WriteLine($"Fixed transitions: {timer.Elapsed.TotalMilliseconds:F1} ms for 5 s, {bytes} B allocated, peak {peak:F3}.");
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static float Transitions(SpatialStereo streaming, float[] repeated, int count)
    {
        float peak = 0;
        for (int i = 0; i < count; i++)
        {
            if (i % 50 == 0) streaming.SetFixed(false);
            if (i % 50 < 7) streaming.Pose(i * 5, i % 25, -i % 15);
            if (i % 50 == 7) streaming.SetFixed(true);
            if (i % 20 == 0) streaming.SetImmersion(i % 40 == 0 ? "subtle" : "spacious");
            Array.Fill(repeated, i % 2 == 0 ? 8f : -8f);
            streaming.Process(MemoryMarshal.AsBytes(repeated.AsSpan()));
            foreach (float sample in repeated) peak = MathF.Max(peak, MathF.Abs(sample));
        }
        return peak;
    }

    internal static void Run()
    {
        FirstAttackChecks();
        FixedRoomChecks();
        const double targetLu = 1.35;
        foreach (string source in new[] { "voice", "noise", "music" })
        {
            float[] dry = Fixture(source);
            foreach (double yaw in new double[] { 0, 60, 120, 180, -70 })
            {
                var dsp = new SpatialStereo();
                dsp.Pose(yaw, yaw == -70 ? 25 : 0);
                dsp.Process(new byte[8]);
                var wet = (float[])dry.Clone();
                dsp.Process(MemoryMarshal.AsBytes(wet.AsSpan()));
                double delta = 10 * Math.Log10(Power(wet, 0, Frames) / Power(dry, 0, Frames));
                double settled = 10 * Math.Log10(Power(wet, Rate, Frames) / Power(dry, Rate, Frames));
                Console.WriteLine($"{source} at {yaw:F0}°: {delta:F2} LU, settled {settled:F2} LU");
                if (Math.Abs(delta - targetLu) > .85 || Math.Abs(settled - targetLu) > .15)
                    throw new InvalidOperationException("Spatial output missed its target lift over stereo.");
            }
        }

        // Exercise the gain controller with real-time callback sizes while both
        // angular interpolation and the level of the source change.
        var song = Fixture("music");
        for (int i = Rate * 4; i < song.Length; i++) song[i] *= .25f;
        var moving = (float[])song.Clone();
        var renderer = new SpatialStereo();
        const int chunk = 480;
        for (int start = 0; start < Frames; start += chunk)
        {
            double phase = 2 * Math.PI * start / Frames;
            renderer.Pose(180 * Math.Sin(phase), 23 * Math.Cos(phase));
            renderer.Process(MemoryMarshal.AsBytes(moving.AsSpan(2 * start, 2 * chunk)));
        }
        // Change the trim mid-stream with the same renderer and matching history.
        var adjusted = Fixture("music");
        var unadjusted = (float[])adjusted.Clone();
        var signal = new SpatialStereo();
        string[] levels = ["boost", "matched", "soft"];
        double[] targets = [1.35, 0, -1.5];
        for (int second = 0; second < levels.Length; second++)
        {
            signal.SetLevel(levels[second]);
            signal.Process(MemoryMarshal.AsBytes(adjusted.AsSpan(2 * second * Rate, 2 * Rate)));
            int from = second * Rate + Rate / 2, to = (second + 1) * Rate;
            double trim = 10 * Math.Log10(Power(adjusted, from, to) / Power(unadjusted, from, to));
            if (Math.Abs(trim - targets[second]) > .2)
                throw new InvalidOperationException($"Spatial volume {levels[second]} missed its target at {trim:F2} LU.");
        }
        Console.WriteLine("Live spatial volume targets passed at +1.35, 0, and -1.5 LU.");

        double worst = 0;
        for (int start = 0; start + Rate / 2 <= Frames; start += Rate / 2)
        {
            double delta = 10 * Math.Log10(Power(moving, start, start + Rate / 2) / Power(song, start, start + Rate / 2));
            worst = Math.Max(worst, Math.Abs(delta - targetLu));
        }
        Console.WriteLine($"Moving music, largest half-second deviation from target: {worst:F2} LU.");
        if (worst > 1.5) throw new InvalidOperationException("Head motion or a change in song volume caused a level jump.");
    }
}
