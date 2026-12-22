using WPods.Audio;
using WPods.Core;
using static WPods.Audio.AudioEndpoints;

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static bool Near(float x, float y) => MathF.Abs(x - y) < .0001f;
static void Await(Func<bool> check, string message) => Check(SpinWait.SpinUntil(check, 2000), message);

var connections = new ConnectionManager();
var mic = new MicPipeline();
var a = new AapSession(1);
var b = new AapSession(2);
using var ducker = new ConversationDucker(connections, mic);
connections.Attach(a);
Current = new("speakers", false);
a.Report(1);
Await(() => Volatile.Read(ref Reads) > 0, "Missing output lookup.");
Check(Volatile.Read(ref Opens) == 0, "Unrelated output was opened.");

Current = new("A", true);
// The user moves the volume during the initial identity check.
AfterOpen = () => BeforeLookup = () => First.Level = .55f;
a.Report(2);
Await(() => Log.Skipped, "No response to mid-verification change.");
Check(Near(First.Level, .55f) && First.Writes == 0, "Manual change was overwritten.");

// The worker holds its serialization lock here, so the new pair's first
// speech report deterministically supersedes the older pending detach.
First.OnWrite = () =>
{
    connections.Detach(a);
    Current = new("B", true);
    connections.Attach(b);
    b.Report(1);
};
a.Report(1);
Await(() => Near(Second.Level, .32f), "New pair did not get its own 40% duck.");
Check(Near(First.Level, .55f), "Old pair remained ducked after handoff.");
Check(First.Writes == 2, "Old pair received the replacement pair's levels.");
Current = new("speakers", false);
DefaultOutputWatcher.Notify();
Await(() => Near(Second.Level, .8f), "Output handoff left the previous pair too quiet.");
Check(Second.Writes == 2, "Output change wrote to another playback endpoint.");

Current = new("B", true);
b.Report(2);
Await(() => Near(Second.Level, .32f), "Failed to restart after output change.");
Second.Level = .21f;
b.Report(8);
Await(() => Log.UserChanged, "Did not recognize the user's volume change at restore.");
Check(Near(Second.Level, .21f), "Changed a user's chosen volume on restore.");
b.Report(1);
Await(() => Near(Second.Level, .084f), "Failed to use the latest starting volume.");
mic.Capture(true);
Await(() => Near(Second.Level, .21f), "Mic capture failed to end ducking.");
mic.Capture(false);
b.Report(1);
Await(() => Near(Second.Level, .084f), "Normal speech stopped working.");
connections.Detach(b);
Await(() => Near(Second.Level, .21f), "Volume was not restored on detach.");
Console.WriteLine("Stereo conversation volume passed route ownership, overlap, manual levels, mic capture and detach.");

namespace WPods.Core
{
    public enum DeviceChange { ConversationLevel = 1, Settings = 2 }
    public enum SessionStatus { Ready }
    public sealed class AapSession(ulong address)
    {
        public ulong Address { get; } = address;
        public AapSession State => this;
        public SessionStatus Status => SessionStatus.Ready;
        public byte? ConversationLevel { get; private set; }
        public bool? ConversationAwareness => true;
        public event Action<DeviceChange>? Changed;
        public void Report(byte level)
        {
            ConversationLevel = level;
            Changed?.Invoke(DeviceChange.ConversationLevel);
        }
    }

    public sealed record HostSettings(int DuckPercent = 40);
    public sealed class SettingsStore
    {
        public event Action<ulong, HostSettings>? HostSettingsChanged { add { } remove { } }
        public HostSettings Get(ulong address) => new();
    }
    public sealed class ConnectionManager
    {
        public AapSession? Session;
        public SettingsStore Settings { get; } = new();
        public event Action<AapSession>? Attached;
        public event Action<AapSession>? Detached;
        public void Attach(AapSession session) { Session = session; Attached?.Invoke(session); }
        public void Detach(AapSession session) { Session = null; Detached?.Invoke(session); }
    }

    public static class Log
    {
        public static volatile bool Skipped, UserChanged;
        public static void Info(string scope, string text)
        {
            if (text.Contains("during verification")) Skipped = true;
            if (text.StartsWith("restore skipped")) UserChanged = true;
        }
        public static void Warn(string scope, string text) { }
    }
    public static class DefaultOutputWatcher
    {
        public static event Action? PlaybackRouteChanged;
        public static void Notify() => PlaybackRouteChanged?.Invoke();
    }
}

namespace WPods.Audio
{
    public sealed class MicPipeline
    {
        public bool Capturing { get; private set; }
        public event Action<bool>? CaptureChanged;
        public void Capture(bool value) { Capturing = value; CaptureChanged?.Invoke(value); }
    }

    internal static class AudioEndpoints
    {
        public sealed record PlaybackOutput(string Id, bool? OnPair);
        public static volatile PlaybackOutput? Current;
        public static int Reads, Opens;
        public static Action? BeforeLookup, AfterOpen;
        public static readonly IAudioEndpointVolume First = new(.62f), Second = new(.8f);
        public static PlaybackOutput? ReadPlaybackOutput(ulong address)
        {
            var output = Current;
            Interlocked.Exchange(ref BeforeLookup, null)?.Invoke();
            Interlocked.Increment(ref Reads);
            return output;
        }
        public static IAudioEndpointVolume? OpenOutputVolume(string id)
        {
            Interlocked.Increment(ref Opens);
            Interlocked.Exchange(ref AfterOpen, null)?.Invoke();
            return id switch { "A" => First, "B" => Second, _ => throw new Exception("Unrelated endpoint") };
        }
        public sealed class IAudioEndpointVolume(float initial)
        {
            public volatile float Level = initial;
            public int Writes;
            public Action? OnWrite;
            public int GetMasterVolumeLevelScalar(out float level) { level = Level; return 0; }
            public int SetMasterVolumeLevelScalar(float level, in Guid context)
            {
                Interlocked.Increment(ref Writes);
                Level = level;
                Interlocked.Exchange(ref OnWrite, null)?.Invoke();
                return 0;
            }
        }
    }
}
