using WPods.Audio;
using Player = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Status = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

// The real ear worker and media transport run against an in-memory broker.
// WASAPI player selection and track matching have separate tests in call-routes.
namespace Windows.Media.Control
{
    public enum GlobalSystemMediaTransportControlsSessionPlaybackStatus { Playing, Paused, Changing }
    public record PlaybackInfoChangedEventArgs;
    public record MediaPropertiesChangedEventArgs;
    public record SessionsChangedEventArgs;
    public record Metadata(string Title, string Artist = "Band", string AlbumTitle = "Record", int TrackNumber = 1);

    public class GlobalSystemMediaTransportControlsSession(string app)
    {
        public string SourceAppUserModelId => app;
        public event Action<Player, PlaybackInfoChangedEventArgs>? PlaybackInfoChanged;
        public event Action<Player, MediaPropertiesChangedEventArgs>? MediaPropertiesChanged;
        public int Plays, Pauses;
        public Status PlaybackStatus { get; private set; } = Status.Playing;
        public Metadata Song = new("Song");
        public Action? OnRead;
        public Player GetPlaybackInfo() => this;
        public void ChangeSong(string title)
        {
            Song = new(title);
            MediaPropertiesChanged?.Invoke(this, new());
        }
        public Task<Metadata> TryGetMediaPropertiesAsync()
        {
            OnRead?.Invoke();
            return Task.FromResult(Song);
        }
        public void Set(Status status, bool notify = true)
        {
            PlaybackStatus = status;
            if (notify) PlaybackInfoChanged?.Invoke(this, new());
        }
        public bool DelayPauseReport;
        public Task<bool> TryPauseAsync() { Pauses++; if (!DelayPauseReport) Set(Status.Paused); return Task.FromResult(true); }
        public long LastPlayTick;
        public Task<bool> TryPlayAsync()
        {
            LastPlayTick = System.Diagnostics.Stopwatch.GetTimestamp();
            Plays++;
            Set(Status.Playing);
            return Task.FromResult(true);
        }
    }

    public class GlobalSystemMediaTransportControlsSessionManager
    {
        public static readonly GlobalSystemMediaTransportControlsSessionManager Instance = new();
        public static Task<GlobalSystemMediaTransportControlsSessionManager> RequestAsync() => Task.FromResult(Instance);
        public event Action<GlobalSystemMediaTransportControlsSessionManager, SessionsChangedEventArgs>? SessionsChanged;
        private Player[] _players = [];
        public Player[] GetSessions() => _players;
        public void Show(params Player[] players) { _players = players; SessionsChanged?.Invoke(this, new()); }
    }

    internal static class Tasks
    {
        internal static Task<T> AsTask<T>(this Task<T> task, CancellationToken token) => task.WaitAsync(token);
    }
}

namespace WinRT
{
    internal interface IWinRTObject { IWinRTObject NativeObject { get; } nint ThisPtr { get; } }
}

namespace WPods.Core
{
    [Flags] public enum DeviceChange { Ear = 1, Settings = 2, Sleep = 4 }
    public enum EarStatus { InEar, OutOfEar, InCase, Disconnected, Unknown }
    public enum SessionStatus { Ready }
    public class DeviceState
    {
        public EarStatus? PrimaryEar, SecondaryEar;
        public bool? EarDetection = true;
        public int SleepState;
        public string ModelNumber = "pro";
        public SessionStatus Status = SessionStatus.Ready;
    }
    public record Models(bool SingleBattery)
    {
        public static Models FromModelNumber(string model) => new(model == "max");
    }
    public class AapSession
    {
        public ulong Address = 1;
        public bool CallAudio;
        public DeviceState State = new();
        public event Action<DeviceChange>? Changed;
        public event Action<bool>? CallAudioChanged;
        public void Call(bool active) { CallAudio = active; CallAudioChanged?.Invoke(active); }
        public void Sleep(bool asleep) { State.SleepState = asleep ? 1 : 0; Changed?.Invoke(DeviceChange.Sleep); }
        public void Report(int count)
        {
            State.PrimaryEar = count > 0 ? EarStatus.InEar : EarStatus.OutOfEar;
            State.SecondaryEar = count > 1 ? EarStatus.InEar : count < 0 ? EarStatus.Unknown : EarStatus.OutOfEar;
            Changed?.Invoke(DeviceChange.Ear);
        }
    }
    public record HostSettings(int EarResumeSeconds = 15, bool SleepPause = false);
    public class Store
    {
        private HostSettings _current = new();
        public HostSettings Get(ulong address) => _current;
        public event Action<ulong, HostSettings>? HostSettingsChanged;
        public void Window(int seconds) { _current = new(seconds); HostSettingsChanged?.Invoke(1, _current); }
        public void SleepPause(bool enabled)
        {
            _current = _current with { SleepPause = enabled };
            HostSettingsChanged?.Invoke(1, _current);
        }
    }
    public class ConnectionManager
    {
        public AapSession? Session;
        public Store Settings = new();
        public event Action<AapSession>? Attached, Detached;
        public void Attach(AapSession session) { Session = session; Attached?.Invoke(session); }
        public void Detach() { var old = Session!; Session = null; Detached?.Invoke(old); }
    }
    public static class Log
    {
        public static void Info(string source, string message) { }
        public static void Warn(string source, string message) => throw new InvalidOperationException(message);
    }
}

namespace WPods.Audio
{
    public sealed partial class EarPause
    {
        public async Task IdleAsync()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (true)
            {
                lock (_lock) if (!_running) return;
                await Task.Delay(1, timeout.Token);
            }
        }
        public void ExpireNow() => OnWindowExpired(_timerGeneration);
    }

    public enum MicStatus { NotActive, Problem }
    public class MicPipeline
    {
        public bool Capturing, HandsFreeInUse;
        public MicStatus Status = MicStatus.Problem;
        public event Action<bool>? CaptureChanged;
        public void Capture(bool value) { Capturing = value; CaptureChanged?.Invoke(value); }
    }

    internal static class AudioEndpoints
    {
        internal record PlayerStream(string AppId, bool OnPair = true, bool Active = true, int ProcessId = 1, string Endpoint = "pair");
        internal record MediaPlayerRoute(string AppId, bool Playing, bool Paused);
        internal record EarTrack(string Title, string Artist, string Album, int Number);
        internal static PlayerStream[] PlayerStreams(ulong address) => [new("music")];
        internal static bool MatchesIdentity(PlayerStream stream, string app) => stream.AppId == app;
        internal static int SelectPairPlayer(IReadOnlyList<PlayerStream> streams, MediaPlayerRoute[] players, bool allowPaused) =>
            Array.FindIndex(players, p => p.Playing && p.AppId == "music");
        internal static bool CanResumePairPlayer(PlayerStream[] streams, string app, bool? output) => output == true;
        internal static bool PlaysOnPair(PlayerStream[] streams, string app, bool paused) => app == "music";
        internal static bool SameEarTrack(EarTrack? before, EarTrack? now, bool sameSession, bool mediaChanged) =>
            before is not null ? before == now : sameSession && !mediaChanged;
    }

    internal static class SpotifyRouting
    {
        internal static Action? OnCapture;
        internal static bool OutputMatches = true;
        internal static Action? OnVerify;
        internal class EarOutput
        {
            public bool StillMatches()
            {
                OnVerify?.Invoke();
                return OutputMatches;
            }
        }
        internal static EarOutput CaptureEarOutput(ulong address, AudioEndpoints.PlayerStream stream)
        {
            OnCapture?.Invoke();
            return new();
        }
    }
}
