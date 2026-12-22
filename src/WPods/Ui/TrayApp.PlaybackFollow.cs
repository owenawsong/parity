#if PAIRSIDE_LIVE
using WPods.Audio;
using WPods.Core;
using Manager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using Status = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace WPods.Ui;

internal sealed partial class TrayApp
{
    private readonly System.Windows.Forms.Timer _playbackFollowTimer = new() { Interval = 2000 };
    private readonly PlaybackFollowChoice _playbackFollowChoice = new();
    private Manager? _playbackFollowManager;
    private AapSession? _playbackFollowSession, _playbackFollowHeld;
    private (ulong Address, string Source)? _followOwner;
    private bool _readingPlaybackFollow;
    private int _playbackFollowRevision;
    private string _playbackFollowState = "waiting";

    private bool PlaybackFollowEnabled(ulong address) =>
        address != 0 && _prefs.FollowPlaybackDevices?.Contains(Mac.Format(address), StringComparer.Ordinal) == true;

    private bool PlaybackFollowAllowed(AapSession session) =>
        !_exiting && _connections.Session == session && session.State.Status == SessionStatus.Ready &&
        Volatile.Read(ref _spatialDisconnectAddress) != session.Address &&
        _playbackFollowHeld != session && PlaybackFollowEnabled(session.Address);

    private bool PlaybackFollowCall(AapSession session) => session.CallAudio || _mic.HandsFreeInUse || _mic.Capturing;

    private void UpdatePlaybackFollow()
    {
        if (_exiting) return;
        var session = _connections.Session;
        if (session != _playbackFollowSession)
        {
            _playbackFollowSession = session;
            _playbackFollowHeld = null;
            if (session != null && Volatile.Read(ref _spatialDisconnectAddress) == session.Address)
                Interlocked.CompareExchange(ref _spatialDisconnectAddress, 0, session.Address);
            ResetPlaybackFollow();
            if (PlaybackFollowEnabled(session?.Address ?? 0)) SendSpotify();
        }
        bool watch = session != null && PlaybackFollowAllowed(session) &&
            SavedSoundSources(session.Address).Any(app => !app.IsWindowsMix);
        if (!watch) _playbackFollowTimer.Stop();
        else if (!_playbackFollowTimer.Enabled) _playbackFollowTimer.Start();
    }

    private void ResetPlaybackFollow(string? exitedSource = null)
    {
        if (!_playbackFollowChoice.Reset(exitedSource)) return;
        if (exitedSource != null) _followOwner = null;
        _playbackFollowRevision++;
        _playbackFollowState = "waiting";
    }

    private void SetPlaybackFollow(ulong address, bool enabled)
    {
        if (_connections.Session is not { State.Status: SessionStatus.Ready } session || session.Address != address) return;
        if (enabled == PlaybackFollowEnabled(address)) return;
        string pair = Mac.Format(address);
        var devices = (_prefs.FollowPlaybackDevices ?? []).Where(id => id != pair);
        SavePrefs(_prefs with { FollowPlaybackDevices = (enabled ? devices.Append(pair) : devices).ToArray() });
        _playbackFollowHeld = null;
        ResetPlaybackFollow();
        UpdatePlaybackFollow();
        SendSpotify();
    }

    private void HoldPlaybackFollow(ulong address, bool hold = true)
    {
        if (_connections.Session is not { } session || (address != 0 && session.Address != address) ||
            !PlaybackFollowEnabled(session.Address)) return;
        if ((_playbackFollowHeld == session) == hold) return;
        _playbackFollowHeld = hold ? session : null;
        ResetPlaybackFollow();
        UpdatePlaybackFollow();
        SendSpotify();
    }

    private void SetPlaybackFollowState(string state)
    {
        if (_playbackFollowState == state) return;
        _playbackFollowState = state;
        SendSpotify();
    }

    private async Task<(string? AppId, string State)> ReadFollowPlayback(ulong address)
    {
        var manager = Volatile.Read(ref _playbackFollowManager);
        bool sessionsRead = false;
        try
        {
            if (manager is null)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                manager = await Manager.RequestAsync().AsTask(timeout.Token).ConfigureAwait(false);
                manager = Interlocked.CompareExchange(ref _playbackFollowManager, manager, null) ?? manager;
            }
            var players = manager.GetSessions().Select(player => new AudioEndpoints.MediaPlayerRoute(
                player.SourceAppUserModelId, player.GetPlaybackInfo()?.PlaybackStatus == Status.Playing, false)).ToArray();
            sessionsRead = true;
            int playing = players.Count(player => player.Playing);
            if (playing != 1) return (null, playing > 1 ? "ambiguous" : "waiting");
            if (AudioEndpoints.ReadPlaybackOutput(address)?.OnPair != true) return (null, "otherOutput");
            var (id, ambiguous) = AudioEndpoints.FollowPlayer(AudioEndpoints.PlayerStreams(address, externalActiveOnly: true), players);
            return (id, ambiguous ? "ambiguous" : "waiting");
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // A broker restart can invalidate the old manager. The next
            // observation acquires a fresh one and checks the live sessions.
            if (!sessionsRead && manager is not null) Interlocked.CompareExchange(ref _playbackFollowManager, null, manager);
            return (null, "waiting");
        }
    }

    private SpatialApp? FollowSource(ulong address, string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        string? key = SpatialApp.FromMediaSession(id);
        return SavedSoundSources(address).FirstOrDefault(app => !app.IsWindowsMix &&
            (app.Key == key || SpatialApp.SameIdentity(app.Identity, id)));
    }

    private async void PlaybackFollowTick(object? sender, EventArgs args)
    {
        if (_readingPlaybackFollow || _connections.Session is not { } session || !PlaybackFollowAllowed(session)) return;
        if (PlaybackFollowCall(session))
        {
            _playbackFollowChoice.ShouldApply(null, Environment.TickCount64);
            SetPlaybackFollowState("call");
            return;
        }
        if (_spatialResume != null || _spatialStartup != null) return;
        if (_spotify?.App.IsWindowsMix == true)
        {
            SetPlaybackFollowState("manualMix");
            return;
        }

        _readingPlaybackFollow = true;
        int revision = _playbackFollowRevision, choice = _spatialChoiceRevision;
        try
        {
            var (id, state) = await Task.Run(() => ReadFollowPlayback(session.Address));
            if (revision != _playbackFollowRevision || choice != _spatialChoiceRevision ||
                !PlaybackFollowAllowed(session) || PlaybackFollowCall(session) || _spatialResume != null ||
                _spatialStartup != null || _spotifyGate.CurrentCount == 0) return;

            var app = FollowSource(session.Address, id);
            if (!_playbackFollowChoice.ShouldApply(app?.Key, Environment.TickCount64) || app == null)
            {
                bool applied = app != null && _followOwner == (session.Address, app.Key) && _spatialPlayer == app &&
                    (_spotify != null || _spotifyStatus == "idle" && _pcEqAddress != session.Address);
                bool unavailable = app != null && _followOwner == (session.Address, app.Key) && _spotify == null &&
                    _spotifyStatus is "noVirtual" or "virtualBusy" or "failed" or "noPlayer" or "restore" or "noOutput" or "outputChanged";
                SetPlaybackFollowState(applied ? "active" : unavailable ? "unavailable" : id != null && app == null ? "unsaved" : state);
                return;
            }
            await SetSpatialPlayer(app, session.Address, recall: true, automatic: true);
        }
        catch (Exception e)
        {
            Log.Warn("spatial", $"Follow playback: {e.Message}");
            SetPlaybackFollowState("waiting");
        }
        finally { _readingPlaybackFollow = false; }
    }
}
#endif
