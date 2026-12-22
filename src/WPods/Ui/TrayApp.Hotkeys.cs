using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using WPods.Audio;
using WPods.Core;
using WPods.Nearby;
using Shortcut = WPods.Core.Shortcut;

namespace WPods.Ui;

// Global hotkeys: running their actions, the notification window that confirms them, and the Hotkeys page.
internal sealed partial class TrayApp
{
    private const int OsdMarginDip = 24;
    private const int VkF13 = 0x7C;
    private const int VkF24 = 0x87;

    // Stem order of the home page and the AirPods' own settings.
    private static readonly ListeningMode[] NoiseOrder =
        [ListeningMode.Off, ListeningMode.Transparency, ListeningMode.Adaptive, ListeningMode.NoiseCancellation];

    private sealed record OsdItem(string Icon, string Title, string Detail, string Tone);

    private sealed record Outcome(OsdItem Item, Sounds.Cue? Cue);

    private readonly System.Windows.Forms.Timer _osdTimer = new();
    private Hotkeys _hotkeys = null!;
    private PopupWindow? _osd;
    private bool _osdShown;
    private bool _osdSuspendPending;
    private Size _osdSize;
    // Monitor the notification shows on, kept while it stays up so new content doesn't move it.
    private Point? _osdAnchor;
    // Last notification sent, posted again if the page loads after it; its number tells a stale "osdHidden" apart.
    private string? _osdMessage;
    private int _osdSeq;
    // Mode the attached pair had before its current one, for a second press of a mode's hotkey.
    private AapSession? _modesSession;
    private ListeningMode? _noiseLast;
    private ListeningMode? _noisePrevious;
    private MicMode? _micLast;
    private MicMode? _micPrevious;

    private void StartHotkeys()
    {
        _hotkeys = new Hotkeys(_host);
        _hotkeys.Apply(Hotkeys.Effective(_settings.Hotkeys));
        _osdTimer.Tick += OnOsdTimer;
    }

    private void OnHotKey(int id)
    {
        if (id == HostWindow.PopupHotKeyId)
        {
            FocusPopup();
        }
        else if (!_exiting)
        {
            RunHotkey(id);
        }
    }

    // Groups run one after another; the notification shows each as pending, then its result.
    private async void RunHotkey(int id)
    {
        List<List<string>> groups = _hotkeys.Resolve(id, out bool conflicted);
        Log.Info("hotkeys", $"pressed: [{string.Join("; ", groups.Select(g => string.Join(',', g)))}]{(conflicted ? " (conflicting actions skipped)" : "")}");
        var items = new List<OsdItem?>();
        Sounds.Cue? cue = null;
        if (groups.Count == 0 && conflicted)
        {
            Outcome fail = Fail(Text("app.name"), Text("osd.conflict"));
            items.Add(fail.Item);
            cue = fail.Cue;
            ShowOsd(items);
        }
        foreach (List<string> group in groups)
        {
            string setting = Hotkeys.SettingOf(group[0]);
            if (setting == "window")
            {
                ToggleMainFromHotkey(group[0] == "window.quick");
                continue;
            }
#if PAIRSIDE_LIVE
            if (setting == "spatial")
            {
                if (SpotifyOwnsMotion && _spotifyHasPose) _headMotionTest?.RecenterAudio();
                continue;
            }
#endif
            int slot = items.Count;
            items.Add(null);
            void Pending(OsdItem item)
            {
                items[slot] = item;
                ShowOsd(items);
            }
            Outcome outcome = setting switch
            {
                "connection" => await ConnectionAsync(group, Pending),
                "noise" => await NoiseAsync(group[0], Pending),
                "mic" => await MicAsync(group[0], Pending),
                _ => await ToggleAsync(setting, group, Pending),
            };
            items[slot] = outcome.Item;
            // One sound per press, from the first group in Actions order: noise control (the AirPods' own chime when
            // it worked), then mic modes, then on/off settings.
            if (slot == 0)
            {
                cue = outcome.Cue;
            }
            ShowOsd(items);
        }
        if (cue is { } sound && _settings.Hotkeys.Sounds)
        {
            Sounds.Play(sound);
        }
    }

    private static Outcome Fail(string title, string reason) => new(new OsdItem("warning", title, reason, "fail"), Sounds.Cue.Error);

    // ---- Noise control ----

    private async Task<Outcome> NoiseAsync(string action, Action<OsdItem> pending)
    {
        string group = Text("nc.title");
        if (_connections.Session is not { } session)
        {
            return Fail(group, Text("osd.notConnected"));
        }
        DeviceState s = session.State;
        DeviceCapabilities caps = s.Capabilities;
        if ((caps & DeviceCapabilities.ListeningMode) == 0)
        {
            return Fail(group, Text("osd.notSupported"));
        }
        ListeningMode? current = s.ListeningMode;
        ListeningMode target;
        if (action == "noise.cycle")
        {
            target = NextNoise(session, current ?? ListeningMode.NoiseCancellation);
        }
        else
        {
            target = action switch
            {
                "noise.off" => ListeningMode.Off,
                "noise.transparency" => ListeningMode.Transparency,
                "noise.adaptive" => ListeningMode.Adaptive,
                _ => ListeningMode.NoiseCancellation,
            };
            if (target == ListeningMode.Off && !s.SupportsListeningMode(target))
            {
                return Fail(NoiseName(target), Text("osd.offNotAllowed"));
            }
            if (!s.SupportsListeningMode(target))
            {
                return Fail(NoiseName(target), Text("osd.notSupported"));
            }
            if (current == target)
            {
                target = _noisePrevious is { } previous && previous != target && s.SupportsListeningMode(previous) ? previous : NextNoise(session, target);
            }
        }
        if (NoiseBlocked(s, target) is { } reason)
        {
            return Fail(NoiseName(target), Text(reason));
        }
        var done = new OsdItem(NoiseIcon(target), NoiseName(target), group, "mode");
        pending(done with { Tone = "pending" });
        bool ok = await RunCommandAsync((x, ct) => x.SetListeningModeAsync(target, ct), Dirty.ListeningMode, toast: false);
        // The AirPods play their own chime for a new listening mode.
        return ok ? new Outcome(done, null) : Fail(NoiseName(target), Text("toast.noResponse"));
    }

    // The next mode after `from` in the stored press-and-hold cycle, as a stem press would pick it.
    private ListeningMode NextNoise(AapSession session, ListeningMode from)
    {
        StemModes cycle = _settings.GetStemModes(session.Address);
        int start = Array.IndexOf(NoiseOrder, from);
        for (int i = 1; i <= NoiseOrder.Length; i++)
        {
            ListeningMode mode = NoiseOrder[(start + i) % NoiseOrder.Length];
            if ((cycle & StemOf(mode)) != 0 && session.State.SupportsListeningMode(mode))
            {
                return mode;
            }
        }
        return from;
    }

    private static StemModes StemOf(ListeningMode mode) => mode switch
    {
        ListeningMode.Off => StemModes.Off,
        ListeningMode.Transparency => StemModes.Transparency,
        ListeningMode.Adaptive => StemModes.Adaptive,
        _ => StemModes.NoiseCancellation,
    };

    // The home page's rules: no change with both AirPods out of the ears, and Noise Cancellation or Adaptive need both
    // in unless "Noise cancellation with one AirPod" is on. Returns the label key of the reason.
    private static string? NoiseBlocked(DeviceState s, ListeningMode target)
    {
        if (Models.FromModelNumber(s.ModelNumber)?.SingleBattery == true)
        {
            return null;
        }
        DeviceState ears = s.EarSource;
        EarStatus? left = ears.LeftEar;
        EarStatus? right = ears.RightEar;
        static bool Away(EarStatus? ear) => ear is EarStatus.OutOfEar or EarStatus.InCase or EarStatus.Disconnected;
        bool outOfEar = Away(left) && Away(right);
        if (outOfEar)
        {
            return "nc.outOfEarNote";
        }
        if (target is not (ListeningMode.NoiseCancellation or ListeningMode.Adaptive) || s.OneBudAnc == true)
        {
            return null;
        }
        return (left == EarStatus.InEar && Away(right)) || (right == EarStatus.InEar && Away(left))
            ? "nc.oneBudNote" : null;
    }

    private string NoiseName(ListeningMode mode) => Text("nc." + MessageWriter.Camel(mode));

    private static string NoiseIcon(ListeningMode mode) => mode switch
    {
        ListeningMode.Off => "nc-off",
        ListeningMode.Transparency => "nc-transparency",
        ListeningMode.Adaptive => "nc-adaptive",
        _ => "nc-anc",
    };

    // ---- Mic modes ----

    private async Task<Outcome> MicAsync(string action, Action<OsdItem> pending)
    {
        string group = Text("mic.mode");
        if (_connections.Session is not { } session)
        {
            return Fail(group, Text("osd.notConnected"));
        }
        MicConfig config = _settings.Mic;
        HostSettings host = _settings.Get(session.Address);
        MicMode current = config.EffectiveMode(host.MicMode);
        MicMode target;
        if (action == "mic.cycle")
        {
            if (config.Modes.Count < 2)
            {
                return Fail(group, Text("osd.oneMicMode"));
            }
            target = NextMic(config, current);
        }
        else
        {
            target = action switch
            {
                "mic.standard" => MicMode.Standard,
                "mic.voiceIsolation" => MicMode.VoiceIsolation,
                _ => MicMode.WideSpectrum,
            };
            if (!config.Modes.Contains(target))
            {
                return Fail(MicName(target), Text("osd.micModeOff").Replace("{mode}", MicName(target), StringComparison.Ordinal));
            }
            if (current == target)
            {
                target = _micPrevious is { } previous && previous != target && config.Modes.Contains(previous) ? previous : NextMic(config, target);
            }
        }
        var done = new OsdItem(MicIcon(target), MicName(target), group, "mode");
        pending(done with { Tone = "pending" });
        bool ok = await ApplyHostSettingsAsync(session.Address, h => h with { MicMode = target }, toast: false);
        SendHostSettings(session.Address);
        if (!ok)
        {
            return Fail(MicName(target), Text("osd.notConnected"));
        }
        return new Outcome(done, target switch
        {
            MicMode.Standard => Sounds.Cue.Standard,
            MicMode.VoiceIsolation => Sounds.Cue.VoiceIsolation,
            _ => Sounds.Cue.WideSpectrum,
        });
    }

    // Home page order: Standard, Voice Isolation, Wide Spectrum.
    private static MicMode NextMic(MicConfig config, MicMode from)
    {
        MicMode[] all = MicConfig.AllModes;
        int start = Array.IndexOf(all, from);
        for (int i = 1; i <= all.Length; i++)
        {
            MicMode mode = all[(start + i) % all.Length];
            if (config.Modes.Contains(mode))
            {
                return mode;
            }
        }
        return from;
    }

    private string MicName(MicMode mode) => Text("mic." + MessageWriter.Camel(mode));

    private static string MicIcon(MicMode mode) => mode switch
    {
        MicMode.Standard => "mic-standard",
        MicMode.VoiceIsolation => "mic-voice",
        _ => "mic-wide",
    };

    // ---- On/off settings ----

    // A group is "x.on", "x.off" or both (the same hotkey toggles).
    private async Task<Outcome> ToggleAsync(string setting, List<string> group, Action<OsdItem> pending)
    {
        (string title, string icon) = setting switch
        {
            "mixer" => (Text("mixer.title"), "mixer"),
            "lowLatency" => (Text("windows.latency"), "latency"),
            "lowLatencyMic" => (Text("windows.latencyMic"), "mic"),
            "handsFree" => (Text("hotkeys.handsFree"), "hands-free"),
            "conversation" => (Text("features.conversation"), "conversation"),
            "hearingAid" => (Text("features.hearingAid"), "ear"),
            _ => (Text("hearing.mediaAssist"), "media-assist"),
        };
        AapSession? session = _connections.Session;
        if (setting != "mixer" && session is null)
        {
            return Fail(title, Text("osd.notConnected"));
        }
        DeviceState? s = session?.State;
        DeviceCapabilities caps = s?.Capabilities ?? DeviceCapabilities.None;
        DeviceCapabilities hearing = setting switch
        {
            "hearingAid" => DeviceCapabilities.HearingAid,
            "mediaAssist" => DeviceCapabilities.MediaAssist,
            _ => DeviceCapabilities.None,
        };
        if (hearing != DeviceCapabilities.None && (caps & hearing) != 0 && s!.HearingAidEnrolled != true)
        {
            return Fail(title, Text("hearing.setup"));
        }
        HostSettings host = session is null ? HostSettings.Default : _settings.Get(session.Address);
        bool? current = setting switch
        {
            "mixer" => _settings.Mixer.Enabled,
            "lowLatency" => host.LowLatency,
            "lowLatencyMic" when Models.HasStereoMic(s!.ModelNumber) => host.LowLatencyMic,
            "handsFree" => !host.DisableHandsFree,
            "conversation" when (caps & DeviceCapabilities.ConversationAwareness) != 0 => s!.ConversationAwareness == true,
            "hearingAid" when (caps & DeviceCapabilities.HearingAid) != 0 => s!.HearingAidEnabled,
            "mediaAssist" when (caps & DeviceCapabilities.MediaAssist) != 0 && s!.MediaAssistMedia is { } media => media,
            _ => null,
        };
        if (current is not { } was)
        {
            return Fail(title, Text("osd.notSupported"));
        }
        bool on = group.Count == 2 ? !was : group[0].EndsWith(".on", StringComparison.Ordinal);
        var done = new OsdItem(icon, title, Text(on ? "osd.on" : "osd.off"), on ? "on" : "off");
        // A Hands-Free change still applying: this press only shows it; the running change reports its result.
        if (setting == "handsFree" && _handsFreeApplying.ContainsKey(session!.Address))
        {
            return new Outcome(done with { Tone = "pending" }, null);
        }
        pending(done with { Tone = "pending" });
        bool ok;
        string failure = "toast.noResponse";
        switch (setting)
        {
            case "mixer":
                _mixer.SetEnabled(on);
                SendMixer();
                ok = true;
                break;
            case "lowLatency":
                ok = await ApplyHostSettingsAsync(session!.Address, h => h with { LowLatency = on }, toast: false);
                SendHostSettings(session.Address);
                failure = on ? "toast.lowLatencyFailed" : failure;
                break;
            case "lowLatencyMic":
                ok = await ApplyHostSettingsAsync(session!.Address, h => h with { LowLatencyMic = on }, toast: false);
                SendHostSettings(session.Address);
                break;
            case "handsFree":
                ok = await ApplyHostSettingsAsync(session!.Address, h => h with { DisableHandsFree = !on }, toast: false);
                SendHostSettings(session.Address);
                failure = "toast.handsFreeFailed";
                break;
            case "conversation":
                ok = await RunCommandAsync((x, ct) => x.SetConversationAwarenessAsync(on, ct), Dirty.Settings, toast: false);
                break;
            case "hearingAid":
                ok = await RunCommandAsync((x, ct) => new ValueTask<bool>(x.SetHearingAidAsync(on, ct)), Dirty.Settings, toast: false);
                break;
            default:
                ok = await RunCommandAsync((x, ct) => new ValueTask<bool>(x.SetMediaAssistMediaAsync(on, ct)), Dirty.Settings, toast: false);
                break;
        }
        return ok ? new Outcome(done, on ? Sounds.Cue.On : Sounds.Cue.Off) : Fail(title, Text(failure));
    }

    private async Task<Outcome> ConnectionAsync(List<string> group, Action<OsdItem> pending)
    {
#if PAIRSIDE_LIVE
        if (group[0] == "connection.playback") return await MovePlaybackHereAsync(pending);
#endif
        ulong attached = _connections.Session?.Address ?? 0;
        var inFlight = _connecting.Concat(_nearby.Offers
            .Where(o => o.State == OfferState.Connecting).Select(o => o.Address));
        ulong address = ConnectionShortcut.Target(attached, _connections.LastUsed, inFlight, _connections.GetDevices().Select(d => d.Address));
        bool busy = _connecting.Contains(address) || _nearby.Offers.Any(o => o.Address == address && o.State == OfferState.Connecting);
        string title = Find(address)?.Name is { Length: > 0 } name ? name : Text("app.name");
        var off = new OsdItem("bluetooth", title, Text("status.notConnected"), "off");
        var on = new OsdItem("bluetooth", title, Text("status.connected"), "on");
        var waiting = new OsdItem("bluetooth", title, Text("status.connecting"), "pending");
        switch (ConnectionShortcut.Resolve(group, attached != 0, busy))
        {
            case ConnectionIntent.AlreadyConnected: return new Outcome(on, null);
            case ConnectionIntent.AlreadyDisconnected: return new Outcome(off, null);
            case ConnectionIntent.Wait: return new Outcome(waiting, null);
            case ConnectionIntent.Cancel:
                if (_connecting.Contains(address)) Cancel(address);
                else _nearby.CancelConnect(address);
                return new Outcome(off, Sounds.Cue.Off);
            case ConnectionIntent.Disconnect:
                return await DisconnectCoreAsync(address) ? new Outcome(off, Sounds.Cue.Off) : Fail(title, Text("toast.disconnectFailed"));
            default:
                if (address == 0) return Fail(title, Text("toast.connectFailed"));
                pending(waiting);
                if (await ConnectCoreAsync(address) is { } failure) return Fail(title, Text("toast." + failure));
                return _connections.Session?.Address == address ? new Outcome(on, Sounds.Cue.On) : new Outcome(off, null);
        }
    }

    private CancellationTokenSource? _movePlayback = null;

#if PAIRSIDE_LIVE
    private bool PlaybackSwitchBusy => _connections.Session?.CallAudio == true || _mic.HandsFreeInUse ||
        _mic.Capturing || _mixer.MonitorSource != null || _micSetupWatch?.Check != null ||
        _micSetupWatch?.SamplePlayback.IsCompleted == false || _micSetupWatch?.SettingDefault == true;

    private ulong PlaybackShortcutTarget() => ConnectionShortcut.MediaTarget(_connections.Session?.Address ?? 0,
        _connections.LastUsed, _devices.Select(d => d.Address));

    private async void BringPlaybackFromTray(ulong target)
    {
        // A menu can stay open through a reconnect. Never substitute another pair.
        if (_exiting || target == 0 || target != PlaybackShortcutTarget()) return;
        var result = await MovePlaybackHereAsync(item => ShowOsd([item]), target);
        if (!_exiting) ShowOsd([result.Item]);
    }

    // A user gesture only. Do not monitor or imitate a phone, issue transport play,
    // change the call defaults, or try to connect another pair in the background.
    private async Task<Outcome> MovePlaybackHereAsync(Action<OsdItem> pending, ulong requested = 0)
    {
        ulong address = ConnectionShortcut.MediaTarget(_connections.Session?.Address ?? 0, _connections.LastUsed,
            _connections.GetDevices().Select(d => d.Address));
        if (requested != 0 && requested != address) return Fail(Text("app.name"), Text("hotkeys.routeUnchanged"));
        string title = Find(address)?.Name is { Length: > 0 } name ? name : Text("app.name");
        if (address == 0) return Fail(title, Text("hotkeys.selectPair"));
        if (_movePlayback != null || _connecting.Count != 0 || _outputAction == "switching" ||
            !_connections.DisconnectFinished(address).IsCompleted ||
            _nearby.Offers.Any(o => o.State is OfferState.Connecting or OfferState.AutoConnecting))
            return new Outcome(new OsdItem("bluetooth", title, Text("home.switchingOutput"), "pending"), null);
        using var transfer = new CancellationTokenSource(TimeSpan.FromSeconds(16));
        _movePlayback = transfer;
        bool StillWanted() => ConnectionShortcut.CanMovePlayback(address, _connections.Session?.Address ?? 0,
            PlaybackSwitchBusy, transfer.IsCancellationRequested || _exiting);
        Outcome Blocked() => Fail(title, Text(transfer.IsCancellationRequested ? "hotkeys.routeUnchanged" : "hotkeys.inCall"));
        var success = new Outcome(new OsdItem("bluetooth", title, Text("hotkeys.mediaHere"), "on"), null);
        try
        {
            if (!StillWanted()) return Blocked();
            pending(new OsdItem("bluetooth", title, Text("home.switchingOutput"), "pending"));
            var original = await Task.Run(() => AudioEndpoints.ReadPlaybackOutput(address), transfer.Token);
            if (!StillWanted()) return Blocked();
            if (!ReadyForControls(address))
            {
                if (await ConnectCoreAsync(address) is { } failure) return Fail(title, Text("toast." + failure));
            }
            if (!StillWanted() || _connections.Session is not { State.Status: SessionStatus.Ready } session ||
                session.Address != address) return Fail(title, Text("hotkeys.routeUnchanged"));
            bool Current() => StillWanted() && _connections.Session == session &&
                session.State.Status == SessionStatus.Ready && _outputAction != "switching";
            // Windows may publish the new endpoint after the controls become ready.
            // Retry discovery only. Never repeat a default-device write.
            for (int n = 0; n < 8 && Current(); n++)
            {
                var now = await Task.Run(() => AudioEndpoints.ReadPlaybackOutput(address), transfer.Token);
                if (!Current()) break;
                if (now?.OnPair == true) return success;
                if (now != null && (original?.Id != now.Id || AudioEndpoints.IsSpatialVirtualOutput(now.Name))) break;
                if (now?.OnPair == false && original != null)
                {
                    var change = await Task.Run(() => AudioEndpoints.UsePairPlaybackAsync(address, original.Id,
                        Current, transfer.Token));
                    if (change == AudioEndpoints.PlaybackChange.Selected && Current()) return success;
                    if (change != AudioEndpoints.PlaybackChange.Pending) break;
                }
                if (n != 7) await Task.Delay(300, transfer.Token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { Log.Warn("route", $"Media shortcut failed ({error.GetType().Name})"); }
        finally
        {
            _movePlayback = null;
            _outputRoute?.Refresh();
        }
        return Fail(title, Text("hotkeys.routeUnchanged"));
    }
#endif

    private void ToggleMainFromHotkey(bool compact)
    {
        if (_mainShown && _mainCompact == compact && _main!.WindowState != FormWindowState.Minimized && Form.ActiveForm == _main)
        {
            HideMain();
        }
        else
        {
            ShowMain(compact);
        }
    }

    // Called from Flush: remembers the attached pair's previous listening and mic mode.
    private void TrackModes(AapSession? session)
    {
        if (session != _modesSession)
        {
            _modesSession = session;
            _noisePrevious = null;
            _micPrevious = null;
            _noiseLast = session?.State.ListeningMode;
            _micLast = session is null ? null : _settings.Mic.EffectiveMode(_settings.Get(session.Address).MicMode);
            return;
        }
        if (session is null)
        {
            return;
        }
        ListeningMode? noise = session.State.ListeningMode;
        if (noise is not null && noise != _noiseLast)
        {
            _noisePrevious = _noiseLast ?? _noisePrevious;
            _noiseLast = noise;
        }
        MicMode mic = _settings.Mic.EffectiveMode(_settings.Get(session.Address).MicMode);
        if (mic != _micLast)
        {
            _micPrevious = _micLast;
            _micLast = mic;
        }
    }

    // ---- Hotkeys page ----

    // A shortcut needs Ctrl, Alt or Win, so it never takes over typing; F13 to F24 may go alone.
    private static bool TryParseShortcut(JsonElement value, out Shortcut? shortcut)
    {
        shortcut = null;
        if (value.ValueKind == JsonValueKind.Null)
        {
            return true;
        }
        if (value.ValueKind != JsonValueKind.Object
            || !value.TryGetProperty("vk", out JsonElement vkValue) || !vkValue.TryGetInt32(out int vk)
            || !value.TryGetProperty("mods", out JsonElement modsValue) || !modsValue.TryGetInt32(out int mods)
            || vk is <= 0 or >= 0xFF || mods is < 0 or > 0xF)
        {
            return false;
        }
        if ((mods & (int)(NativeUi.ModAlt | NativeUi.ModCtrl | NativeUi.ModWin)) == 0 && vk is < VkF13 or > VkF24)
        {
            return false;
        }
        shortcut = new Shortcut(vk, mods);
        return true;
    }

    private void SetHotkey(string action, Shortcut? shortcut)
    {
        var bindings = new Dictionary<string, Shortcut>(_hotkeys.Bindings);
        if (shortcut is { } s)
        {
            bindings[action] = s;
        }
        else
        {
            bindings.Remove(action);
        }
        SaveHotkeys(_settings.Hotkeys with { Bindings = bindings });
        _hotkeys.Apply(bindings);
        SendHotkeys();
    }

    private void SaveHotkeys(HotkeyConfig config)
    {
        try
        {
            _settings.SetHotkeys(config);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Kept for this session; the next successful save writes it.
            Log.Warn("hotkeys", $"settings not saved: {e.Message}");
        }
    }

    private void SendHotkeys()
    {
        Utf8JsonWriter w = _writer.Begin("hotkeys");
        MessageWriter.WriteHotkeys(w, _hotkeys, _settings.Hotkeys.Sounds);
        PostMain(_writer.End());
    }

    // ---- Notification window ----

    private void ShowOsd(List<OsdItem?> items)
    {
        if (_exiting)
        {
            return;
        }
        Utf8JsonWriter w = _writer.Begin("osd");
        w.WriteNumber("seq", ++_osdSeq);
        w.WriteStartArray("items");
        foreach (OsdItem? item in items)
        {
            if (item is null)
            {
                continue;
            }
            w.WriteStartObject();
            w.WriteString("icon", item.Icon);
            w.WriteString("title", item.Title);
            w.WriteString("detail", item.Detail);
            w.WriteString("tone", item.Tone);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        _osdMessage = _writer.End();
        if (_osd is not { } window)
        {
            CreateOsd();
            return;
        }
        _osdTimer.Stop();
        _osdSuspendPending = false;
        ArmOsd(window);
        window.Pane.Post(_osdMessage);
    }

    // A WebView2 paints only in a shown window, so the window is shown cloaked until the page reports its first frame
    // of the new content (osdReady); a cold page would otherwise flash an empty window.
    private static void ArmOsd(PopupWindow window)
    {
        if (!window.Visible)
        {
            NativeUi.SetWindowInt(window.Handle, NativeUi.DwmwaCloak, 1);
            window.Show();
        }
        window.Pane.SetVisible(true);
    }

    private async void CreateOsd()
    {
        Log.Info("ui", "osd: create");
        var pane = new WebPane(OnOsdMessage, OnPaneFailed, _prefs.ReduceMotion);
        var window = new PopupWindow(PopupBackground, Dark, pane);
        window.ScaleChanged += PlaceOsd;
        window.CloseRequested += HideOsd;
        _osd = window;
        _osdShown = false;
        _osdSize = Size.Empty;
        // A typical size until the page reports its own.
        (Rectangle area, uint dpi) = NativeUi.PrimaryMonitor();
        float scale = dpi / 96f;
        int width = (int)MathF.Round(360 * scale);
        int height = (int)MathF.Round(72 * scale);
        window.Bounds = new Rectangle(area.Left, area.Bottom - height, width, height);
        pane.SetBounds(new Rectangle(0, 0, width, height));
        nint handle = window.Handle;
        ArmOsd(window);
        try
        {
            CoreWebView2Environment environment = await EnvironmentAsync();
            if (!window.IsDisposed)
            {
                await pane.InitializeAsync(environment, handle, "osd.html", PopupBackground);
            }
        }
        catch (Exception e)
        {
            Log.Error("ui", "osd: WebView2 init failed", e);
            _environment = null;
            if (_osd == window)
            {
                DestroyOsd();
            }
        }
    }

    private void OnOsdMessage(WebPane pane, PageMessage m)
    {
        if (_osd?.Pane != pane)
        {
            return;
        }
        switch (m.Type)
        {
            case "ready":
                Utf8JsonWriter w = _writer.Begin("init");
                MessageWriter.WriteLocale(w, _locale);
                WritePrefs(w);
                w.WriteBoolean("visible", _osdShown);
                pane.Post(_writer.End());
                if (_osdMessage is not null)
                {
                    pane.Post(_osdMessage);
                }
                break;
            case "osdSize":
                OnOsdSize(new Size((int)Math.Ceiling(m.Width), (int)Math.Ceiling(m.Height)));
                break;
            case "osdReady" when !_osdShown && _osdMessage is not null:
                Log.Info("ui", $"osd: show ({_osdSize.Width}x{_osdSize.Height} DIPs)");
                _osdShown = true;
                NativeUi.SetWindowInt(_osd!.Handle, NativeUi.DwmwaCloak, 0);
                PostVisibility(pane, true);
                break;
            case "osdHidden" when m.Value.ValueKind == JsonValueKind.Number && m.Value.TryGetInt32(out int seq) && seq == _osdSeq:
                HideOsd();
                break;
        }
    }

    private void OnOsdSize(Size dip)
    {
        _osdSize = dip;
        if (_osd is not { } window || dip.Width <= 0 || dip.Height <= 0)
        {
            return;
        }
        if (!_osdShown)
        {
            _osdAnchor = Cursor.Position;
        }
        PlaceOsd();
        // The page answers osdReady once it painted at this size.
        _writer.Begin("osdPlaced");
        window.Pane.Post(_writer.End());
    }

    // Bottom centre of the work area of the monitor with the mouse pointer, above the taskbar.
    private void PlaceOsd()
    {
        if (_osd is not { } window || _osdSize.IsEmpty)
        {
            return;
        }
        (Rectangle area, uint dpi) = NativeUi.MonitorAt(_osdAnchor ?? Cursor.Position);
        float scale = dpi / 96f;
        int width = (int)Math.Ceiling(_osdSize.Width * scale);
        int height = (int)Math.Ceiling(_osdSize.Height * scale);
        int margin = (int)MathF.Round(OsdMarginDip * scale);
        NativeUi.SetBounds(window.Handle, new Rectangle(area.Left + (area.Width - width) / 2, area.Bottom - margin - height, width, height));
    }

    // The page faded out: cloak it but keep it painted, hide and suspend it after SuspendAfter, destroy it after
    // DestroyAfter.
    private void HideOsd()
    {
        if (_osd is not { } window || !_osdShown)
        {
            return;
        }
        _osdShown = false;
        _osdAnchor = null;
        _osdMessage = null;
        PostVisibility(window.Pane, false);
        NativeUi.SetWindowInt(window.Handle, NativeUi.DwmwaCloak, 1);
        _osdSuspendPending = true;
        _osdTimer.Interval = (int)SuspendAfter.TotalMilliseconds;
        _osdTimer.Start();
    }

    private async void OnOsdTimer(object? sender, EventArgs e)
    {
        _osdTimer.Stop();
        if (_osd is not { } window || _osdShown)
        {
            return;
        }
        if (_osdSuspendPending)
        {
            _osdSuspendPending = false;
            _osdTimer.Interval = (int)(DestroyAfter - SuspendAfter).TotalMilliseconds;
            _osdTimer.Start();
            window.Hide();
            window.Pane.SetVisible(false);
            await window.Pane.SuspendAsync();
            return;
        }
        DestroyOsd();
    }

    private void DestroyOsd()
    {
        if (_osd is not { } window)
        {
            return;
        }
        Log.Info("ui", "osd: destroy");
        window.Hide();
        _osd = null;
        _osdShown = false;
        _osdAnchor = null;
        _osdTimer.Stop();
        window.Destroy();
    }
}
