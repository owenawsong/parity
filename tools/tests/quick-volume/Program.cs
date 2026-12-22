using System.Collections.Concurrent;
using System.Runtime.InteropServices.Marshalling;
using WPods.Audio;
using WPods.Core;
using static WPods.Audio.AudioEndpoints;

static void Check(bool valid, string reason)
{
    if (!valid) throw new InvalidOperationException(reason);
}

var replies = new BlockingCollection<PlaybackOutput?>();
PlaybackOutput Read()
{
    if (!replies.TryTake(out var output, 3000) || output == null) throw new Exception("No route update.");
    return output;
}
var pair = new PlaybackOutput("A", "AirPods", true);
Output = pair;
bool connected = true;
var ui = new SynchronizationContext();
using var watch = new OutputRouteWatch(1, ui, replies.Add, 17, () => connected);
var start = Read();
int token = start.VolumeToken;
Check(token > 0 && start.Volume == 55 && start.Muted, "Incorrect initial muted level.");
// Bluetooth can replace the Core Audio endpoint object while preserving
// its endpoint ID. The discarded handle still returns a plausible old gain.
var old = Endpoint;
Endpoint = new IAudioEndpointVolume(.31f);
DefaultOutputWatcher.Notify();
var rebound = Read();
Check(rebound.Volume == 31 && rebound.VolumeToken != token && old.Callback == 0 && Endpoint.Callback != 0,
    "The same-ID reconnect retained stale gain or callbacks.");
Check(!watch.QueueVolume(token, 78, null) && Endpoint.Writes.Count == 0, "Reconnect applied stale gain.");
token = rebound.VolumeToken;
// The OS signals the replacement route once, while the audio service is still warming up.
var retired = Endpoint;
Endpoint = new IAudioEndpointVolume(.36f);
FailedOpens = 2;
DefaultOutputWatcher.Notify();
Check(Read().VolumeToken == 0 && retired.Callback == 0 && !watch.QueueVolume(token, 79, null),
    "A missing volume interface left its old token active.");
Check(Read().VolumeToken == 0, "Skipped the second unavailable subscription.");
var recovered = Read();
Check(recovered.Volume == 36 && recovered.VolumeToken > 0 && recovered.VolumeToken != token &&
    Endpoint.Callback != 0 && Endpoint.Writes.Count == 0, "Volume failed to recover without another route event.");
token = recovered.VolumeToken;
Check(!watch.QueueVolume(token, -1, null) && !watch.QueueVolume(token, 101, null) &&
    !watch.QueueVolume(token, 50, true) && !watch.QueueVolume(token, null, null), "Accepted malformed commands.");
for (int i = 1; i <= 60; i++) Check(watch.QueueVolume(token, i, null), "Valid volume rejected.");
var latest = Read();
Check(latest.Volume == 60 && latest.Muted && Endpoint.Writes.SequenceEqual(["60"]), "A drag lost mute or queued stale positions.");
watch.QueueVolume(token, 48, null);
watch.QueueVolume(token, null, false);
latest = Read();
Check(!latest.Muted && latest.Volume == 48 && Endpoint.Writes.SequenceEqual(["60", "48", "unmute"]), "Unmuted at the old level.");
Endpoint.Change(40);
Check(Read().Volume == 40, "External endpoint adjustment did not reach the tray.");
watch.QueueVolume(token, 0, null);
latest = Read();
Check(latest.Volume == 0 && !latest.Muted && latest.Silence == PlaybackSilence.ZeroVolume,
    "Zero volume was confused with a user mute.");
Endpoint.Change(40);
Check(Read().Silence == PlaybackSilence.None, "External volume increase did not clear silence.");
int completed = Endpoint.Writes.Count;
Endpoint.Fail = true;
watch.QueueVolume(token, 83, null);
latest = Read();
Check(latest.Volume == 40 && latest.VolumeToken != token, "Rejected volume write left the optimistic level.");
Endpoint.Fail = false;
token = latest.VolumeToken;
Output = pair with { Id = "B", OnPair = false };
watch.QueueVolume(token, null, true);
Check(Read().VolumeToken == 0 && Endpoint.Writes.Count == completed, "A late endpoint notification let the previous route change.");
Output = pair;
DefaultOutputWatcher.Notify();
latest = Read();
Check(latest.VolumeToken > 0 && !watch.QueueVolume(token, 12, null), "Old token survived a round trip.");
token = latest.VolumeToken;
BeforeReturn = DefaultOutputWatcher.Notify;
watch.QueueVolume(token, 25, null);
latest = Read();
Check(latest.VolumeToken != token && Endpoint.Writes.Count == completed, "Route invalidation mid-check failed.");
// The Windows mix can cease routing to this pair without changing its endpoint ID.
Output = pair with { OnPair = null };
watch.QueueVolume(latest.VolumeToken, 91, null);
Check(Read().VolumeToken == 0 && Endpoint.Writes.Count == completed, "An unowned endpoint accepted a change.");
// Windows resolves the container after the route change with no second notification.
Output = pair;
latest = Read();
Check(latest.VolumeToken > 0 && Endpoint.Writes.Count == completed,
    "A delayed device identity failed to restore volume or replayed a stale write.");
BeforeReturn = () => connected = false;
watch.QueueVolume(latest.VolumeToken, 77, null);
Check(SpinWait.SpinUntil(() => !Volatile.Read(ref connected), 2000), "Disconnected scenario never exercised.");
watch.Dispose();
Check(SpinWait.SpinUntil(() => Endpoint.Callback == 0, 2000), "The closed tray left a callback registered.");
Check(Endpoint.Writes.Count == completed && !watch.QueueVolume(latest.VolumeToken, 2, null), "Session ended but the worker changed volume.");
using var full = new OutputRouteWatch(1, ui, replies.Add);
Check(Read().VolumeToken == 0, "Full window should be read-only.");
Console.WriteLine("Tray playback volume passed mute, drag, external change, refusal, route replacement and stale session checks.");

namespace WPods.Core
{
    internal static class DefaultOutputWatcher
    {
        public static event Action? PlaybackRouteChanged;
        public static void Notify() => PlaybackRouteChanged?.Invoke();
    }
}

namespace WPods.Audio
{
    internal static class AudioEndpoints
    {
        internal enum PlaybackSilence { None, Muted, ZeroVolume }
        internal static PlaybackSilence OutputSilence(bool muted, float volume) => muted ? PlaybackSilence.Muted
            : volume == 0f ? PlaybackSilence.ZeroVolume : PlaybackSilence.None;
        internal sealed record PlaybackOutput(string Id, string? Name, bool? OnPair, PlaybackSilence Silence = PlaybackSilence.None,
            int VolumeToken = 0, int Volume = 0, bool Muted = false);
        public static IAudioEndpointVolume Endpoint = new();
        public static PlaybackOutput? Output;
        public static Action? BeforeReturn;
        public static PlaybackOutput? ReadPlaybackOutput(ulong address)
        {
            Interlocked.Exchange(ref BeforeReturn, null)?.Invoke();
            return Output;
        }
        public static int FailedOpens;
        public static IAudioEndpointVolume? OpenOutputVolume(string id)
        {
            if (FailedOpens > 0) { FailedOpens--; return null; }
            return id == "A" ? Endpoint : null;
        }
        internal sealed class IAudioEndpointVolume(float initial = .55f)
        {
            public readonly List<string> Writes = [];
            private float _level = initial;
            private int _mute = 1;
            public bool Fail;
            public volatile nint Callback;
            public int GetMasterVolumeLevelScalar(out float value) { value = _level; return 0; }
            public int GetMute(out int value) { value = _mute; return 0; }
            public int RegisterControlChangeNotify(nint callback) { Callback = callback; return 0; }
            public int UnregisterControlChangeNotify(nint callback) { Callback = 0; return 0; }
            public int SetMute(int mute, in Guid context)
            {
                Writes.Add(mute != 0 ? "mute" : "unmute");
                _mute = mute;
                return 0;
            }
            public int SetMasterVolumeLevelScalar(float value, in Guid context)
            {
                if (Fail) return unchecked((int)0x80070005);
                Writes.Add(((int)MathF.Round(value * 100)).ToString());
                _level = value;
                return 0;
            }
            public unsafe void Change(int level)
            {
                _level = level / 100f;
                var data = (Guid.Empty, _mute, _level);
                var callback = ComInterfaceMarshaller<OutputRouteWatch.IVolumeCallback>.ConvertToManaged((void*)Callback);
                callback!.OnNotify((nint)(&data));
            }
        }
    }
}
