#if PAIRSIDE_LIVE
using System.Runtime.InteropServices;
using WPods.Audio;
using WPods.Core;

namespace WPods.Ui;

internal sealed partial class TrayApp
{
    private int _connectionCheckRevision;
    private readonly Dictionary<ulong, SpatialPlaybackBuffer.Diagnostics> _lastSpatialPlayback = [];

    private void SendSpatialPlaybackSummary(ulong address)
    {
        if (address == 0 || !MainLive || !_mainInitSent) return;
        var w = _writer.Begin("spatialPlaybackSummary");
        w.WriteString("id", Mac.Format(address));
        if (_lastSpatialPlayback.TryGetValue(address, out var totals))
        {
            w.WriteStartObject("summary");
            w.WriteNumber("shortGaps", totals.ShortGaps);
            w.WriteNumber("discardedFrames", totals.DiscardedFrames);
            w.WriteEndObject();
        }
        else w.WriteNull("summary");
        PostMain(_writer.End());
    }

    private static (bool Known, T? Value) CheckAudio<T>(Func<T?> read, string subject) where T : class
    {
        try
        {
            return (true, read());
        }
        catch (Exception e) when (e is COMException or InvalidCastException or InvalidComObjectException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log.Warn("diagnostics", $"{subject} check failed: 0x{e.HResult:X8}");
            return (false, null);
        }
    }

    private async void ReadConnectionCheck(int request, ulong address)
    {
        int revision = ++_connectionCheckRevision;
        var pane = _main?.Pane;
        var original = _connections.Session;
        SendSpatialPlaybackSummary(address);
        var restart = Task.Run(() => _service.ReadStereoAsync(original?.Address == address ? address : 0));
        var (routes, spatial, radio, inputKind) = await Task.Run(() =>
        {
            var defaults = CheckAudio(() => AudioEndpoints.ReadDefaults(address), "Windows audio endpoints").Value;
            string? input = address == 0 || defaults?.CommunicationsInput == null ? null :
                defaults.HardwareCallInput ? "handsFree" :
                AudioEndpoints.IsVirtualPairMicrophone(defaults.CommunicationsInput.Id, address) ? "stereo" : "other";
            return (defaults, CheckAudio(SpotifyBridge.VirtualOutputId, "Spatial playback device"), ServiceStatus.AdapterModel(), input);
        });
        var lastRestart = await restart;
        if (_exiting || revision != _connectionCheckRevision || !MainLive || _main?.Pane != pane) return;
        var session = _connections.Session;
        var service = _service.Snapshot();
        string status = _restartPending ? "restart" : service.State switch
        {
            ServiceState.Running => "running",
            ServiceState.Native => "native",
            ServiceState.NotRunning when service.Detail == "not-installed" => "appOnly",
            ServiceState.NotRunning => "offline",
            ServiceState.Unsupported when service.Detail == "conflicting-service" => "conflict",
            ServiceState.Unsupported when service.Detail == "usbip-missing" => "missingBridge",
            ServiceState.Unsupported when service.Detail == "not-usb" => "unsupported",
            ServiceState.Unsupported => "noAdapter",
            _ => "checking",
        };
        var w = _writer.Begin("connectionCheck");
        w.WriteNumber("request", request);
        w.WriteString("service", status);
        w.WriteString("serviceVersion", service.Version);
        w.WriteNumber("windowsBuild", Environment.OSVersion.Version.Build);
        bool connected = address != 0 && session?.Address == address && session.State.Status == SessionStatus.Ready;
        w.WriteBoolean("connected", connected);
        if (service.Version.Length > 0) w.WriteString("serviceProvider", BluetoothServiceIdentity.Product);
        if (status == "running" && radio != null) w.WriteString("adapter", radio);
        if (status == "running" && connected && session == original && lastRestart is { Stage: not StereoStage.None } recovery)
        {
            w.WriteStartObject("stereoRestart");
            w.WriteString("stage", recovery.Stage.ToString());
            w.WriteNumber("ageSeconds", recovery.AgeMs / 1000);
            w.WriteNumber("elapsedMs", recovery.ElapsedMs);
            w.WriteEndObject();
        }
        w.WriteString("discovery", address == 0 ? "pairFirst" :
            Find(address)?.HasKeys != true ? "connectFirst" : _nearby.DiscoveryStatus);
        w.WriteBoolean("knownEndpoints", routes != null);
        w.WriteString("playback", routes?.Output?.Name);
        // The watch knows the device container and the current spatial mix.
        // Never infer identity from a friendly name or a previous endpoint.
        if (address != 0 && _outputRoute?.Address == address && routes?.Output is { } actual &&
            _playbackOutput is { OnPair: bool onPair } watched &&
            string.Equals(watched.Id, actual.Id, StringComparison.OrdinalIgnoreCase))
        {
            w.WriteBoolean("playbackOnPair", onPair);
            if (onPair && watched.Silence != AudioEndpoints.PlaybackSilence.None)
                w.WriteString("playbackSilence", watched.Silence == AudioEndpoints.PlaybackSilence.Muted ? "muted" : "zeroVolume");
        }
        w.WriteString("callInput", routes?.CommunicationsInput?.Name);
        if (inputKind != null) w.WriteString("callInputKind", inputKind);
        w.WriteString("callOutput", routes?.CommunicationsOutput?.Name);
        if (routes?.CommunicationsInput?.Muted is bool muted) w.WriteBoolean("callMuted", muted);
        if (routes != null)
        {
            // A Windows endpoint can exist even when its friendly name cannot be read.
            w.WriteStartObject("endpoints");
            w.WriteBoolean("playback", routes.Output != null);
            w.WriteBoolean("callInput", routes.CommunicationsInput != null);
            w.WriteBoolean("callOutput", routes.CommunicationsOutput != null);
            w.WriteEndObject();
        }
        if (spatial.Known) w.WriteBoolean("spatialDevice", spatial.Value != null);
        if (spatial.Known && routes != null)
            w.WriteBoolean("virtualDefaultOutsideParity", WindowsSpatialMix.Same(spatial.Value, routes.Output?.Id) &&
                _spotify?.App.IsWindowsMix != true && !WindowsSpatialMix.Pending);
        w.WriteStartArray("events");
        foreach (var entry in _connections.Timeline.Read(address))
        {
            w.WriteStartObject();
            string kind = entry.Kind.ToString();
            w.WriteString("kind", char.ToLowerInvariant(kind[0]) + kind[1..]);
            w.WriteNumber("time", entry.Time);
            w.WriteNumber("ageSeconds", entry.AgeSeconds);
            w.WriteNumber("count", entry.Count);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        PostMain(_writer.End());
    }
}
#endif
