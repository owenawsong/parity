using System.Buffers.Binary;
using System.Runtime.InteropServices;
using WPods.Audio;

if (MicMeterPlan.For("buds", "pc", null, false, false) != new MicMeterPlan("buds", null) ||
    MicMeterPlan.For("buds", "pc", "pc", true, false) != new MicMeterPlan("pc", null) ||
    MicMeterPlan.For("buds", "pc", "pc", false, false) != new MicMeterPlan("buds", "pc") ||
    MicMeterPlan.For(null, "pc", null, false, false) != new MicMeterPlan("pc", null) ||
    MicMeterPlan.For("buds", null, null, true, false) != new MicMeterPlan("buds", null) ||
    MicMeterPlan.For("buds", "pc", null, false, true) != default ||
    MicMeterPlan.For("buds", "pc", "pc", true, true) != new MicMeterPlan(null, "pc"))
    throw new InvalidOperationException("A hidden or duplicate input meter was requested.");
int backoff = 0;
foreach (int expected in new[] { 250, 500, 1000, 2000, 4000, 4000 })
    if ((backoff = ListenInputMeter.NextDelay(backoff)) != expected) throw new InvalidOperationException("Meter retry.");
Console.WriteLine("Selected, duplicate, fallback, hidden and recovering Windows meters passed.");

// A press to stop or a page-leave cancellation may reach the capture worker before it starts.
// Use an intentionally nonexistent endpoint. Both checks must return before opening Windows audio.
const string missing = "microphone-test-fixture-no-endpoint";
try
{
    MicCheck.Capture(missing, verifyCallsDefault: true, CancellationToken.None, finished: static () => true);
    throw new InvalidOperationException("The quick stop should return the short-sample result.");
}
catch (MicCheck.ShortSampleException)
{
}
try
{
    MicCheck.Capture(missing, verifyCallsDefault: false, new CancellationToken(canceled: true));
    throw new InvalidOperationException("The capture worker ignored a cancellation before start.");
}
catch (OperationCanceledException)
{
}

short[] pcm = new short[48_000];
Expect("silent");
pcm[0] = 12_000;
Expect("quiet");
Array.Fill(pcm, (short)9000);
Expect("ready");
Array.Fill(pcm, short.MinValue, 0, 60);
Expect("clipped");
Console.WriteLine("Microphone check passed early stop, early cancellation, and captured sample classification.");
short[] mono = [short.MinValue, -1, 0, 1, short.MaxValue];
Span<short> stereo = stackalloc short[mono.Length * 2];
MicSampleOutput.CopyStereo(mono, stereo);
for (int index = 0; index < mono.Length; index++)
    if (stereo[index * 2] != mono[index] || stereo[index * 2 + 1] != mono[index])
        throw new InvalidOperationException("Native sample playback changed the left/right channel balance.");
Span<float> floatStereo = stackalloc float[mono.Length * 2];
MicSampleOutput.CopyStereoFloat(mono, floatStereo);
for (int index = 0; index < mono.Length; index++)
    if (floatStereo[index * 2] != mono[index] / 32768f || floatStereo[index * 2 + 1] != floatStereo[index * 2])
        throw new InvalidOperationException("Native float playback changed the sample or channel balance.");
try
{
    MicSampleOutput.Play([], 0, new CancellationToken(canceled: true), _ => { });
    throw new InvalidOperationException("Cancelled playback should stop before opening Windows audio.");
}
catch (OperationCanceledException)
{
}
var signal = MicSampleOutput.ChannelSignal();
var converted = new float[signal.Length];
var direct = new short[signal.Length];
MicSampleOutput.CopyStereoFloat(signal, converted, channels: 2);
MicSampleOutput.CopyStereo(signal, direct, channels: 2);
int peak = 0;
for (int i = 0; i < signal.Length; ++i)
{
    if (converted[i] != signal[i] / 32768f || direct[i] != signal[i])
        throw new InvalidOperationException("Stereo output changed a channel.");
    int frame = i / 2;
    bool left = frame is >= 24000 and < 38400 && i % 2 == 0;
    bool right = frame is >= 72000 and < 86400 && i % 2 == 1;
    if (!left && !right && signal[i] != 0 || left && signal[i] != signal[i + 96001])
        throw new InvalidOperationException("Channel check leaked across sides or changed the second tone.");
    peak = Math.Max(peak, Math.Abs((int)signal[i]));
}
if (peak is < 1900 or > 2000 || signal.AsSpan(48000, 96).ToArray().Any(x => Math.Abs((int)x) > 15))
    throw new InvalidOperationException("Channel check did not preserve its quiet level or fade-in.");
try
{
    MicSampleOutput.CheckChannels(1, new CancellationToken(canceled: true));
    throw new InvalidOperationException("Canceled check reached Windows audio.");
}
catch (OperationCanceledException)
{
}
Console.WriteLine("Offline left/right check passed channel isolation, float and PCM conversion, peak, ramp and cancellation.");
if (OperatingSystem.IsWindows() && !args.Contains("--offline"))
{
    const string missingOutput = "{0.0.0.00000000}.{00000000-0000-0000-0000-000000000000}";
    try
    {
        MicSampleOutput.Play(MicCheck.Format(new short[48_000]).Wave, 0, CancellationToken.None,
            _ => throw new InvalidOperationException("A missing output must never fall back to Windows default."), missingOutput);
        throw new InvalidOperationException("A missing output must report a playback error.");
    }
    catch (COMException error) when ((uint)error.HResult == 0x80070490)
    {
        Console.WriteLine("A missing sample output fails without opening Windows default.");
    }
}
Console.WriteLine("Native sample playback passed symmetric stereo and early cancellation.");

var owner = new MicSampleOutput.PlaybackOwner();
var oldPlayback = owner.Begin(1, 0, false);
owner.Cancel(); // A new recording clears the sample and stops its current player.
if (!oldPlayback.IsCancellationRequested || owner.IsCurrent(oldPlayback))
    throw new InvalidOperationException("The next recording kept ownership of the old replay.");
var newPlayback = owner.Begin(2, 0, false);
if (owner.Complete(oldPlayback) || !owner.IsCurrent(newPlayback))
    throw new InvalidOperationException("A cancelled replay interrupted playback of the new sample.");
if (!owner.Complete(newPlayback)) throw new InvalidOperationException("The new replay did not complete.");
owner.Cancel(); // A completed worker may already have disposed its token.
Console.WriteLine("Recording during replay releases the old request and leaves the new sample playable.");

// A minimized page stays mounted, so finish the matching revision exactly once.
var check = owner.Begin(3, 0, true);
if (owner.Cancel() != (3, 0, true) || !check.IsCancellationRequested || owner.Cancel() != null)
    throw new InvalidOperationException("Minimizing did not stop the channel check exactly once.");
var replay = owner.Begin(4, 100, false);
if (!owner.Progress(replay, 450) || owner.Progress(check, 999) || owner.Complete(check) ||
    owner.Cancel() != (4, 450, false))
    throw new InvalidOperationException("A stale channel check changed the restored replay.");
var preparing = owner.Begin(5, 250, false);
if (owner.Complete(replay) || owner.Cancel() != (5, 250, false) || owner.Complete(preparing))
    throw new InvalidOperationException("Minimizing lost the replay position before the first progress update.");
Console.WriteLine("Minimize stops channel checks and replay without blocking the next playback revision.");

// WASAPI closed, but USB capture is still active. STOP is sent only at the second observation.
var restart = new MicStereoTransition();
restart.Observe(false, 0x22, 0);
restart.Observe(true, 0x02, 294);
restart.Observe(false, 0x02, 395);
if (!restart.Pending(527)) throw new InvalidOperationException("Premature stereo release before suspend.");
restart.Observe(false, 0x00, 528);
if (!restart.Pending(755)) throw new InvalidOperationException("Premature stereo release before restart.");
restart.Observe(false, 0x02, 762);
if (restart.Pending(762)) throw new InvalidOperationException("A confirmed restart still blocked playback.");
restart.Observe(true, 2, 1000);
if (restart.Pending(1350)) throw new InvalidOperationException("Missing suspend held the sample.");
restart.Observe(true, 2, 2000);
restart.Observe(false, 0, 2230);
if (restart.Pending(2950)) throw new InvalidOperationException("Missing restart held the sample.");
restart.Observe(true, 2, 3000);
restart.Observe(false, 0x22, 3100);
if (restart.Pending(3100)) throw new InvalidOperationException("New capture inherited a restart.");
restart.Observe(true, 0, 3200);
if (!restart.Pending(3700)) throw new InvalidOperationException("Combined mic-off and suspension was missed.");
restart.Observe(false, 2, 3800);
if (restart.Pending(3800)) throw new InvalidOperationException("Stereo return did not release the combined stop.");
restart.Observe(false, 0x20, 4000);
restart.Observe(true, 0, 4100);
if (restart.Pending(4100)) throw new InvalidOperationException("An idle output waited for stereo.");
// Suspension and mic-off can be separate reports in either order. A repeated
// mic-only report must not extend the time we attribute silence to this stop.
restart.Observe(false, 0x22, 5000);
restart.Observe(true, 0x20, 5100);
if (restart.Pending(5100)) throw new InvalidOperationException("Shared capture waited for stereo.");
restart.Observe(true, 0x20, 5200);
restart.Observe(true, 0, 5300);
if (!restart.Pending(5700)) throw new InvalidOperationException("Suspension just before mic-off was forgotten.");
restart.Observe(false, 2, 5800);
if (restart.Pending(5800)) throw new InvalidOperationException("Stereo return did not finish an early suspension.");
restart.Observe(false, 0x22, 6000);
restart.Observe(true, 0x20, 6100);
restart.Observe(true, 0x20, 7900);
restart.Observe(true, 0, 8000);
if (restart.Pending(8000)) throw new InvalidOperationException("A long-paused song delayed mic release.");
foreach (long? lastTake in new long?[] { null, Environment.TickCount64 - 60000 })
{
    var externalStop = new Queue<MicSampleRelease>([new(false, false, true), default]);
    await MicSampleRelease.WaitAsync(externalStop.Dequeue, lastTake, CancellationToken.None);
    if (externalStop.Count != 0) throw new InvalidOperationException("Replay raced an external app closing the mic.");
}
var transition = new Queue<MicSampleRelease>([new(false,true), new(false,false,true), new(false,false,true), default]);
await MicSampleRelease.WaitAsync(transition.Dequeue, Environment.TickCount64, CancellationToken.None);
if (transition.Count != 0) throw new InvalidOperationException("Playback raced the Bluetooth restart.");
Console.WriteLine("Mic-off, stereo suspend, restart and missing notification tests passed.");
var capturing = new MicSampleRelease(Capturing: true, MicOn: true);
var stopping = new MicSampleRelease(Capturing: false, MicOn: true);
var restarting = new MicSampleRelease(Capturing: false, MicOn: false, Restarting: true);
if (capturing.HandoffPending || !stopping.HandoffPending || !restarting.HandoffPending ||
    default(MicSampleRelease).HandoffPending)
    throw new InvalidOperationException("The last check before Play must guard both STOP and the stereo restart.");
var reports = new Queue<MicSampleRelease>([capturing, stopping, default]);
await MicSampleRelease.WaitAsync(reports.Dequeue, Environment.TickCount64, CancellationToken.None);
if (reports.Count != 0) throw new InvalidOperationException("Replay raced USB idle or the AirPods mic-off report.");
long offAt = Environment.TickCount64 + 650; // Acknowledgement after the service's single STOP retry.
bool observedOff = false;
await MicSampleRelease.WaitAsync(() =>
{
    observedOff = Environment.TickCount64 >= offAt;
    return observedOff ? default : stopping;
}, null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2));
if (!observedOff) throw new InvalidOperationException("Replay started before the retried STOP was acknowledged.");
await MicSampleRelease.WaitAsync(() => stopping, null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2));
// A shared mic, an old sample and a deliberately persistent stream must not hold up replay.
foreach (long? closedAt in new long?[] { null, Environment.TickCount64 - 1000 })
{
    reports.Enqueue(capturing);
    await MicSampleRelease.WaitAsync(reports.Dequeue, closedAt, CancellationToken.None);
}
reports.Enqueue(default);
await MicSampleRelease.WaitAsync(reports.Dequeue, Environment.TickCount64, CancellationToken.None);
foreach (var pending in new[] { capturing, stopping, new MicSampleRelease(false, false, true) })
{
    using var cancel = new CancellationTokenSource();
    var waiting = MicSampleRelease.WaitAsync(() => pending, Environment.TickCount64, cancel.Token);
    cancel.Cancel();
    try
    {
        await waiting;
        throw new InvalidOperationException("Replay ignored cancellation while waiting for microphone release.");
    }
    catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
}
Console.WriteLine("Sample replay waited for USB idle and mic-off, respected shared capture and canceled in both phases.");

void Expect(string level)
{
    MicCheck.Recording check = MicCheck.Format(pcm);
    ReadOnlySpan<byte> wave = check.Wave;
    if (check.Level != level || check.Envelope.Length != 32 || !wave[..4].SequenceEqual("RIFF"u8)
        || BinaryPrimitives.ReadInt32LittleEndian(wave[24..]) != 48_000
        || BinaryPrimitives.ReadInt32LittleEndian(wave[40..]) != pcm.Length * sizeof(short))
    {
        throw new InvalidOperationException($"Unexpected {check.Level} result or invalid WAV for {level} sample.");
    }
}
