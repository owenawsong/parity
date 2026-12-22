using WPods.Audio;
using WPods.Core;

namespace WPods.Ui;

internal sealed partial class TrayApp
{
    private OutputRouteWatch? _outputRoute;
    private AudioEndpoints.PlaybackOutput? _playbackOutput;
    private string _outputAction = "idle";
#if PAIRSIDE_LIVE
    private CancellationTokenSource? _outputSwitch;
    private NowPlayingWatch? _nowPlaying;
    // Keep in sync with volumeBit in ui/src/quickControls.ts.
    private bool TrayVolumeEnabled => _mainCompact && ((_prefs.QuickControls ?? UiPrefs.DefaultQuickControls) & 32) != 0;
#endif

    private void SendOutputRoute(ulong address)
    {
        string? name = _playbackOutput?.Name;
        if (AudioEndpoints.IsSpatialVirtualOutput(name)) name = Text("home.virtualOutput");
        var w = _writer.Begin("outputRoute");
        w.WriteString("id", Mac.Format(address));
#if PAIRSIDE_LIVE
        w.WriteString("otherOutput", _playbackOutput is { OnPair: false } ? name ?? Text("soundWorkspace.unnamedOutput") : null);
#else
        w.WriteNull("otherOutput");
#endif
        if (_playbackOutput is { } output)
        {
            w.WriteStartObject("defaultOutput");
            w.WriteString("name", name);
            if (output.OnPair is bool onPair) w.WriteBoolean("onPair", onPair);
#if PAIRSIDE_LIVE
            if (output.VolumeToken > 0 && TrayVolumeEnabled && _connections.Session is { State.Status: SessionStatus.Ready } session &&
                session.Address == address && _outputRoute?.ControlSession == session.ConnectionId)
            {
                w.WriteNumber("volumeToken", output.VolumeToken);
                w.WriteNumber("volume", output.Volume);
                w.WriteBoolean("muted", output.Muted);
            }
#endif
            if (output.Silence != AudioEndpoints.PlaybackSilence.None)
                w.WriteString("silence", output.Silence == AudioEndpoints.PlaybackSilence.Muted ? "muted" : "zeroVolume");
            w.WriteEndObject();
        }
        else w.WriteNull("defaultOutput");
        w.WriteString("action", _outputAction);
        PostMain(_writer.End());
    }

#if PAIRSIDE_LIVE
    private void ChangeOutputVolume(ulong address, int connectionId, int token, int? level = null, bool? muted = null)
    {
        if (_exiting || !TrayVolumeEnabled || !MainLive || _main?.WindowState == FormWindowState.Minimized ||
            _connections.Session is not { State.Status: SessionStatus.Ready } session || session.Address != address ||
            session.ConnectionId != connectionId || _outputRoute is not { } watch || watch.Address != address ||
            watch.ControlSession != connectionId || _outputAction == "switching") return;
        if (!watch.QueueVolume(token, level, muted)) watch.Refresh();
    }

    private async void UsePairOutput(ulong address)
    {
        var watch = _outputRoute;
        if (watch?.Address != address || _outputAction == "switching" || _movePlayback != null ||
            _playbackOutput is not { OnPair: false } original ||
            _connections.Session is not { State.Status: SessionStatus.Ready } session || session.Address != address) return;
        if (PlaybackSwitchBusy)
        {
            _outputAction = "settings";
            SendOutputRoute(address);
            return;
        }
        _outputAction = "switching";
        SendOutputRoute(address);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        _outputSwitch = timeout;
        var result = AudioEndpoints.PlaybackChange.Unavailable;
        try
        {
            result = await Task.Run(() => AudioEndpoints.UsePairPlaybackAsync(address, original.Id,
                () => !PlaybackSwitchBusy && !_exiting && _connections.Session == session &&
                    session.State.Status == SessionStatus.Ready, timeout.Token));
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Log.Warn("route", $"Playback switch failed ({e.GetType().Name})"); }
        if (_outputSwitch == timeout) _outputSwitch = null;
        if (_outputRoute != watch) return;
        _outputAction = result is AudioEndpoints.PlaybackChange.Unavailable or AudioEndpoints.PlaybackChange.Pending ? "settings" : "idle";
        if (result == AudioEndpoints.PlaybackChange.Selected) _playbackOutput = null;
        SendOutputRoute(address);
        watch.Refresh();
    }

#endif

    private void UpdateNowPlayingWatch(bool replay = false)
    {
#if PAIRSIDE_LIVE
        UpdateRoomMeter();
#endif
        if (!MainLive || !_mainInitSent || _main!.WindowState == FormWindowState.Minimized)
        {
            _outputRoute?.Dispose();
            _outputRoute = null;
#if PAIRSIDE_LIVE
            _outputSwitch?.Cancel();
            _nowPlaying?.Dispose();
            _nowPlaying = null;
#endif
            return;
        }
        var attached = _connections.Session;
        ulong address = attached?.Address ?? Selected() ?? 0;
        int controlSession = 0;
        Func<bool>? stillConnected = null;
#if PAIRSIDE_LIVE
        if (TrayVolumeEnabled && attached is { State.Status: SessionStatus.Ready })
        {
            controlSession = attached.ConnectionId;
            stillConnected = () => _connections.Session == attached && attached.State.Status == SessionStatus.Ready;
        }
#endif
        if (_outputRoute?.Address != address || _outputRoute.ControlSession != controlSession)
        {
#if PAIRSIDE_LIVE
            _outputSwitch?.Cancel();
#endif
            _outputRoute?.Dispose();
            _playbackOutput = null;
            _outputAction = "idle";
            _outputRoute = new OutputRouteWatch(address, _ui, output =>
            {
                if (output != null && output == _playbackOutput && output.VolumeToken == 0) return;
                if (_playbackOutput?.Id != output?.Id && _outputAction == "settings") _outputAction = "idle";
                _playbackOutput = output;
                SendOutputRoute(address);
            }, controlSession, stillConnected);
        }
        else
        {
            if (replay) SendOutputRoute(address);
            // A volume row appearing resizes the tray. The endpoint watcher
            // already tracks route changes, so a resize needs no second scan.
            if (controlSession == 0 || replay) _outputRoute.Refresh();
        }
#if PAIRSIDE_LIVE
        // The full window also needs media state in Sound, Microphone and search.
        // A flyout without player controls needs neither metadata nor cover art.
        bool showPlayer = !_mainCompact || ((_prefs.QuickControls ?? UiPrefs.DefaultQuickControls) & 8) != 0;
        if (!showPlayer || _connections.Session is not { State.Status: SessionStatus.Ready })
        {
            bool clearPlayer = _nowPlaying != null;
            _nowPlaying?.Dispose();
            _nowPlaying = null;
            if (clearPlayer) PostMain("""{"type":"nowPlaying","media":null}""");
            return;
        }
        if (_nowPlaying is null)
        {
            PostMain("""{"type":"nowPlaying","media":null}""");
            _nowPlaying = new NowPlayingWatch(_ui, PostMain, _earPause.Media);
            _nowPlaying.Start();
        }
        else if (replay)
        {
            _nowPlaying.Replay();
        }
#endif
    }
}
