using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using WPods.Audio;

static void Check(bool pass, string issue) { if (!pass) throw new Exception(issue); }
if (args is ["--surround-input"])
{
    using var devices = new MMDeviceEnumerator();
    using var endpoint = FindTestEndpoint(devices);
    SurroundInputProbe.Run(endpoint);
    return;
}
var sixDistinct = new double[8, 6];
for (int i = 0; i < 6; i++) sixDistinct[i < 4 ? i : i + 2, i] = .001;
Check(SurroundInputProbe.SeparatesSix(sixDistinct), "Six discrete sources on a 7.1 endpoint were missed.");
sixDistinct[7, 4] = .001;
Check(!SurroundInputProbe.SeparatesSix(sixDistinct), "Duplicated rear channels passed the separation check.");
Check(!SurroundInputProbe.SeparatesSix(new double[2, 6]), "A stereo mix passed the separation check.");
if (args.Contains("--quiet-stream"))
{
    using var output = new WasapiOut(AudioClientShareMode.Shared, true, 30);
    output.Init(new SignalGenerator(48000, 2) { Gain = .0008, Frequency = 320, Type = SignalGeneratorType.Sin }.ToWaveProvider());
    output.Play();
    Thread.Sleep(450);
    return;
}
if (args is ["--virtual-tone", var frequencyText] && int.TryParse(frequencyText, out int frequency))
{
    using var devices = new MMDeviceEnumerator();
    using var endpoint = FindTestEndpoint(devices);
    using var output = new WasapiOut(endpoint, AudioClientShareMode.Shared, true, 40);
    output.Init(new SignalGenerator(SpatialStereo.Rate, 2)
        { Gain = .0008, Frequency = frequency, Type = SignalGeneratorType.Sin }.ToWaveProvider());
    output.Play();
    Thread.Sleep(1200);
    return;
}
if (args.Contains("--virtual-loopback"))
{
    // Send a quiet test signal only to the isolated virtual render device.
    // Keep every Windows default output exactly as it was.
    using var devices = new MMDeviceEnumerator();
    using var endpoint = FindTestEndpoint(devices);
    string?[] defaults = Enumerable.Range(0, 3).Select(AudioEndpoints.DefaultPlaybackRole).ToArray();
    Check(defaults.All(id => !WindowsSpatialMix.Same(id, endpoint.ID)), "Virtual device is a Windows default.");
    Check(Process.GetProcessesByName("AudioRelay").Length == 0, "AudioRelay is running.");
    var sessions = endpoint.AudioSessionManager.Sessions;
    for (int i = 0; i < sessions.Count; i++)
    {
        using var session = sessions[i];
        Check(session.AudioMeterInformation.MasterPeakValue == 0, "A player has audible output on the virtual device.");
    }
    using var input = new VirtualCapture(endpoint) { WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(SpatialStereo.Rate, 2) };
    int frames = 0;
    input.DataAvailable += (_, data) =>
    {
        var values = MemoryMarshal.Cast<byte, float>(data.Buffer.AsSpan(0, data.BytesRecorded));
        if (values.ContainsAnyExcept(0f)) Interlocked.Add(ref frames, values.Length / 2);
    };
    input.StartRecording();
    foreach (int tone in new[] { 320, 640, 960 })
    {
        int before = Volatile.Read(ref frames);
        using var app = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"--virtual-tone {tone}") { UseShellExecute = false });
        Check(app != null && app.WaitForExit(6000) && app.ExitCode == 0, "Independent audio process failed.");
        Thread.Sleep(80);
        Check(Volatile.Read(ref frames) - before > SpatialStereo.Rate * .7, "An app's stream was lost after handoff.");
    }
    input.StopRecording();
    Check(defaults.SequenceEqual(Enumerable.Range(0, 3).Select(AudioEndpoints.DefaultPlaybackRole)), "The test changed a Windows default.");
    Console.WriteLine($"Three independent playback processes reached one uninterrupted WASAPI loopback ({frames} non-silent frames). Windows defaults verified.");
    return;
}
if (args.Contains("--virtual-volume"))
{
    using var devices = new MMDeviceEnumerator();
    using var sink = FindTestEndpoint(devices);
    using var pair = devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)
        .FirstOrDefault(d => d.FriendlyName.Equals("Dummy Output (Voicemod)", StringComparison.OrdinalIgnoreCase))
        ?? throw new Exception("The second isolated virtual output is unavailable.");
    Check(Process.GetProcessesByName("AudioRelay").Length == 0 && Process.GetProcessesByName("Voicemod").Length == 0,
        "A virtual output is in use.");
    string?[] defaults = Enumerable.Range(0, 3).Select(AudioEndpoints.DefaultPlaybackRole).ToArray();
    foreach (var endpoint in new[] { sink, pair })
    {
        Check(defaults.All(id => !WindowsSpatialMix.Same(id, endpoint.ID)), "A test output is a Windows default.");
        var sessions = endpoint.AudioSessionManager.Sessions;
        for (int i = 0; i < sessions.Count; i++)
        {
            using var session = sessions[i];
            Check(session.State != AudioSessionState.AudioSessionStateActive, "A render session is using a test output.");
        }
    }
    // Separate wrappers let this harness generate external Windows notifications.
    using var writeSink = devices.GetDevice(sink.ID);
    using var writePair = devices.GetDevice(pair.ID);
    var s = writeSink.AudioEndpointVolume;
    var p = writePair.AudioEndpointVolume;
    var oldSink = (s.MasterVolumeLevelScalar, s.Mute);
    var oldPair = (p.MasterVolumeLevelScalar, p.Mute);
    static bool Near(float a, float b) => Math.Abs(a - b) < .01f;
    try
    {
        s.MasterVolumeLevelScalar = .30f;
        p.MasterVolumeLevelScalar = .52f;
        s.Mute = false;
        p.Mute = true;
        bool ownsRoute = true;
        using var link = new SpatialVolumeLink(pair.AudioEndpointVolume, sink.AudioEndpointVolume, () => Volatile.Read(ref ownsRoute));
        Check(Near(s.MasterVolumeLevelScalar, .52f) && s.Mute, "The Windows slider did not inherit the existing volume and mute.");
        link.Start();
        s.Mute = false;
        foreach (float value in new[] { .48f, .44f, .40f }) s.MasterVolumeLevelScalar = value;
        Check(SpinWait.SpinUntil(() => Near(p.MasterVolumeLevelScalar, .40f) && !p.Mute, 1500), "Volume and unmute did not reach output.");
        p.MasterVolumeLevelScalar = .46f;
        p.Mute = true;
        Check(SpinWait.SpinUntil(() => Near(s.MasterVolumeLevelScalar, .46f) && s.Mute, 1500), "The output's volume and mute did not update Windows.");
        Volatile.Write(ref ownsRoute, false);
        s.MasterVolumeLevelScalar = .32f;
        Thread.Sleep(120);
        Check(Near(p.MasterVolumeLevelScalar, .46f) && p.Mute, "A stale route changed the output.");
        link.Dispose();
        Volatile.Write(ref ownsRoute, true);
        s.MasterVolumeLevelScalar = .22f;
        Thread.Sleep(120);
        Check(Near(p.MasterVolumeLevelScalar, .46f), "Volume forwarding continued after restoring the route.");
        Check(!link.Failed, "An endpoint volume write failed.");
    }
    finally
    {
        (s.MasterVolumeLevelScalar, s.Mute) = oldSink;
        (p.MasterVolumeLevelScalar, p.Mute) = oldPair;
    }
    Check(defaults.SequenceEqual(Enumerable.Range(0, 3).Select(AudioEndpoints.DefaultPlaybackRole)), "The test changed a Windows default.");
    Console.WriteLine("Initial volume, rapid slider changes, mute, reverse updates and teardown passed on two isolated Windows outputs.");
    return;
}
var saved = new WindowsSpatialMix.Saved("virtual", "buds", "buds", "call");
var queue = new SpatialPlaybackBuffer(100);
static float[] Frames(float value, int count) => Enumerable.Range(0, count * 2).Select(i => i % 2 == 0 ? value : -value).ToArray();
queue.Push(Frames(.1f, 100));
queue.Read(new float[100]);
queue.Push(Frames(.5f, 120));
var resumed = new float[340];
queue.Read(resumed);
Check(resumed[0] == .1f && resumed[1] == -.1f && resumed[100] == .5f && resumed[101] == -.5f,
    "An overrun must blend into the newest complete stereo frames");
Check(resumed[200] == .5f && resumed[201] == -.5f && !resumed.AsSpan(296).ContainsAnyExcept(0f),
    "An underrun must fade to silence");
queue.Push(Frames(-.5f, 60));
queue.Read(resumed);
Check(resumed[0] == 0 && resumed[100] == -.5f && resumed[101] == .5f, "Audio must ramp back in after a gap");
Check(queue.Totals == new SpatialPlaybackBuffer.Diagnostics(1, 0, 70, 1, 70),
    "A partial gap and one overflow should report their complete stereo frame counts");

// Consume the final frame at a callback boundary. Split both fades across
// small callbacks and resume before, at and after the end of the fade to zero.
foreach (int gapFrames in new[] { 8, 48, 80 })
{
    const int rampFrames = 48, callbackFrames = 8;
    var buffered = new SpatialPlaybackBuffer(96);
    buffered.Push(Frames(.5f, 96));
    buffered.Read(new float[96 * 2]);
    var gap = new float[gapFrames * 2];
    for (int i = 0; i < gap.Length; i += callbackFrames * 2)
        buffered.Read(gap.AsSpan(i, callbackFrames * 2));
    for (int frame = 0; frame < gapFrames; frame++)
    {
        float expected = .5f * Math.Max(0, rampFrames - frame) / rampFrames;
        Check(Math.Abs(gap[frame * 2] - expected) < 1e-6f && Math.Abs(gap[frame * 2 + 1] + expected) < 1e-6f,
            $"Empty callback interrupted the stereo fade at frame {frame} of {gapFrames}");
    }

    buffered.Push(Frames(-.25f, 64));
    var restart = new float[64 * 2];
    for (int i = 0; i < restart.Length; i += callbackFrames * 2)
        buffered.Read(restart.AsSpan(i, callbackFrames * 2));
    for (int frame = 0; frame < restart.Length / 2; frame++)
    {
        float mix = Math.Min(frame, rampFrames) / (float)rampFrames;
        float expected = float.Lerp(gap[^2], -.25f, mix);
        Check(Math.Abs(restart[frame * 2] - expected) < 1e-6f && Math.Abs(restart[frame * 2 + 1] + expected) < 1e-6f,
            $"Playback resumed discontinuously at frame {frame} after {gapFrames} missing frames");
    }
    Check(buffered.Totals == new SpatialPlaybackBuffer.Diagnostics(1, 1, gapFrames, 0, 0),
        "Small callbacks should report one boundary gap after non-silent playback resumes");
}

var idleQueue = new SpatialPlaybackBuffer(96);
var block = new float[192];
var signalBlock = Frames(.5f, 96);
idleQueue.Read(block);
idleQueue.Push(Frames(.5f, 192)); // Initial overflow precedes the first rendered sample.
idleQueue.Read(block);
idleQueue.Push(new float[192]);
idleQueue.Read(block);
idleQueue.Read(block); // Resting at silence.
idleQueue.Push(signalBlock);
idleQueue.Read(block);
for (int i = 0; i < 51; i++) idleQueue.Read(block); // Long pause after a non-silent sample.
idleQueue.Push(signalBlock);
idleQueue.Read(block);
idleQueue.Read(block);
idleQueue.Push(new float[192]); // Short empty interval ending in silence.
idleQueue.Read(block);
idleQueue.Push(Frames(0, 192)); // Queue overflow during silence.
idleQueue.Read(block);
idleQueue.Push(signalBlock);
idleQueue.Read(block);
idleQueue.Read(block); // End of source with no subsequent signal.
Check(idleQueue.Totals == default, "Startup, silence, long pauses or teardown appeared as signal interruptions");

long baselineAllocation = GC.GetAllocatedBytesForCurrentThread();
for (int i = 0; i < 1000; i++)
{
    idleQueue.Push(signalBlock);
    idleQueue.Read(block);
    idleQueue.Read(block);
}
Check(GC.GetAllocatedBytesForCurrentThread() == baselineAllocation, "Queue diagnostics allocated in a playback callback");

// PC Equalizer keeps the bridge alive when Spatial Audio is off. A re-enabled
// renderer must see the current stream, even when the old track ended in bypass.
var feed = new SpotifyBridge.SpatialFeed(true);
feed.Equalizer.SetMode(true, false);
const int modeFrames = 1024;
byte[] modeOutput = new byte[modeFrames * 2 * sizeof(float)];
float[] playing = new float[modeFrames * 2], silence = new float[modeFrames * 2];
for (int i = 0; i < modeFrames; i++)
    playing[2 * i] = playing[2 * i + 1] = .6f * MathF.Cos(i * 2 * MathF.PI / 128);
void Pull(float[] source)
{
    feed.Buffer.Push(source);
    feed.Read(modeOutput, 0, modeOutput.Length);
}
Pull(playing);
feed.SetSpatial(false);
Pull(playing); // The 20 ms transition ends while the old track is still playing.
for (int i = 0; i < 12; i++) Pull(silence);
feed.SetSpatial(true);
Pull(silence);
float stalePeak = 0;
foreach (float sample in MemoryMarshal.Cast<byte, float>(modeOutput))
    stalePeak = Math.Max(stalePeak, Math.Abs(sample));
Check(stalePeak == 0, $"Re-enabling Spatial Audio replayed the bypassed track into silence (peak {stalePeak:G5})");
Pull(playing);
Check(MemoryMarshal.Cast<byte, float>(modeOutput).ContainsAnyExcept(0f), "Re-enabling Spatial Audio silenced the new track");

// On the first audible callback the head pose should already match a renderer
// that followed the same pose while the listener was in stereo.
var resumedFeed = new SpotifyBridge.SpatialFeed(false);
var referenceFeed = new SpotifyBridge.SpatialFeed(false);
foreach (var renderer in new[] { resumedFeed, referenceFeed })
{
    renderer.Dsp.Pose(85, -15, 20);
    renderer.Dsp.SetSpeakerAngle(55);
    renderer.Buffer.Push(playing);
    renderer.SetSpatial(true);
}
byte[] referenceOutput = new byte[modeOutput.Length];
referenceFeed.Dsp.Process(referenceOutput); // Settle the reference at the latest position.
referenceFeed.Read(referenceOutput, 0, referenceOutput.Length);
resumedFeed.Read(modeOutput, 0, modeOutput.Length);
Check(modeOutput.AsSpan().SequenceEqual(referenceOutput), "Spatial Audio faded in from a stale head pose or speaker angle");

long? quiet = SpotifyBridge.ResumeWindow(1000, null, callAudio: true, captureActive: false);
Check(quiet is null, "Call audio must prevent spatial resume");
quiet = SpotifyBridge.ResumeWindow(2000, quiet, callAudio: false, captureActive: true);
Check(quiet is null, "Microphone still in use must prevent spatial resume");
quiet = SpotifyBridge.ResumeWindow(3000, quiet, callAudio: false, captureActive: false);
Check(quiet == 3000 && SpotifyBridge.ResumeWindow(4000, quiet, false, false) == quiet, "Quiet window must begin after both inputs clear");
quiet = SpotifyBridge.ResumeWindow(4100, quiet, callAudio: true, captureActive: false);
Check(quiet is null, "A second call must restart the quiet window");
Check(SpotifyBridge.CanRetryResume(2000, 3000, 1000), "A missing endpoint must leave room for another reconnect attempt");
Check(!SpotifyBridge.CanRetryResume(3000, 3000, 2200), "Reconnect retries must stop at the original deadline");
Check(!SpotifyBridge.RejoinExpired(2999, 3000) && SpotifyBridge.RejoinExpired(3000, 3000) &&
    !SpotifyBridge.RejoinExpired(3000, 0), "A route check cannot extend reconnect recovery or expire a call waiting for its quiet window");
Check(SpotifyBridge.CanRetryResume(4000, 0, 3000), "A call can resume after its quiet window without a device reconnect deadline");
Check(!SpotifyBridge.CanRetryResume(13000, 0, 3000) && !SpotifyBridge.CanRetryResume(4000, 0, null),
    "An unavailable endpoint must stop retrying, and an active call must block automatic startup");
var paths = SpatialApp.PlaybackPaths([
    new("", @"C:\Audio\Spotify.exe", "Virtual output", "sink"),
    new("", @"C:\Audio\Spotify.exe", "Virtual output", "sink"),
    new("", @"C:\Audio\Spotify.exe", "Headphones", "Pair"),
    new("", @"C:\Audio\msedge.exe", "Headphones", "desk"),
    new("", @"C:\Audio\Pairside.exe", "Headphones", "Pair")
], "sink", "pair");
Check(paths.Length == 3 && paths[0].Path == "spatial" && paths[1].Path == "direct" && paths[2].Path == "other",
    "Route diagnostics must use endpoint IDs, distinguish duplicates and exclude Parity");
Check(WindowsSpatialMix.MatchesMedia(saved, r => r == 2 ? "new call headset" : "buds") &&
    !WindowsSpatialMix.MatchesMedia(saved, r => r == 1 ? "new music output" : "buds"), "Resume must respect changes to media roles");
var appSnapshot = new SpotifyRouting.Saved("sink", null, "before");
Check(SpotifyRouting.MatchesMedia(appSnapshot, r => r == 1 ? "BEFORE" : null) &&
    !SpotifyRouting.MatchesMedia(appSnapshot, r => r == 0 ? "user choice" : "before"), "Resume must respect changes to application roles");
var check = new SpotifyBridge.SpeakerCheck();
var testSignal = new float[SpatialStereo.Rate * 3];
check.Start();
for (int i = 0; i < testSignal.Length; i += 480)
{
    if (i == 480) check.Start(); // Repeated clicks must not interrupt a playing tone.
    check.Mix(testSignal.AsSpan(i, Math.Min(480, testSignal.Length - i)));
}
for (int pos = 0; pos < 3; pos++)
{
    var segment = testSignal.AsSpan(pos * SpatialStereo.Rate, 16000);
    double left = 0, right = 0;
    for (int i = 0; i < segment.Length; i += 2)
    {
        left += segment[i] * segment[i];
        right += segment[i + 1] * segment[i + 1];
    }
    Check(pos switch { 0 => left > 1 && right == 0, 1 => left > 1 && left == right, _ => right > 1 && left == 0 }, "Speaker check channel order");
}
Check(!testSignal.AsSpan(2 * SpatialStereo.Rate + 16000).ContainsAnyExcept(0f), "Speaker check did not end");
var untouched = Enumerable.Repeat(.05f, 240).ToArray();
check.Mix(untouched);
Check(!untouched.AsSpan().ContainsAnyExcept(.05f), "Idle speaker check modified playback");
string?[] roles = ["buds", "buds", "call"];
WindowsSpatialMix.Activate(saved, r => roles[r], (r, v) => roles[r] = v);
Check(roles.SequenceEqual(new[] {"virtual", "virtual", "call"}), "Default media activation changed calls");
roles[0] = "speakers";
WindowsSpatialMix.RestoreOwned(saved, r => roles[r], (r, v) => roles[r] = v, ["speakers","buds","virtual","call"]);
Check(roles.SequenceEqual(new[] {"speakers","buds","call"}), "User's output change lost");
roles = ["speakers", "virtual", "call"];
WindowsSpatialMix.RestoreOwned(saved, r => roles[r], (r, v) => {
    roles[r] = v;
    if (r == 1) roles[0] = roles[2] = v;
}, ["speakers","buds","virtual","call"]);
Check(roles.SequenceEqual(new[] {"speakers","buds","call"}), "A grouped media write overwrote independent output choices");
roles = ["speakers", "virtual", "call"];
bool wroteCalls = false;
WindowsSpatialMix.RestoreOwned(saved, r => roles[r], (r, v) => {
    roles[r] = v;
    if (r == 1 && !wroteCalls) roles[2] = v;
    if (r == 2 && !wroteCalls) { wroteCalls = true; roles[1] = v; }
}, ["speakers","buds","virtual","call"]);
Check(roles.SequenceEqual(new[] {"speakers","buds","call"}), "A later grouped call write changed an already restored media role");
roles = ["virtual", "virtual", "call"];
WindowsSpatialMix.RestoreOwned(saved, r => roles[r], (r, v) => roles[r] = v, ["virtual","call"]);
Check(roles.All(v => v == "call"), "An unplug left Windows pointing at a silent virtual endpoint");
// Restore deletes the backup on success. A missing role during an audio service
// restart is not proof that Windows has moved off the virtual device.
static void ExpectPending(Action restore)
{
    try { restore(); }
    catch (IOException) { return; }
    throw new Exception("An incomplete Windows route read would have discarded the recovery backup.");
}
ExpectPending(() => WindowsSpatialMix.RestoreOwned(saved, _ => null,
    (_, _) => throw new Exception("Wrote a role with no audio service"), []));
foreach (int missing in new[] { 0, 1 })
{
    roles = ["virtual", "virtual", "call"];
    ExpectPending(() => WindowsSpatialMix.RestoreOwned(saved, r => r == missing ? null : roles[r],
        (_, _) => throw new Exception("Wrote a role before the complete snapshot"), ["buds","virtual","call"]));
}
roles = ["speakers", "virtual", "call"];
ExpectPending(() => WindowsSpatialMix.RestoreOwned(saved, r => roles[r], (r, v) =>
{
    roles[r] = v;
    roles[0] = null; // The independent console role disappeared during the write.
}, ["speakers","buds","virtual","call"]));
roles[0] = "speakers";
int completedReads = 0;
ExpectPending(() => WindowsSpatialMix.RestoreOwned(saved, r =>
{
    if (r == 2) completedReads++;
    return r == 1 && completedReads >= 2 ? null : roles[r]; // Media disappears at final verification.
}, (_, _) => throw new Exception("Rewrote a restored role"), ["speakers","buds","virtual","call"]));
WindowsSpatialMix.RestoreOwned(saved, r => roles[r], (_, _) => throw new Exception("Rewrote a restored role"),
    ["speakers","buds","virtual","call"]);
roles = ["virtual", "virtual", null];
WindowsSpatialMix.RestoreOwned(saved with { Calls = null }, r => roles[r], (r, v) => roles[r] = v, ["buds","virtual"]);
Check(roles.SequenceEqual(new string?[] {"buds","buds",null}), "An optional call output blocked recovery");
roles = ["buds", "changed", "call"];
try { WindowsSpatialMix.Activate(saved, r => roles[r], (_, _) => throw new Exception("Changed a superseded default")); }
catch (InvalidOperationException e) when (e.Message == "usePairDefault") { }
Console.WriteLine("Passed media-only routing, communications isolation, user change, incomplete recovery, disconnect and superseded output checks.");

if (args.Contains("--live-mix"))
{
    if (WindowsSpatialMix.Pending) throw new Exception("Existing mix route owns the Windows output.");
    string?[] before = Enumerable.Range(0, 3).Select(AudioEndpoints.DefaultPlaybackRole).ToArray();
    var original = AudioEndpoints.ReadDefaults().Output ?? throw new Exception("No Windows playback output.");
    Console.WriteLine($"Testing live shared playback on {original.Name}.");
    using (var bridge = new SpotifyBridge(SpatialApp.WindowsMix, original.Id, 0))
    {
        bridge.Metering = true;
        Check(WindowsSpatialMix.Same(AudioEndpoints.DefaultPlaybackRole(1), bridge.SinkId), "Media role did not move.");
        Check(AudioEndpoints.DefaultPlaybackRole(2) == before[2], "Communications role changed.");
        using var player = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--quiet-stream") {UseShellExecute = false});
        Check(player != null && player.WaitForExit(4000) && player.ExitCode == 0, "Independent audio process failed");
        Check(bridge.HasSignal && !bridge.Failed, "The spatial renderer did not receive audio.");
    }
    Check(before.SequenceEqual(Enumerable.Range(0, 3).Select(AudioEndpoints.DefaultPlaybackRole)) && !WindowsSpatialMix.Pending,
        "Default outputs were not fully restored.");
    Console.WriteLine("Live Windows playback, a separate app's signal, and exact restoration of all three output roles passed.");
}

static MMDevice FindTestEndpoint(MMDeviceEnumerator devices) =>
    devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)
        .FirstOrDefault(device => device.FriendlyName.Contains("Virtual Speakers for AudioRelay", StringComparison.OrdinalIgnoreCase))
        ?? throw new Exception("Spatial virtual playback device unavailable.");

sealed class VirtualCapture(MMDevice endpoint) : WasapiCapture(endpoint, true, 24)
{
    protected override AudioClientStreamFlags GetAudioClientStreamFlags() =>
        base.GetAudioClientStreamFlags() | AudioClientStreamFlags.Loopback;
}
