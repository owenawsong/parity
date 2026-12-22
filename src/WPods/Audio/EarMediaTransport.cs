#if PAIRSIDE_LIVE
using Windows.Media.Control;
using WPods.Core;
using Manager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using Player = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Status = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace WPods.Audio;

// The ear worker serializes requests. Broker callbacks only signal changes to the watch.
internal sealed class EarMediaTransport
{
    internal sealed record WearPause(string DeviceId, string State, long UntilMs);
    internal event Action? WindowChanged;
    internal event Action<ulong, ConnectionEvent>? Decision;
    internal void Report(ulong address, ConnectionEvent reason) => Decision?.Invoke(address, reason);
    internal bool HasPendingPause => Volatile.Read(ref _watch) is { Invalid: false, Notice.State: "paused" };
    private ResumeWatch? _watch;
    private int _manualAction;
    internal int ManualActionRevision => Volatile.Read(ref _manualAction);

    // Use the same Windows identity rules as ResumeAsync. A second manager can
    // return a new wrapper. Never match on a friendly name, or a song alone.
    internal WearPause? WindowFor(Player player, AudioEndpoints.EarTrack track)
    {
        var watch = Volatile.Read(ref _watch);
        if (watch is not { Invalid: false, Notice: { } notice, Track.IsCompletedSuccessfully: true }) return null;
        try
        {
            if (!SameApp(player, watch.Target)) return null;
            bool same = Same(player, watch.Target);
            if (!same && watch.ChangedSessions(watch.Manager.GetSessions())) return null;
            return AudioEndpoints.SameEarTrack(watch.Track.Result, track, same, watch.MediaRevision != 0) ? notice : null;
        }
        catch (Exception) { return null; } // A failed lookup must not break Now Playing.
    }

    internal void ManualAction()
    {
        Interlocked.Increment(ref _manualAction);
        Volatile.Read(ref _watch)?.Invalidate();
    }

    internal void ShowWindow(ulong address, long untilMs)
    {
        if (Volatile.Read(ref _watch) is not { } watch) return;
        watch.Notice = new(Mac.Format(address), "paused", untilMs);
        // The metadata read started before Pause and can complete after its
        // playback event. Re-publish once it can be matched, without delaying Play.
        _ = PublishWhenReadyAsync(watch);
    }

    private async Task PublishWhenReadyAsync(ResumeWatch watch)
    {
        await watch.Track.ConfigureAwait(false);
        if (!watch.Invalid && Volatile.Read(ref _watch) == watch) WindowChanged?.Invoke();
    }

    internal void ExpireWindow()
    {
        if (Volatile.Read(ref _watch) is not { Invalid: false, Notice: { } notice } watch)
        {
            Forget();
            return;
        }
        watch.Notice = notice with { State = "expired" };
        WindowChanged?.Invoke();
        _ = DismissAsync(watch);
    }

    private async Task DismissAsync(ResumeWatch watch)
    {
        await Task.Delay(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        if (Interlocked.CompareExchange(ref _watch, null, watch) == watch)
        {
            watch.Dispose();
            WindowChanged?.Invoke();
        }
    }

    internal async Task<bool> PauseAsync(ulong address, Func<bool> stillWanted, bool remember = true, bool sleep = false,
        Player? expected = null)
    {
        int manualAction = Volatile.Read(ref _manualAction);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var manager = await Manager.RequestAsync().AsTask(timeout.Token).ConfigureAwait(false);
            var sessions = manager.GetSessions();
            var streams = AudioEndpoints.PlayerStreams(address);
            if (SelectPlayer(streams, sessions, allowPaused: false) is not { } target)
            {
                Report(address, sessions.Any(s => s.GetPlaybackInfo()?.PlaybackStatus == Status.Playing)
                    ? ConnectionEvent.UncertainPlayer : ConnectionEvent.NoPlayer);
                return false;
            }
            if (expected is not null && !Same(expected, target)) return false;
            if (!stillWanted() || target.GetPlaybackInfo()?.PlaybackStatus != Status.Playing) return false;
            ResumeWatch? watch = null;
            if (remember)
            {
                var outputs = streams.Where(stream => stream.Active && AudioEndpoints.MatchesIdentity(stream, target.SourceAppUserModelId))
                    .DistinctBy(stream => (stream.ProcessId, stream.Endpoint)).Select(stream => SpotifyRouting.CaptureEarOutput(address, stream)).ToArray();
                if (expected is not null && (outputs.Length == 0 || outputs.Any(output => output is null))) return false;
                watch = new(manager, target, sessions, outputs.Length > 0 && outputs.All(output => output is not null)
                    ? outputs.OfType<SpotifyRouting.EarOutput>().ToArray() : [], () => WindowChanged?.Invoke());
            }
            try
            {
                // Route capture can take long enough for a manual pause to win.
                if (!stillWanted() || watch is { Invalid: true } || manualAction != Volatile.Read(ref _manualAction) ||
                    target.GetPlaybackInfo()?.PlaybackStatus != Status.Playing ||
                    !await target.TryPauseAsync().AsTask(timeout.Token).ConfigureAwait(false))
                {
                    Report(address, ConnectionEvent.PauseSkipped);
                    return false;
                }
                Report(address, sleep ? ConnectionEvent.SleepPause : remember ? ConnectionEvent.Pause : ConnectionEvent.ManualPause);
                Forget();
                Volatile.Write(ref _watch, watch);
                if (manualAction != Volatile.Read(ref _manualAction)) watch?.Invalidate();
                watch = null;
                return true;
            }
            finally { watch?.Dispose(); }
        }
        catch (Exception e)
        {
            Log.Warn("earpause", $"media pause unavailable ({e.GetType().Name})");
            Report(address, ConnectionEvent.Unavailable);
            return false;
        }
    }

    internal static Player? SelectPlayer(ulong address, IReadOnlyList<Player> sessions, bool allowPaused) =>
        sessions.Count == 0 ? null : SelectPlayer(AudioEndpoints.PlayerStreams(address), sessions, allowPaused);

    private static Player? SelectPlayer(IReadOnlyList<AudioEndpoints.PlayerStream> streams, IReadOnlyList<Player> sessions, bool allowPaused)
    {
        if (sessions.Count == 0) return null;
        var players = sessions.Select(player =>
        {
            var status = player.GetPlaybackInfo()?.PlaybackStatus;
            return new AudioEndpoints.MediaPlayerRoute(player.SourceAppUserModelId, status == Status.Playing, status == Status.Paused);
        }).ToArray();
        int candidate = AudioEndpoints.SelectPairPlayer(streams, players, allowPaused);
        return candidate < 0 ? null : sessions[candidate];
    }

    internal async Task<bool> ResumeAsync(ulong address, Func<bool> stillWanted)
    {
        var watch = Volatile.Read(ref _watch);
        try
        {
            if (watch?.Notice is not { State: "paused" } notice || notice.DeviceId != Mac.Format(address) ||
                !stillWanted()) return Skip("wear or resume window changed");
            if (watch.Invalid) return Skip("another playback or capture action began");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var sessions = watch.Manager.GetSessions();
            if (watch.ChangedSessions(sessions)) return Skip("media sessions changed while paused");
            // Address only the session we actually paused, even if the broker
            // replaces the list again before TryPlayAsync.
            var target = watch.Target;
            // A successful TryPause can precede the player's Paused report.
            // Wake on that event, with a fallback for silent status changes and
            // wear cancellation. Leave time in the request budget for verification.
            long settleUntil = Environment.TickCount64 + 1200;
            while (Environment.TickCount64 < settleUntil && !timeout.IsCancellationRequested && stillWanted() && !watch.Invalid)
            {
                var status = target.GetPlaybackInfo()?.PlaybackStatus;
                if (status is not (Status.Changing or Status.Playing)) break;
                // PauseReported is a one-shot wakeup. It may predate a later
                // Changing state, so poll until that transition settles. Playing
                // after a confirmed pause may be a user action.
                if (watch.PauseReported.IsCompleted)
                {
                    if (status == Status.Playing) break;
                    await Task.Delay(60, timeout.Token).ConfigureAwait(false);
                }
                else await Task.WhenAny(watch.PauseReported, Task.Delay(60, timeout.Token)).ConfigureAwait(false);
            }
            if (!stillWanted() || watch.Invalid) return Skip("playback changed while waiting for pause");
            if (target.GetPlaybackInfo()?.PlaybackStatus != Status.Paused) return Skip("player is no longer paused");
            var originalTrack = await watch.Track.ConfigureAwait(false);
            for (int attempt = 0; ; attempt++)
            {
                int mediaRevision = watch.MediaRevision;
                var currentTrack = originalTrack is null ? null : await ReadTrackAsync(target, timeout.Token).ConfigureAwait(false);
                if (!AudioEndpoints.SameEarTrack(originalTrack, currentTrack, sameSession: true, mediaRevision != 0))
                    return Skip("track changed or could not be verified", ConnectionEvent.TrackChanged);
                var streams = AudioEndpoints.PlayerStreams(address);
                bool? outputMatches = watch.Outputs.Length == 0 ? null : watch.Outputs.All(output => output.StillMatches());
                if (!AudioEndpoints.CanResumePairPlayer(streams, target.SourceAppUserModelId, outputMatches))
                {
                    var found = streams.Where(stream => AudioEndpoints.MatchesIdentity(stream, target.SourceAppUserModelId)).ToArray();
                    return Skip($"AirPods output could not be verified (saved route: {outputMatches?.ToString() ?? "unknown"}, " +
                        $"on pair: {found.Count(stream => stream.OnPair)}, active elsewhere: {found.Count(stream => stream is { OnPair: false, Active: true })}, " +
                        $"inactive elsewhere: {found.Count(stream => stream is { OnPair: false, Active: false })})", ConnectionEvent.OutputChanged);
                }
                sessions = watch.Manager.GetSessions();
                if (watch.ChangedSessions(sessions) ||
                    sessions.Any(s => s.GetPlaybackInfo()?.PlaybackStatus == Status.Playing &&
                        AudioEndpoints.PlaysOnPair(streams, s.SourceAppUserModelId, paused: false)))
                    return Skip("another player appeared or started on the AirPods");
                if (!stillWanted() || watch.Invalid || target.GetPlaybackInfo()?.PlaybackStatus != Status.Paused || timeout.IsCancellationRequested)
                    return Skip("wear or playback changed during resume");
                if (watch.MediaRevision == mediaRevision) break;
                // Some players refresh artwork while pausing. Recheck the song
                // and its route once, without extending the original deadline.
                if (attempt != 0 || originalTrack is null)
                    return Skip("media changed during resume", ConnectionEvent.TrackChanged);
            }
            if (!await target.TryPlayAsync().AsTask(timeout.Token).ConfigureAwait(false)) return Skip("player declined Play", ConnectionEvent.PlayDeclined);
            Report(address, ConnectionEvent.Resume);
            return true;
        }
        catch (Exception e)
        {
            Log.Warn("earpause", $"media resume unavailable ({e.GetType().Name})");
            Report(address, ConnectionEvent.Unavailable);
            return false;
        }
        finally { Forget(); }
        bool Skip(string reason, ConnectionEvent kind = ConnectionEvent.ResumeSkipped)
        {
            Log.Info("earpause", $"did not send Play: {reason}");
            Report(address, kind);
            return false;
        }
    }

    private static async Task<AudioEndpoints.EarTrack?> ReadTrackAsync(Player player, CancellationToken token)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            var track = await player.TryGetMediaPropertiesAsync().AsTask(timeout.Token).ConfigureAwait(false);
            return track is null || string.IsNullOrWhiteSpace(track.Title)
                ? null : new(track.Title.Trim(), track.Artist?.Trim() ?? "", track.AlbumTitle ?? "", track.TrackNumber);
        }
        catch (Exception) { return null; }
    }

    private static bool SameApp(Player a, Player b) =>
        string.Equals(a.SourceAppUserModelId, b.SourceAppUserModelId, StringComparison.OrdinalIgnoreCase);

    internal void Forget()
    {
        if (Interlocked.Exchange(ref _watch, null) is not { } watch) return;
        watch.Dispose();
        WindowChanged?.Invoke();
    }

    private static bool Same(Player a, Player b) => ReferenceEquals(a, b) ||
        (a is WinRT.IWinRTObject left && b is WinRT.IWinRTObject right &&
            left.NativeObject.ThisPtr != 0 && left.NativeObject.ThisPtr == right.NativeObject.ThisPtr);

    private sealed class ResumeWatch : IDisposable
    {
        internal readonly Manager Manager;
        internal readonly Player Target;
        internal readonly Task<AudioEndpoints.EarTrack?> Track;
        internal readonly SpotifyRouting.EarOutput[] Outputs;
        internal volatile WearPause? Notice;
        private readonly Action _changed;
        private readonly Player[] _watchedSessions;
        private readonly TaskCompletionSource _pauseReported = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task PauseReported => _pauseReported.Task;
        private int _invalid;
        internal bool Invalid => Volatile.Read(ref _invalid) != 0;
        internal void Invalidate()
        {
            if (Interlocked.Exchange(ref _invalid, 1) == 0 && Notice is not null) _changed();
        }
        private int _mediaRevision;
        internal int MediaRevision => Volatile.Read(ref _mediaRevision);
        private readonly List<Action> _detach = [];

        internal ResumeWatch(Manager manager, Player target, IReadOnlyList<Player> sessions, SpotifyRouting.EarOutput[] outputs, Action changed)
        {
            Manager = manager;
            Target = target;
            Outputs = outputs;
            _changed = changed;
            _watchedSessions = [.. sessions];
            try
            {
                manager.SessionsChanged += SessionsChanged;
                _detach.Add(() => manager.SessionsChanged -= SessionsChanged);
                target.MediaPropertiesChanged += TrackChanged;
                _detach.Add(() => target.MediaPropertiesChanged -= TrackChanged);
                foreach (var session in _watchedSessions)
                {
                    bool isTarget = Same(session, target);
                    int playing = session.GetPlaybackInfo()?.PlaybackStatus == Status.Playing ? 1 : 0;
                    void PlaybackChanged(Player sender, PlaybackInfoChangedEventArgs args)
                    {
                        try
                        {
                            var status = sender.GetPlaybackInfo()?.PlaybackStatus;
                            int now = status == Status.Playing ? 1 : 0;
                            if (Interlocked.Exchange(ref playing, now) == 0 && now == 1) Invalidate();
                            if (isTarget && status == Status.Paused) _pauseReported.TrySetResult();
                        }
                        catch (Exception) { Invalidate(); }
                    }
                    session.PlaybackInfoChanged += PlaybackChanged;
                    _detach.Add(() => session.PlaybackInfoChanged -= PlaybackChanged);
                }
                if (ChangedSessions(manager.GetSessions())) Invalidate();
                Track = ReadTrackAsync(target, CancellationToken.None);
            }
            catch
            {
                Dispose();
                throw;
            }
        }
        private void SessionsChanged(Manager sender, SessionsChangedEventArgs args)
        {
            try { if (ChangedSessions(sender.GetSessions())) Invalidate(); }
            catch (Exception) { Invalidate(); }
        }
        // A replacement tab can have the same app ID and track as its predecessor.
        // Every surviving session must still be one whose playback we subscribed to.
        internal bool ChangedSessions(IReadOnlyList<Player> sessions) =>
            sessions.Count(player => SameApp(player, Target)) != 1 ||
            sessions.Any(player => !_watchedSessions.Any(watched => Same(player, watched)));
        private void TrackChanged(Player sender, MediaPropertiesChangedEventArgs args) => Interlocked.Increment(ref _mediaRevision);
        public void Dispose()
        {
            Interlocked.Exchange(ref _invalid, 1);
            foreach (var detach in _detach)
            {
                try { detach(); }
                catch (Exception) { /* The player may already be closed. */ }
            }
            _detach.Clear();
        }
    }
}
#endif
