using System.Diagnostics;
using System.Runtime.InteropServices;
using WPods.Audio;

internal static class TrackingChecks
{
    private static void Render(SpatialStereo dsp, Span<float> pcm) =>
        dsp.Process(MemoryMarshal.AsBytes(pcm));

    private static float[] MonoNoise(int frames)
    {
        var rng = new Random(71);
        var pcm = new float[frames * 2];
        for (int i = 0; i < pcm.Length; i += 2)
            pcm[i] = pcm[i + 1] = .2f * (rng.NextSingle() - .5f);
        return pcm;
    }

    private static (double Left, double Right) Power(ReadOnlySpan<float> pcm)
    {
        double l = 0, r = 0;
        for (int i = 0; i < pcm.Length; i += 2)
        {
            l += pcm[i] * pcm[i];
            r += pcm[i + 1] * pcm[i + 1];
        }
        return (l, r);
    }

    private static double RelativeError(ReadOnlySpan<float> pcm, ReadOnlySpan<float> reference)
    {
        double residual = 0, energy = 0;
        for (int i = 0; i < pcm.Length; i++)
        {
            double difference = pcm[i] - reference[i];
            residual += difference * difference;
            energy += reference[i] * reference[i];
        }
        return Math.Sqrt(residual / energy);
    }

    private static void Recenter()
    {
        const int window = 128, frames = 16 * window;
        double worstBalance = 0, worstLevel = 0;
        foreach (int angle in new[] { 20, 30, 55 })
        foreach (bool enterFixed in new[] { false, true })
        {
            float[] Output(int start, bool reset)
            {
                var dsp = new SpatialStereo();
                dsp.SetSpeakerAngle(angle);
                dsp.Pose(start);
                dsp.ResumeFromBypass();
                Render(dsp, MonoNoise(1536));
                var block = MonoNoise(frames);
                if (reset)
                {
                    if (enterFixed) dsp.SetFixed(true);
                    else dsp.Pose(0);
                }
                Render(dsp, block);
                return block;
            }
            int rear = enterFixed ? -180 : 180;
            var moving = Output(rear, true);
            var from = Output(rear, false);
            var to = Output(0, false);
            // Both endpoints are centered. A false turn through a side speaker
            // can be several dB off for just a few ms, invisible in a long RMS.
            for (int frame = 0; frame < frames; frame += window)
            {
                var range = (2 * frame)..(2 * (frame + window));
                var (l, r) = Power(moving.AsSpan(range));
                var (a, b) = Power(from.AsSpan(range));
                var (c, d) = Power(to.AsSpan(range));
                worstBalance = Math.Max(worstBalance, Math.Abs(10 * Math.Log10(l / r)));
                double outside = (l + r) / Math.Clamp(l + r, Math.Min(a + b, c + d), Math.Max(a + b, c + d));
                worstLevel = Math.Max(worstLevel, Math.Abs(10 * Math.Log10(outside)));
            }
            // By 20 ms the direct arrival and all reflected paths must have
            // arrived at the front. Allow the learned level to differ slightly.
            if (RelativeError(moving.AsSpan(1920), to.AsSpan(1920)) > .1)
                throw new InvalidOperationException("Recenter did not reach the front within 20 ms.");
        }
        Console.WriteLine($"Rear recenter, peak imbalance {worstBalance:F2} dB, level outside endpoint range {worstLevel:F2} dB.");
        if (!(worstBalance < .6 && worstLevel < 1.5))
            throw new InvalidOperationException("A centered reset swept through one ear or caused a transient level swing.");
    }

    private static void Turns()
    {
        foreach (int sign in new[] { 1, -1 })
        {
            float[] Turn(int target, bool settled)
            {
                var dsp = new SpatialStereo();
                dsp.Pose(sign * target);
                if (settled) dsp.ResumeFromBypass();
                var pcm = MonoNoise(960);
                Render(dsp, pcm);
                return pcm;
            }
            var small = Turn(10, false);
            var held = Turn(10, true);
            var sharp = Turn(60, false);
            var origin = Turn(0, true);
            double residual = RelativeError(small.AsSpan(1536), held.AsSpan(1536)); // 16–20 ms
            double onset = RelativeError(sharp.AsSpan(0, 128), origin.AsSpan(0, 128)); // first 64 frames
            var (left, right) = Power(sharp.AsSpan(960)); // 10–20 ms
            double balance = 10 * Math.Log10(left / right);
            Console.WriteLine($"10° turn residual {residual:P1} at 16–20 ms. {sign * 60}° turn onset {onset:P1}, balance {balance:F2} dB.");
            if (!(residual < .12 && onset is > .1 and < .7 && sign * balance > 3))
                throw new InvalidOperationException("A small turn lagged or a sharp turn jumped, stalled or moved in the wrong direction.");
        }
    }

    private static void InterruptedReset()
    {
        static float[] Output(int chunk)
        {
            var dsp = new SpatialStereo();
            dsp.Pose(178, 20, -30);
            dsp.ResumeFromBypass();
            Render(dsp, MonoNoise(1477)); // reset requested partway through a filter block
            var pcm = MonoNoise(4096);
            long before = GC.GetAllocatedBytesForCurrentThread();
            dsp.Pose(0);
            Render(dsp, pcm.AsSpan(0, 512));
            dsp.Pose(-80);
            Render(dsp, pcm.AsSpan(512, 512));
            dsp.Pose(45);
            for (int start = 1024; start < pcm.Length; start += chunk)
                Render(dsp, pcm.AsSpan(start, Math.Min(chunk, pcm.Length - start)));
            if (GC.GetAllocatedBytesForCurrentThread() != before)
                throw new InvalidOperationException("A reset allocated on the audio thread.");
            return pcm;
        }

        var block = Output(8192);
        if (!block.SequenceEqual(Output(254))) throw new InvalidOperationException("Reset depends on callback size.");
        var (left, right) = Power(block.AsSpan(6144));
        if (!(10 * Math.Log10(left / right) > 3))
            throw new InvalidOperationException("A newer pose arriving during a reset was lost.");
    }

    // Compare the first affected sample with a renderer holding the original
    // angle. Quadrature phases catch a step even when one tone crosses zero.
    private static void SpacingTransition()
    {
        double worst = 0;
        foreach (int angle in new[] { 20, 30, 55 })
        foreach (int target in new[] { 20, 30, 55 })
        foreach (double phase in new[] { 0d, Math.PI / 2 })
        {
            const int change = 2048;
            var tone = new float[2 * (change + 64)];
            for (int i = 0; i < tone.Length / 2; i++)
                tone[2 * i] = tone[2 * i + 1] = .1f * (float)Math.Sin(2 * Math.PI * 1400 * i / SpatialStereo.Rate + phase);
            float[] Output(int next)
            {
                var dsp = new SpatialStereo(fixedRoom: true);
                dsp.SetSpeakerAngle(angle);
                var output = (float[])tone.Clone();
                Render(dsp, output.AsSpan(0, 2 * change));
                dsp.SetSpeakerAngle(next);
                Render(dsp, output.AsSpan(2 * change));
                return output;
            }
            var steady = Output(angle);
            var moving = Output(target);
            for (int ear = 0; ear < 2; ear++)
                worst = Math.Max(worst, Math.Abs(moving[2 * change + ear] - steady[2 * change + ear]) / steady.Max(Math.Abs));
        }
        Console.WriteLine($"Spacing change, first-sample deviation from held tone {worst:P3} of peak.");
        if (!(worst < .005)) throw new InvalidOperationException("Spacing change stepped the center correction.");
    }

    internal static void Benchmark()
    {
        foreach (string mode in new[] { "fixed", "tracking", "spacing", "one-sided" })
        {
            var dsp = new SpatialStereo();
            var source = MonoNoise(480);
            var block = new float[source.Length];
            var times = new double[5];
            Render(dsp, MonoNoise(480));
            if (mode == "one-sided")
                for (int i = 0; i < source.Length; i += 2) source[i] = 0;
            for (int pass = -1; pass < times.Length; pass++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                for (int tick = 0; tick < 500; tick++)
                {
                    if (mode == "tracking") dsp.Pose(tick * .72, 20 * Math.Sin(tick * .02));
                    if (mode == "spacing") dsp.SetSpeakerAngle(tick % 10 < 5 ? 20 : 55);
                    source.CopyTo(block, 0);
                    Render(dsp, block);
                }
                if (pass >= 0) times[pass] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (pass >= 0 && GC.GetAllocatedBytesForCurrentThread() != before)
                    throw new InvalidOperationException("Benchmark allocated on the audio thread.");
            }
            Array.Sort(times);
            Console.WriteLine($"{mode} median {times[2]:F1} ms per 5 s of audio.");
        }
    }

    internal static void Run()
    {
        SpacingTransition();
        Recenter();
        Turns();
        InterruptedReset();
    }
}
