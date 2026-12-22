using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using WPods.Audio;
using WPods.Core;
using WPods.Nearby;

namespace WPods.Ui;

/// <summary>
/// Owns the UI: tray icon, main window, nearby popup, notifications and the page protocol.
/// Core events only set dirty flags; one posted <see cref="Flush"/> per burst sends the changes from the UI thread.
/// </summary>
internal sealed partial class TrayApp : ApplicationContext
{
    [Flags]
    private enum Dirty
    {
        None = 0,
        Session = 1 << 0,
        Devices = 1 << 1,
        Battery = 1 << 2,
        Ear = 1 << 3,
        ListeningMode = 1 << 4,
        Settings = 1 << 5,
        HeartRate = 1 << 6,
        Status = 1 << 7,
        Mic = 1 << 8,
        Offers = 1 << 9,
        HostSettings = 1 << 10,
        Toast = 1 << 11,
        Caps = 1 << 12,
        Checking = 1 << 13,
        Mixer = 1 << 14,
        CaseBattery = 1 << 15,
    }

    // Main-page messages whose last sent JSON is kept to skip sends that change nothing.
    private enum Sent
    {
        Devices,
        Battery,
        Ear,
        ListeningMode,
        Settings,
        HeartRate,
        Caps,
        Checking,
        Mic,
        Count,
    }

    private sealed record ToastRequest(string Id, ulong Device, string? Code);

    private const int LowBatteryPercent = 10;
    // How long the service must be down without a break before the B1 toast.
    private const int ServiceDownToastMs = 10_000;
    private const char MiddleDot = (char)0xB7;
    private static readonly string[] PartLabels = ["battery.left", "battery.right", "battery.case", "battery.max"];

    private readonly SettingsStore _settings;
    private readonly ConnectionManager _connections;
    private readonly NearbyService _nearby;
    private readonly MicPipeline _mic;
    private readonly EarPause _earPause;
    private readonly ConversationDucker _ducker;
    private readonly Mixer _mixer;
    private readonly Localization _locales;
    private readonly SynchronizationContext _ui;
    private readonly HostWindow _host;
    private readonly NotifyIcon _tray;
    private readonly MessageWriter _writer = new();
    private readonly string?[] _lastSent = new string?[(int)Sent.Count];
    private readonly Lock _hostSettingsLock = new();
    private readonly HashSet<ulong> _hostSettingsDirty = [];
    private readonly bool[] _lowNotified = new bool[4];
    private readonly Dictionary<ulong, NearbyOffer> _offerByAddress = [];
    // Toasts raised together (e.g. on attach) are all shown, in order.
    private readonly ConcurrentQueue<ToastRequest> _toasts = new();
    private readonly ServiceStatus _service = new();
    private readonly System.Windows.Forms.Timer _serviceDownTimer = new() { Interval = ServiceDownToastMs };
    private string _updateError = "";
    // No Bluetooth adapter is connected over USB (B3): the window shows only that.
    private bool _adapterUnsupported;
    private bool _desktopOnly;
    // The service starts only after the Windows restart usbip-win2 needs: the window asks for it.
    private bool _restartPending;

    private UiPrefs _prefs;
    private ResolvedLocale _locale;
    private bool _lightTaskbar;
    private bool _appsLight;
    private AccentRamp? _accent;
    private uint _trayDpi;

    private int _dirty;
    private MicStatus _micSeen;
    private int _lowLatencyFailures;
    private ulong _lastAttached;
    // settings.json could not be loaded: the S1 toast waits for the first page init.
    private bool _settingsResetPending;

    // UI-thread state, refreshed by Flush.
    private AapSession? _session;
    private SessionStatus _sessionStatus;
    private List<KnownDevice> _devices = [];
    private IReadOnlyList<NearbyOffer> _offers = [];
    private MicStatus _micStatus;
    private TrayGlyph _glyph;
    private Icon? _trayIcon;
    private nint _trayIconHandle;
    private bool _exiting;
    // Last device/conn summary written to the log (UI thread).
    private string _connLogged = "";
    private readonly CaseBatteryHistory? _caseHistory = AppIdentity.IsPairside
        ? new(Path.Combine(AppIdentity.Profile, "case-battery.json")) : null;
    private readonly ConnectionActivity? _activity = AppIdentity.IsPairside
        ? new(Path.Combine(AppIdentity.Profile, "connection-activity.json"), TimeProvider.System) : null;
    private readonly System.Windows.Forms.Timer _activityTimer = new() { Interval = 60_000 };

    private void UpdateActivity(bool checkpoint)
    {
        if (checkpoint) CheckpointCaseBattery();
        if (_activity is null) return;
        var active = _connections.Session;
        var changed = _activity.Update(active?.State.Status == SessionStatus.Ready ? active.Address : null);
        if (!changed && !checkpoint) return;
        _activity.Save();
        if (MainLive) SendActivity();
    }

    private void CheckpointCaseBattery()
    {
#if PAIRSIDE_LIVE
        CollectBatteryHistory(checkpoint: true);
#endif
        if (_session?.State.LastCaseReading is { } latest)
            _caseHistory?.Observe(_session.Address, latest);
        _caseHistory?.Save();
    }

    private void SendActivity()
    {
        if (_activity is null) return;
        var writer = _writer.Begin("connectionActivity");
        _activity.Write(writer);
        PostMain(_writer.End());
    }

    public TrayApp(SettingsStore settings, ConnectionManager connections, NearbyService nearby, MicPipeline mic, EarPause earPause,
        LowLatencyKeepAlive keepAlive, ConversationDucker ducker, Mixer mixer, Localization locales, bool startHidden)
    {
        _settings = settings;
        _connections = connections;
        _nearby = nearby;
        _mic = mic;
        _earPause = earPause;
        _ducker = ducker;
        _mixer = mixer;
        _locales = locales;
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        _ui = SynchronizationContext.Current!;
#if PAIRSIDE_LIVE
        InitSpotify();
        _batteryTimeline.Load(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
#endif
        _prefs = settings.Ui;
#if PAIRSIDE_LIVE
        if (_prefs.PulseFeedToken is { Length: 48 } token && token.All(Uri.IsHexDigit)) StartPulseFeed(token);
#endif
        _locale = locales.Resolve(_prefs.Language);
        Log.Info("ui", $"start: hidden={startHidden}, language={_prefs.Language} -> {_locale.Code}, theme={_prefs.Theme}");
        _lightTaskbar = WindowsTheme.TaskbarUsesLight();
        _appsLight = WindowsTheme.AppsUseLight();
        _accent = WindowsTheme.ReadAccent();
        _trayDpi = NativeUi.PrimaryMonitor().Dpi;
        _micStatus = mic.Status;
        _micSeen = _micStatus;
#if PAIRSIDE_LIVE
        using Stream appIconData = typeof(TrayApp).Assembly.GetManifestResourceStream("Pairside.ico")!;
        _appIcon = new Icon(appIconData);
#else
        _appIcon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!)!;
#endif
        _host = new HostWindow(OnColorsChanged, OnDisplayChanged, OnHotKey);
#if PAIRSIDE_LIVE
        _host.SystemSuspending += _earPause.OnSystemSuspend;
        _host.SystemResumed += _earPause.OnSystemResume;
#endif
        _host.SystemResumed += _nearby.OnSystemResume;
        StartHotkeys();
        if (_activity is not null)
        {
            _activityTimer.Tick += (_, _) => UpdateActivity(true);
            _activityTimer.Start();
        }
        _hideTimer.Tick += OnHideTimer;
        _micSetupTimer.Tick += OnMicSetupTick;
        _headphoneLevelTimer.Tick += OnHeadphoneLevelTick;
        _caseFinderTimer.Tick += OnCaseFinderTick;
        _popupTimer.Tick += OnPopupTimer;
        _tray = new NotifyIcon();
        _tray.MouseClick += OnTrayClick;

        connections.Attached += OnAttached;
        connections.Ready += OnConnectReady;
#if PAIRSIDE_LIVE
        earPause.Media.Decision += connections.Timeline.Record;
#endif
        connections.Detached += OnDetached;
        connections.DevicesChanged += () => MarkDirty(Dirty.Devices);
        connections.LinkChanged += OnLinkChanged;
        connections.HandsFreeFailed += (address, _) => QueueToast("handsFreeFailed", address);
        connections.HandsFreeChanging += (address, applying) => _ui.Post(_ => SetHandsFreeApplying(address, applying), null);
        settings.HostSettingsChanged += OnHostSettingsChanged;
        mic.StatusChanged += OnMicStatus;
        mic.StageChanged += OnMicStage;
        mic.StageStopped += address => QueueToast("micModeStopped", address, "M3");
        keepAlive.Failed += OnLowLatencyFailed;
        mixer.Changed += () => MarkDirty(Dirty.Mixer);
        nearby.OffersChanged += () => MarkDirty(Dirty.Offers);
        nearby.CaseBatteryChanged += () => MarkDirty(Dirty.CaseBattery);
        nearby.NearbyChanged += () => MarkDirty(Dirty.Devices);
        Program.ActivationRequested += () => _ui.Post(static s => ((TrayApp)s!).ShowMain(), this);
        _service.Changed += state => _ui.Post(_ => OnServiceState(state), null);
        _serviceDownTimer.Tick += OnServiceDownTimer;
        _settingsResetPending = settings.LoadFailed;
        // Parity shows the service that actually answered. Never forward the
        // upstream update feed into Parity's independent release channel.
        if (AppIdentity.IsPairside)
        {
            _service.ActiveVersionChanged += () => _ui.Post(_ => SendUpdate(), null);
        }
        else
        {
            _service.UpdateChanged += info => _ui.Post(_ => OnUpdate(info), null);
        }

        _devices = connections.GetDevices();
        UpdateTray();
        _tray.Visible = true;
        if (!startHidden)
        {
            ShowMain();
        }
        _service.Start();
    }

    private bool MainLive => _main is { Pane.Ready: true } && _mainShown;

    // ---- Thread-pool side: record what changed, post one flush per burst ----

    private void MarkDirty(Dirty dirty)
    {
        if (Interlocked.Or(ref _dirty, (int)dirty) == 0)
        {
            _ui.Post(static s => ((TrayApp)s!).Flush(), this);
        }
    }

    private void QueueToast(string id, ulong device, string? code = null)
    {
        string codeTag = code is null ? "" : $" code={code}";
        Log.Info("ui", $"toast queued: {id} device={Mac.Format(device)}{codeTag}");
        _toasts.Enqueue(new ToastRequest(id, device, code));
        MarkDirty(Dirty.Toast);
    }

    private void OnAttached(AapSession session)
    {
        session.Changed += OnSessionChanged;
        Volatile.Write(ref _lastAttached, session.Address);
        MarkDirty(Dirty.Session);
    }

    private void OnConnectReady(AapSession session)
    {
        lock (_linkLock)
        {
            if (_readyWaits.Remove(session.Address, out TaskCompletionSource? wait))
            {
                wait.TrySetResult();
            }
        }
    }

    private void OnDetached(AapSession session)
    {
        session.Changed -= OnSessionChanged;
        MarkDirty(Dirty.Session);
    }

    private void OnSessionChanged(DeviceChange change)
    {
        Dirty dirty = Dirty.None;
        // Shown pod-saved values depend on "checking", so they are resent whenever it may end.
        if ((change & DeviceChange.Connection) != 0)
        {
            dirty |= Dirty.Status | Dirty.ListeningMode | Dirty.Settings;
        }
        if ((change & DeviceChange.Identity) != 0)
        {
            dirty |= Dirty.Devices;
        }
        if ((change & DeviceChange.Battery) != 0)
        {
            dirty |= Dirty.Battery;
        }
        if ((change & DeviceChange.Ear) != 0)
        {
            dirty |= Dirty.Ear;
        }
        if ((change & DeviceChange.ListeningMode) != 0)
        {
            dirty |= Dirty.ListeningMode;
        }
        if ((change & DeviceChange.Settings) != 0)
        {
            dirty |= Dirty.Settings;
        }
        if ((change & DeviceChange.HeartRate) != 0)
        {
            dirty |= Dirty.HeartRate;
        }
        if ((change & DeviceChange.Capabilities) != 0)
        {
            dirty |= Dirty.Caps;
        }
        if ((change & DeviceChange.InitialReport) != 0)
        {
            dirty |= Dirty.Checking | Dirty.ListeningMode | Dirty.Settings;
        }
        if ((change & DeviceChange.StemModes) != 0)
        {
            dirty |= Dirty.Devices;
        }
        if (dirty != Dirty.None)
        {
            MarkDirty(dirty);
        }
    }

    // CM notification thread. A link coming up ends a user connect's wait; a drop is only a status change.
    private void OnLinkChanged(ulong address, bool up)
    {
        if (up)
        {
            lock (_linkLock)
            {
                if (_linkWaits.Remove(address, out TaskCompletionSource? wait))
                {
                    Log.Info("ui", $"link up {Mac.Format(address)}: user connect link wait completed");
                    wait.TrySetResult();
                }
            }
        }
        MarkDirty(Dirty.Devices);
    }

    private void OnHostSettingsChanged(ulong address, HostSettings settings)
    {
        lock (_hostSettingsLock)
        {
            _hostSettingsDirty.Add(address);
        }
        // The Mixer shows a pair's Hands-Free mic only while its Hands-Free is enabled.
        MarkDirty(Dirty.HostSettings | Dirty.Mixer);
    }

    // Under MicPipeline's lock. Entering Problem while an app captures shows a toast with the fault code.
    private void OnMicStatus(MicStatus status)
    {
        if (status == MicStatus.Problem && _micSeen != MicStatus.Problem && _mic.Capturing)
        {
            QueueToast("micFailed", 0, _mic.FaultCode);
        }
        _micSeen = status;
        MarkDirty(Dirty.Mic);
    }

    // Raised on the thread that applied the setting: on attach or inside SetHostSettingsAsync.
    private void OnLowLatencyFailed()
    {
        Interlocked.Increment(ref _lowLatencyFailures);
        QueueToast("lowLatencyFailed", Volatile.Read(ref _lastAttached));
    }

    // ---- UI thread ----

    // Service state changes in order; NotRunning toasts only once it has lasted ServiceDownToastMs.
    private void OnServiceState(ServiceState state)
    {
        if (_exiting)
        {
            return;
        }
        _serviceDownTimer.Stop();
        if (BluetoothServiceIdentity.IsParity)
        {
            _nearby.SetHardwareControlsAvailable(state == ServiceState.Running);
        }
        bool unsupported = state == ServiceState.Unsupported && _service.Detail == "not-usb";
        bool desktopOnly = _service.Detail is "not-installed" or "conflicting-service";
        if (unsupported != _adapterUnsupported || desktopOnly != _desktopOnly)
        {
            _adapterUnsupported = unsupported;
            _desktopOnly = desktopOnly;
            SendAdapter();
            MarkDirty(Dirty.Offers);
        }
        // The service clears the flag when it starts, before its pipe opens.
        bool restartPending = ServiceStatus.WaitsForRestart();
        if (restartPending != _restartPending)
        {
            _restartPending = restartPending;
            SendRestart();
        }
        switch (state)
        {
            case ServiceState.Native:
                QueueToast("bluetoothNative", 0, "B2");
                break;
            case ServiceState.Unsupported when _service.Detail == "usbip-missing":
                // A broken install: reinstalling brings usbip-win2 back.
                QueueToast("serviceDown", 0, "B1");
                break;
            case ServiceState.NotRunning:
                if (_service.Detail != "not-installed") _serviceDownTimer.Start();
                break;
            case ServiceState.Updating:
                Log.Info("ui", "an update is being installed: closing (the service reopens WPods)");
                Exit();
                break;
        }
    }

    private void OnUpdate(UpdateInfo info)
    {
        if (_exiting)
        {
            return;
        }
        if (info.Error != _updateError)
        {
            _updateError = info.Error;
            if (info.Error.Length > 0)
            {
                QueueToast("updateFailed", 0, info.Error);
            }
        }
        if (info.Status == UpdateStatus.Installing)
        {
            Log.Info("ui", "an update is being installed: closing (the service reopens WPods)");
            Exit();
            return;
        }
        SendUpdate();
    }

    private void OnServiceDownTimer(object? sender, EventArgs e)
    {
        _serviceDownTimer.Stop();
        // After a first install the service waits for the restart usbip-win2 needs: not an error.
        if (ServiceStatus.WaitsForRestart())
        {
            QueueToast("restartToFinish", 0);
            return;
        }
        QueueToast("serviceDown", 0, "B1");
    }

    private void Flush()
    {
        var dirty = (Dirty)Interlocked.Exchange(ref _dirty, 0);
        if (_exiting)
        {
            return;
        }
        // Shown, not attached: an automatic re-attach after no initial report keeps showing the closed session.
        AapSession? session = _connections.ShownSession;
        if (session != _session)
        {
            Log.Info("ui", $"session {(_session is null ? "none" : Mac.Format(_session.Address))} -> {(session is null ? "none" : Mac.Format(session.Address))}");
            _session = session;
            _sessionStatus = SessionStatus.Initializing;
            // An automatic re-attach of the same pair keeps the low-battery state: no repeated toast.
            if (session?.State.IsCarryOver != true)
            {
                Array.Clear(_lowNotified);
            }
            dirty |= Dirty.Session | Dirty.Devices | Dirty.Status;
        }
        if ((dirty & Dirty.Offers) != 0)
        {
            // No nearby offers while the adapter cannot be used.
            _offers = _adapterUnsupported || _desktopOnly ? [] : _nearby.Offers;
            _offerByAddress.Clear();
            foreach (NearbyOffer offer in _offers)
            {
                _offerByAddress[offer.Address] = offer;
            }
            dirty |= Dirty.Devices;
        }
        if ((dirty & Dirty.Devices) != 0)
        {
            _devices = _connections.GetDevices();
        }
        if ((dirty & Dirty.Mic) != 0)
        {
            _micStatus = _mic.Status;
        }
        DeviceState? state = session?.State;
#if PAIRSIDE_LIVE
        if ((dirty & (Dirty.Battery | Dirty.Session | Dirty.CaseBattery | Dirty.Devices)) != 0)
            CollectBatteryHistory(checkpoint: false);
#endif
        if (_caseHistory is not null && (dirty & (Dirty.Battery | Dirty.Session | Dirty.Devices | Dirty.CaseBattery)) != 0)
        {
            if (session?.State.LastCaseReading is { } sample)
                _caseHistory.Observe(session.Address, sample);
            if ((dirty & (Dirty.Devices | Dirty.CaseBattery)) != 0)
                foreach (var device in _devices)
                    if (_nearby.GetCaseBroadcast(device.Address) is { Battery.Percent: { } pct } report)
                        _caseHistory.Observe(device.Address, new(pct, report.SeenAt));
        }
        if ((dirty & (Dirty.Session | Dirty.ListeningMode | Dirty.HostSettings | Dirty.Mic | Dirty.Settings)) != 0)
            TrackModes(session);
#if PAIRSIDE_LIVE
        if ((dirty & (Dirty.HeartRate | Dirty.Session | Dirty.Status | Dirty.Ear | Dirty.Devices)) != 0)
            CheckPulseSensor(_connections.Session);
#endif
        if ((dirty & (Dirty.Status | Dirty.Session)) != 0)
        {
            UpdateActivity(false);
            UpdateNowPlayingWatch();
#if PAIRSIDE_LIVE
            UpdatePlaybackFollow();
#endif
        }
        if (state is not null && (dirty & Dirty.Status) != 0)
        {
            if (state.Status != _sessionStatus)
            {
                Log.Info("ui", $"session status {_sessionStatus} -> {state.Status}");
            }
            if (state.Status == SessionStatus.NoResponse && _sessionStatus != SessionStatus.NoResponse)
            {
                SendToast("noResponse", session!.Address);
            }
            _sessionStatus = state.Status;
        }
        if (state is not null && (dirty & (Dirty.Battery | Dirty.Session)) != 0)
        {
            CheckLowBattery(state);
        }
        if ((dirty & (Dirty.Session | Dirty.Status | Dirty.Battery | Dirty.Ear | Dirty.Mic | Dirty.Devices)) != 0)
            UpdateTray();
        if (MainLive)
        {
            SendMainDeltas(dirty, session);
        }
        if ((dirty & Dirty.Offers) != 0)
        {
            UpdatePopup();
        }
        if ((dirty & Dirty.Toast) != 0)
        {
            while (_toasts.TryDequeue(out ToastRequest? toast))
            {
                SendToast(toast.Id, toast.Device, toast.Code);
            }
        }
        if ((dirty & (Dirty.Devices | Dirty.Offers | Dirty.Session | Dirty.Status)) != 0)
        {
            LogConn();
        }
    }

    private void LogConn()
    {
        var text = new StringBuilder();
        foreach (KnownDevice device in _devices)
        {
            text.Append(Mac.Format(device.Address)).Append('=').Append(Conn(device, out _))
                .Append(device.LinkUp ? " (link up" : " (link down").Append(device.HasKeys ? ", keys)" : ", no keys)").Append(' ');
        }
        text.Append("attached=").Append(_session is null ? "none" : Mac.Format(_session.Address) + " " + _sessionStatus);
        text.Append(" offers=").Append(_offers.Count);
        string summary = text.ToString();
        if (summary != _connLogged)
        {
            _connLogged = summary;
            Log.Info("ui", "conn: " + summary);
        }
    }

    private void SendMainDeltas(Dirty dirty, AapSession? session)
    {
        if ((dirty & (Dirty.Devices | Dirty.CaseBattery)) != 0)
        {
            SendDevices();
        }
        if ((dirty & Dirty.Session) != 0)
        {
            Utf8JsonWriter w = _writer.Begin("state");
            MessageWriter.WriteState(w, session);
            PostMain(_writer.End());
            // The snapshot carries every state field: forget what was sent for the previous session.
            Array.Clear(_lastSent, (int)Sent.Battery, (int)Sent.Mic - (int)Sent.Battery);
        }
        else if (session is not null)
        {
            SendStateDeltas(dirty, session, force: false);
        }
        if ((dirty & Dirty.Mic) != 0)
        {
            Utf8JsonWriter w = _writer.Begin("mic");
            w.WriteString("status", MessageWriter.Camel(_micStatus));
            SendMain(Sent.Mic, _writer.End(), force: false);
        }
        if ((dirty & Dirty.Mixer) != 0)
        {
            SendMixer();
        }
        if ((dirty & Dirty.HostSettings) != 0)
        {
            ulong[] addresses;
            lock (_hostSettingsLock)
            {
                addresses = [.. _hostSettingsDirty];
                _hostSettingsDirty.Clear();
            }
            foreach (ulong address in addresses)
            {
                SendHostSettings(address);
            }
        }
    }

    private void SendDevices(bool force = false)
    {
        Utf8JsonWriter w = _writer.Begin("devices");
        WriteDevices(w);
        SendMain(Sent.Devices, _writer.End(), force);
    }

    /// <summary>Resends devices and state even if unchanged, so the page drops an optimistic view.</summary>
    private void SendRealState()
    {
        _lastSent[(int)Sent.Devices] = null;
        MarkDirty(Dirty.Session | Dirty.Devices);
    }

    private void SendStateDeltas(Dirty dirty, AapSession session, bool force)
    {
        DeviceState state = session.State;
        if ((dirty & Dirty.Battery) != 0)
        {
            Utf8JsonWriter w = _writer.Begin("battery");
            MessageWriter.WriteBatteries(w, state);
            SendMain(Sent.Battery, _writer.End(), force);
        }
        if ((dirty & Dirty.Ear) != 0)
        {
            Utf8JsonWriter w = _writer.Begin("ear");
            MessageWriter.WriteEar(w, state);
            SendMain(Sent.Ear, _writer.End(), force);
        }
        if ((dirty & Dirty.ListeningMode) != 0)
        {
            Utf8JsonWriter w = _writer.Begin("listeningMode");
            w.WriteString("id", Mac.Format(session.Address));
            w.WriteNumber("connectionId", session.ConnectionId);
            MessageWriter.WriteListeningMode(w, state);
            SendMain(Sent.ListeningMode, _writer.End(), force);
        }
        if ((dirty & Dirty.Settings) != 0)
        {
            Utf8JsonWriter w = _writer.Begin("settings");
            w.WriteString("id", Mac.Format(session.Address));
            w.WriteNumber("connectionId", session.ConnectionId);
            w.WriteStartObject("settings");
            MessageWriter.WriteSettingFields(w, state);
            w.WriteEndObject();
            SendMain(Sent.Settings, _writer.End(), force);
        }
        if ((dirty & Dirty.HeartRate) != 0)
        {
            Utf8JsonWriter w = _writer.Begin("heartRate");
            MessageWriter.WriteHeartRate(w, state);
            SendMain(Sent.HeartRate, _writer.End(), force);
        }
        if ((dirty & Dirty.Caps) != 0)
        {
            Utf8JsonWriter w = _writer.Begin("caps");
            MessageWriter.WriteCaps(w, state);
            SendMain(Sent.Caps, _writer.End(), force);
        }
        if ((dirty & (Dirty.Status | Dirty.Checking)) != 0)
        {
            Utf8JsonWriter w = _writer.Begin("checking");
            MessageWriter.WriteChecking(w, state);
            SendMain(Sent.Checking, _writer.End(), force);
        }
    }

    private void SendMain(Sent kind, string json, bool force)
    {
        if (!force && _lastSent[(int)kind] == json)
        {
            return;
        }
        _lastSent[(int)kind] = json;
        PostMain(json);
    }

    private void PostMain(string json)
    {
        if (MainLive)
        {
            _main!.Pane.Post(json);
        }
    }

    private void SendHostSettings(ulong address)
    {
        Utf8JsonWriter w = _writer.Begin("hostSettings");
        w.WriteString("id", Mac.Format(address));
        MessageWriter.WriteHost(w, _settings.Get(address));
        w.WriteBoolean("handsFreeApplying", _handsFreeApplying.ContainsKey(address));
        PostMain(_writer.End());
    }

    private void SendMixer()
    {
        Utf8JsonWriter w = _writer.Begin("mixer");
        MessageWriter.WriteMixer(w, _mixer.Devices, _settings, _prefs);
        PostMain(_writer.End());
    }

    private void SendToast(string id, ulong device, string? code = null)
    {
        string codeTag = code is null ? "" : $" code={code}";
        if (!MainLive)
        {
            Log.Info("ui", $"toast {id} device={Mac.Format(device)}{codeTag} dropped (main window not showing)");
            return;
        }
        Log.Info("ui", $"toast {id} device={Mac.Format(device)}{codeTag} shown");
        Utf8JsonWriter w = _writer.Begin("toast");
        w.WriteString("toast", id);
        if (device != 0)
        {
            w.WriteString("device", Mac.Format(device));
        }
        else
        {
            w.WriteNull("device");
        }
        if (code is not null)
        {
            w.WriteString("code", code);
        }
        PostMain(_writer.End());
    }

    private void WriteDevices(Utf8JsonWriter w)
    {
        w.WriteStartArray("devices");
        foreach (KnownDevice device in _devices)
        {
            string conn = Conn(device, out var offer);
            MessageWriter.WriteDevice(w, device, conn, conn == "elsewhere" ? _nearby.GetNearbyBatteries(device.Address) : null, _settings.Get(device.Address),
                _settings.GetPodSettings(device.Address), _settings.GetEarDetection(device.Address),
                _settings.GetAllowOff(device.Address), _settings.GetMicSide(device.Address),
                _connecting.Contains(device.Address) || offer?.State == OfferState.Connecting, _nearby.CaseLidOpen(device.Address),
                _nearby.GetCaseBroadcast(device.Address), _caseHistory?.Get(device.Address), _nearby.GetCaseBudBroadcast(device.Address),
                Models.FromModelNumber(device.ModelNumber) is null ? _nearby.GetObservedModel(device.Address) : null);
        }
        w.WriteEndArray();
        if (_session is { } session)
        {
            w.WriteString("attached", Mac.Format(session.Address));
        }
        else
        {
            w.WriteNull("attached");
        }
    }

    private string Conn(KnownDevice device, out NearbyOffer? offer)
    {
        _offerByAddress.TryGetValue(device.Address, out offer);
        if (device.Attached)
        {
            return "connected";
        }
        if (_connecting.Contains(device.Address) || offer is { State: OfferState.Connecting })
        {
            return "connecting";
        }
        switch (device.Idle)
        {
            case IdleReason.UserDisconnected:
                // Never "reconnecting" after a user Disconnect, even while Windows still has the link up.
                return "notConnected";
            case IdleReason.AttachGaveUp:
                return "attachFailed";
        }
        if (device.LinkUp)
        {
            if (_connections.Session is { } active && active.Address != device.Address) return "available";
            // A link just brought up is being joined if no other pair owns the controls.
            return _connections.IsRetrying(device.Address) ? "reconnecting" : "connecting";
        }
        // Advertising nearby while its link to Windows is down: connected to another device.
        return _nearby.IsNearby(device.Address) ? "elsewhere" : "notConnected";
    }

    private string Text(string key) => _locale.Text(key);

    // ---- Tray icon, tooltip, low-battery notification ----

    private void OnTrayClick(object? sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Right)
        {
            ShowTrayMenu();
            return;
        }
        if (e.Button != MouseButtons.Left)
        {
            return;
        }
        if (_mainShown && _main!.WindowState != FormWindowState.Minimized)
        {
            Log.Info("ui", "tray click: hide window");
            HideMain();
        }
        else
        {
            Log.Info("ui", "tray click: show window");
            ShowMain(compact: true);
        }
    }

    private void UpdateTray()
    {
        int size = NativeUi.GetSystemMetricsForDpi(NativeUi.SmCxSmIcon, _trayDpi);
        TrayGlyph glyph;
        string tip;
        if (_session?.State is not { } state)
        {
            glyph = new TrayGlyph(size, _lightTaskbar, false, IsMax(_connections.LastUsed) ? TrayDevice.Max : TrayDevice.Buds, -1, false, false);
            tip = Text("status.notConnected");
        }
        else
        {
            // After an automatic re-attach, the replaced session's values until this one reports, as on the page.
            DeviceState battery = state.BatterySource;
            DeviceState ear = state.EarSource;
            Battery shown;
            TrayDevice device;
            if (battery.HeadphoneBattery.Percent is not null || IsMax(_session.Address))
            {
                shown = battery.HeadphoneBattery;
                device = TrayDevice.Max;
            }
            else
            {
                Battery left = battery.LeftBattery;
                Battery right = battery.RightBattery;
                bool budsReported = left.Percent is not null || right.Percent is not null;
                bool budsInCase = ear.PrimaryEar == EarStatus.InCase && ear.SecondaryEar == EarStatus.InCase;
                if ((budsInCase || !budsReported) && battery.CaseBattery.Percent is not null)
                {
                    shown = battery.CaseBattery;
                    device = TrayDevice.Case;
                }
                else
                {
                    shown = right.Percent is null || (left.Percent is { } l && l <= right.Percent) ? left : right;
                    device = TrayDevice.Buds;
                }
            }
            glyph = new TrayGlyph(size, _lightTaskbar, true, device, shown.Percent ?? -1, shown.Status == BatteryStatus.Charging,
                _micStatus == MicStatus.Live);
            tip = Tooltip(state);
        }
        if (glyph != _glyph || _trayIcon is null)
        {
            nint handle = TrayIconRenderer.Render(glyph);
            Icon? oldIcon = _trayIcon;
            nint oldHandle = _trayIconHandle;
            _trayIcon = Icon.FromHandle(handle);
            _trayIconHandle = handle;
            _tray.Icon = _trayIcon;
            _glyph = glyph;
            oldIcon?.Dispose();
            if (oldHandle != 0)
            {
                NativeUi.DestroyIcon(oldHandle);
            }
        }
        if (tip != _tray.Text)
        {
            _tray.Text = tip;
        }
    }

    // Two lines: the name, then the reported parts joined by middle dots.
    private string Tooltip(DeviceState state)
    {
        string name = state.Name ?? DeviceName(_session!.Address);
        DeviceState battery = state.BatterySource;
        var parts = new StringBuilder();
        AppendPart(parts, "battery.left", battery.LeftBattery);
        AppendPart(parts, "battery.right", battery.RightBattery);
        AppendPart(parts, "battery.case", battery.CaseBattery);
        AppendPart(parts, "battery.max", battery.HeadphoneBattery);
        string tip = parts.Length == 0 ? name : name + "\n" + parts;
        return tip.Length <= 127 ? tip : tip[..127];
    }

    private void AppendPart(StringBuilder parts, string label, Battery battery)
    {
        if (battery.Percent is not { } pct)
        {
            return;
        }
        if (parts.Length > 0)
        {
            parts.Append(' ').Append(MiddleDot).Append(' ');
        }
        parts.Append(Text(label)).Append(' ').Append(Text("battery.pct").Replace("{pct}", pct.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));
        if (battery.Status == BatteryStatus.Charging)
        {
            parts.Append(' ').Append(Text("battery.charging").ToLowerInvariant());
        }
    }

    // Native menu, rebuilt on each open so labels and the startup check are current.
    private void ShowTrayMenu()
    {
        string? playback = null;
#if PAIRSIDE_LIVE
        ulong target = PlaybackShortcutTarget();
        if (target != 0 && _service.Snapshot().State == ServiceState.Running &&
            !PlaybackSwitchBusy && _connecting.Count == 0 && _movePlayback == null &&
            !(_outputRoute?.Address == target && _playbackOutput?.OnPair == true))
        {
            string name = ConnectionShortcut.MenuName(DeviceName(target));
            playback = name.Length == 0 ? Text("hotkeys.movePlayback") :
                Text("tray.usePlayback").Replace("{name}", name, StringComparison.Ordinal);
        }
#endif
        int choice = TrayMenu.Show(_host.Handle, Text("tray.open"), Text("tray.startup"), StartupRegistration.IsEnabled(), Text("tray.quit"), playback);
        Log.Info("ui", $"tray menu choice {choice}");
        switch (choice)
        {
            case TrayMenu.Open:
                ShowMain();
                break;
#if PAIRSIDE_LIVE
            case TrayMenu.Playback:
                if (playback != null) BringPlaybackFromTray(target);
                break;
#endif
            case TrayMenu.Startup:
                ToggleStartupFromTray();
                break;
            case TrayMenu.Quit:
                Exit();
                break;
        }
    }

    private bool IsMax(ulong address) =>
        _devices.Find(d => d.Address == address) is { } device && (Models.FromModelNumber(device.ModelNumber) ?? Models.Unknown).SingleBattery;

    private string DeviceName(ulong address) => _devices.Find(d => d.Address == address)?.Name ?? Text("app.name");

    // Notifies once per discharge per part; re-armed at LowBatteryPercent or above, or while charging.
    private void CheckLowBattery(DeviceState state)
    {
        int lowest = -1;
        int lowestPct = 0;
        for (int i = 0; i < _lowNotified.Length; i++)
        {
            Battery battery = i switch
            {
                0 => state.LeftBattery,
                1 => state.RightBattery,
                2 => state.CaseBattery,
                _ => state.HeadphoneBattery,
            };
            if (battery.Percent is not { } pct)
            {
                continue;
            }
            if (pct >= LowBatteryPercent || battery.Status == BatteryStatus.Charging)
            {
                _lowNotified[i] = false;
            }
            else if (!_lowNotified[i])
            {
                _lowNotified[i] = true;
                if (lowest < 0 || pct < lowestPct)
                {
                    lowest = i;
                    lowestPct = pct;
                }
            }
        }
        if (lowest < 0)
        {
            return;
        }
        string part = Text(PartLabels[lowest]);
        string text = Text("battery.low")
            .Replace("{name}", state.Name ?? DeviceName(_session!.Address), StringComparison.Ordinal)
            .Replace("{part}", part, StringComparison.Ordinal)
            .Replace("{pct}", lowestPct.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        _tray.ShowBalloonTip(10_000, "", text, ToolTipIcon.None);
    }

    // WebView2 could not start, so no page can show a toast: the tray tells the user (U1).
    private void ShowWebViewFailed()
    {
        string text = Text("toast.webviewFailed").Replace("{code}", "U1", StringComparison.Ordinal);
        _tray.ShowBalloonTip(10_000, "", text, ToolTipIcon.None);
    }

    // ---- Exit (tray menu) ----

    internal void RequestExit()
    {
        Log.Info("app", "installer shutdown signal received");
        _ui.Post(_ => Exit(), null);
    }

    private async void Exit()
    {
        if (_exiting)
        {
            return;
        }
        Log.Info("ui", "exit requested");
        _exiting = true;
        _releaseCheck?.Cancel();
        _movePlayback?.Cancel();
        long startedAt = Environment.TickCount64;
        void Stage(string name) => Log.Info("exit", $"{Environment.TickCount64 - startedAt} ms: {name}");
        // A failed background task must not prevent the remaining cleanup,
        // particularly restoration of the Windows playback route and mic release.
        async Task Finish(string name, Func<Task> finish)
        {
            Stage(name);
            try { await finish(); }
            catch (Exception error) { Log.Error("exit", name, error); }
        }
#if PAIRSIDE_LIVE
        _appleImport?.Cancel();
        _deviceFeed?.Dispose();
        _pulseFeed?.Dispose();
        _pulseFeed = null;
#endif
        await Finish("playback levels", () => { StopHeadphoneLevel(); return _headphoneLevelCompletion; });
        _headphoneLevelTimer.Dispose();
        await Finish("motion", () => { StopHeadMotion(); return _motionStop; });
#if PAIRSIDE_LIVE
        EndPulse(null);
        await Finish("restore playback", ShutdownSpotify);
#endif
        Stage("save activity and close windows");
        _activityTimer.Dispose();
        CheckpointCaseBattery();
        _activity?.Update(null);
        _activity?.Save();
        DestroyPopup();
        DestroyOsd();
        DestroyMain();
        await Finish("release microphone", _mic.ShutdownStreamAsync);
        // After the detach: the Mixer letting go of the mic earlier would START it again in low latency mode.
        await Finish("detach", () => _connections.DisposeAsync().AsTask());
        Stage("release desktop resources");
        _mixer.Dispose();
        _ducker.Dispose();
        _nearby.Dispose();
        _service.Dispose();
        _serviceDownTimer.Dispose();
        _osdTimer.Dispose();
        _micSetupTimer.Dispose();
        _caseFinderTimer.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        _trayIcon?.Dispose();
        _appIcon.Dispose();
        NativeUi.DestroyIcon(_trayIconHandle);
        _host.Dispose();
        Stage("finished");
        Application.Exit();
    }
}
