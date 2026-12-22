using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using WPods.Core;

namespace WPods.Nearby;

public enum OfferState
{
    Offer,
    Connecting,
    AutoConnecting,
    Connected,
    /// <summary>Windows rejected the connect request, no link within 10 s, or attaching failed; Retry = connect again.</summary>
    Failed,
}

/// <summary>One nearby pair offered for connecting.</summary>
public sealed record NearbyOffer(ulong Address, string Name, AirPodsModel Model, PodBatteries Batteries, OfferState State);

internal readonly record struct CaseSignal(double Dbm, long SeenTick, bool Direct)
{
    public const int FreshMs = 20_000;

    public static CaseSignal? Observe(CaseSignal? previous, short rssi, bool direct)
    {
        if (rssi is < -126 or >= 0)
        {
            return previous;
        }
        long now = Environment.TickCount64;
        double level = previous is { } last && now - last.SeenTick < FreshMs
            ? 0.6 * last.Dbm + 0.4 * rssi
            : rssi;
        return new(level, now, direct);
    }
}

/// <summary>
/// Mac-like nearby popup logic. Always scans passively; an advert counts only when its address resolves with the IRK
/// of a paired AirPods that has proximity keys and whose link to Windows is down. An offer appears when that pair's lid
/// opens (first advert with the lid open after closed or unseen) with at least one bud in the case. Closing the lid
/// removes an idle offer. <see cref="Dismiss"/> removes it, and only the next opening shows it again.
/// Single-battery models (AirPods Max) have no lid or case signal: their offer appears when the pair starts advertising
/// after being gone, and a dismissal lasts until it is gone again. 45 s without adverts = gone (offer removed, lid state forgotten).
/// <see cref="OffersChanged"/> fires on thread-pool threads (BLE, CM notification, timer or connect continuation),
/// only on a real change; handlers must not block and should read <see cref="Offers"/>.
/// </summary>
public sealed partial class NearbyService : IDisposable
{
    private const long GoneMs = 45_000;
    private const short LostRssi = -127;
    private const long MissLogIntervalMs = 10_000;
    private const int MaxResolvedAddresses = 256;
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);

    private readonly ConnectionManager _connections;
    // _scanLock is never taken while holding _lock: wpn_ble_stop waits for running callbacks, which take _lock.
    private readonly Lock _lock = new();
    private readonly Lock _scanLock = new();
    private readonly Lock _refreshLock = new();
    private readonly Dictionary<ulong, Pair> _pairs = [];
    // Advertising address -> pair, null = not ours. RPAs rotate about every 15 min, so hits stay cached.
    private readonly Dictionary<ulong, Pair?> _resolved = [];
    private readonly System.Threading.Timer _expiry;
    private GCHandle _self;
    private nint _radioNotify;
    private bool _expiryArmed;
    private bool _disposed;
    private volatile bool _hardwareControlsAvailable = !BluetoothServiceIdentity.IsParity;
    private int _generation;
    private NearbyOffer[] _offers = [];
    // Under _lock: valid proximity adverts that resolve to no paired AirPods, logged as one count per 10 s.
    private int _misses;
    private long _missWindowStart;
    // Under _lock: adverts of a paired AirPods dropped because the encrypted block does not confirm them, same logging.
    private int _drops;
    private long _dropWindowStart;
    private bool _caseFrameSeen;
    private bool _caseFrameRejected;

    public NearbyService(ConnectionManager connections)
    {
        _connections = connections;
        _expiry = new System.Threading.Timer(static state => ((NearbyService)state!).OnExpiry(), this, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>Current offers (immutable snapshot).</summary>
    public IReadOnlyList<NearbyOffer> Offers => Volatile.Read(ref _offers);

    public event Action? OffersChanged;

    /// <summary>
    /// A pair's nearby status or observed case lid changed. Same threading as <see cref="OffersChanged"/>;
    /// handlers must not block.
    /// </summary>
    public event Action? NearbyChanged;

    /// <summary>A battery reading from or about a charging case changed. Raised on the BLE thread.</summary>
    internal event Action? CaseBatteryChanged;

    internal PodBatteries? GetNearbyBatteries(ulong address)
    {
        lock (_lock)
        {
            return _pairs.TryGetValue(address, out Pair? pair) && pair.Nearby ? pair.ObservedBatteries : null;
        }
    }

    internal CaseBroadcast? GetCaseBroadcast(ulong address)
    {
        lock (_lock)
        {
            return _pairs.GetValueOrDefault(address)?.CaseBroadcast;
        }
    }

    internal AirPodsModel? GetObservedModel(ulong address)
    {
        lock (_lock)
        {
            return _pairs.GetValueOrDefault(address)?.ObservedModel;
        }
    }

    internal CaseBudBroadcast? GetCaseBudBroadcast(ulong address)
    {
        lock (_lock)
        {
            return _pairs.GetValueOrDefault(address)?.CaseBudBroadcast;
        }
    }

    internal CaseSignal? GetCaseSignal(ulong address)
    {
        lock (_lock)
        {
            if (!_pairs.TryGetValue(address, out Pair? pair))
            {
                return null;
            }
            long now = Environment.TickCount64;
            if (pair.CaseSignal is { } direct && (now - direct.SeenTick < CaseSignal.FreshMs
                || direct.SeenTick >= (pair.InCaseSignal?.SeenTick ?? long.MinValue)))
            {
                return direct;
            }
            return pair.InCaseSignal;
        }
    }

    /// <summary>
    /// A paired AirPods' case lid opened, or a bud left the case (proximity adverts), whatever the link state. Raised on
    /// the BLE thread on the edge only; handlers must not block. Not raised for single-battery models (no case signal).
    /// </summary>
    public event Action<ulong>? CaseOpened;

    /// <summary>
    /// "Connected to another device": the pair's proximity adverts are seen (resolved with its keys, last one less
    /// than 45 s ago) while its link to Windows is down, unless the last one said both buds are in the closed case.
    /// </summary>
    public bool IsNearby(ulong address)
    {
        lock (_lock)
        {
            return _pairs.TryGetValue(address, out Pair? pair) && pair.Nearby;
        }
    }

    /// <summary>The last observed lid position while the pair is still advertising nearby.</summary>
    public bool? CaseLidOpen(ulong address)
    {
        lock (_lock)
        {
            return _pairs.TryGetValue(address, out Pair? pair) && pair.Present ? pair.LidOpen : null;
        }
    }

    public unsafe void Start()
    {
        Log.Info("nearby", "start");
        _self = GCHandle.Alloc(this);
        _connections.LinkChanged += OnLinkChanged;
        _connections.Ready += OnSessionReady;
        if (AppIdentity.IsPairside) _connections.DisconnectRequested += OnDisconnectRequested;
        _connections.DevicesChanged += Refresh;
        Refresh();
        // A radio that is switched back on (or plugged in) re-arrives as an interface; the helper's watcher has stopped by then.
        _radioNotify = Native.RegisterInterfaceNotification(Native.RadioInterface, GCHandle.ToIntPtr(_self), &OnRadioNotify);
        RestartScan();
    }

    /// <summary>
    /// User clicked Connect (or Retry): asks Windows to connect audio, waits up to 10 s for the link, then switches the
    /// session to this pair. The only place that pages the AirPods.
    /// </summary>
    public Task ConnectAsync(ulong address) => ConnectAsync(address, null);

    public void SetHardwareControlsAvailable(bool available) => _hardwareControlsAvailable = available;

    private async Task ConnectAsync(ulong address, long? automaticCycle)
    {
        using var cancel = new CancellationTokenSource();
        var link = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Pair? pair;
        lock (_lock)
        {
            if (!_hardwareControlsAvailable)
            {
                return;
            }
            if (!_pairs.TryGetValue(address, out pair) || pair.Offer is not { State: OfferState.Offer or OfferState.Failed } offer)
            {
                Log.Info("nearby", $"connect {Mac.Format(address)}: ignored, offer state={pair?.Offer?.State.ToString() ?? "none"}");
                return;
            }
            // A delayed automatic request belongs only to the opening that created it.
            // Leave other active pairs and manual connections in progress alone.
            if (automaticCycle.HasValue && (_disposed || pair.OfferCycle != automaticCycle ||
                offer.State != OfferState.Offer || pair.Reconnect.Held || !_connections.DisconnectFinished(address).IsCompleted ||
                !_connections.Settings.Ui.AutoConnectDevices.Contains(Mac.Format(address)) ||
                _connections.Session != null || _pairs.Values.Any(p => p.LinkUp || p.Link != null)))
                return;
            pair.Link = link;
            pair.ConnectCancellation = cancel;
            // SetLinkUp completes the wait only when the link comes up; a Retry after a failed attach finds it up already.
            if (pair.LinkUp)
            {
                link.TrySetResult();
            }
            pair.Offer = offer with { State = OfferState.Connecting };
            Log.Info("nearby", $"connect {Mac.Format(address)}: offer {offer.State} -> Connecting, linkUp={pair.LinkUp}");
            Publish();
        }
        OffersChanged?.Invoke();
        OfferState result = OfferState.Failed;
        // One 10 s budget for link up and attach. A refused request (hr < 0) still waits: Windows or the AirPods may
        // connect anyway, and only "no link" or "no attach" within the budget is a failure.
        long deadline = Environment.TickCount64 + (long)ConnectTimeout.TotalMilliseconds;
        cancel.CancelAfter(ConnectTimeout);
        bool RequestIsCurrent()
        {
            lock (_lock)
            {
                return !cancel.IsCancellationRequested && _hardwareControlsAvailable && !_disposed && pair.Link == link &&
                    (!automaticCycle.HasValue || (pair.OfferCycle == automaticCycle && !pair.Reconnect.Held &&
                    _connections.DisconnectFinished(address).IsCompleted &&
                    _connections.Settings.Ui.AutoConnectDevices.Contains(Mac.Format(address)) &&
                    (_connections.Session is not { } current || current.Address == address)));
            }
        }
        try
        {
            int? hr = await Task.Run<int?>(() =>
            {
                if (!RequestIsCurrent()) throw new TaskCanceledException();
                lock (_lock)
                    if (pair.LinkUp) return null;
                return NearbyNative.wpn_bt_connect_audio(address);
            }, cancel.Token).ConfigureAwait(false);
            if (hr.HasValue) Log.Info("nearby", $"connect {Mac.Format(address)}: connect audio hr=0x{hr:X8}");
            await link.Task.WaitAsync(cancel.Token).ConfigureAwait(false);
            Log.Info("nearby", $"connect {Mac.Format(address)}: link up, attaching");
            await _connections.ConnectAsync(address, RequestIsCurrent, cancel.Token).ConfigureAwait(false);
            if (RequestIsCurrent() && await WaitForReadyAsync(address, deadline, cancel.Token).ConfigureAwait(false))
            {
                result = OfferState.Connected;
            }
        }
        catch (OperationCanceledException)
        {
            Log.Info("nearby", $"connect {Mac.Format(address)}: cancelled or timed out");
        }
        catch (Exception e)
        {
            // Anything else (e.g. detaching the old session) fails the connect; the offer must not stay Connecting.
            Log.Error("nearby", $"connect {Mac.Format(address)} failed", e);
        }
        bool changed;
        lock (_lock)
        {
            changed = pair.Link == link && pair.Offer is not null;
            if (changed)
            {
                pair.Link = null;
                pair.ConnectCancellation = null;
                // The handshake can finish just as the wait expires.
                if (IsReady(address)) result = OfferState.Connected;
                pair.Offer = pair.Offer! with { State = result };
                Publish();
            }
            Log.Info("nearby", $"connect {Mac.Format(address)}: result {result}{(changed ? "" : " (offer already changed, not applied)")}");
        }
        if (changed)
        {
            OffersChanged?.Invoke();
        }
    }

    private static TimeSpan Remaining(long deadline) => TimeSpan.FromMilliseconds(Math.Max(0, deadline - Environment.TickCount64));

    private bool IsReady(ulong address) =>
        _connections.Session is { State.Status: SessionStatus.Ready } session && session.Address == address;

    // An open control pipe is not ready to use. Wait for the handshake, including any attach retry.
    private async Task<bool> WaitForReadyAsync(ulong address, long deadline, CancellationToken ct = default)
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnReady(AapSession session)
        {
            if (session.Address == address)
            {
                ready.TrySetResult();
            }
        }
        _connections.Ready += OnReady;
        try
        {
            if (!IsReady(address))
            {
                await ready.Task.WaitAsync(Remaining(deadline), ct).ConfigureAwait(false);
            }
            return IsReady(address);
        }
        catch (TimeoutException)
        {
            return false;
        }
        finally
        {
            _connections.Ready -= OnReady;
        }
    }

    /// <summary>Stops waiting for the specified pair, or all pending connects when omitted; their offers go back to <see cref="OfferState.Offer"/>.</summary>
    public void CancelConnect(ulong? address = null)
    {
        bool changed = false;
        lock (_lock)
        {
            foreach (Pair pair in _pairs.Values)
            {
                if ((address is null || address == pair.Address) && pair.Link is not null && pair.Offer is { } offer)
                {
                    pair.CancelConnect();
                    pair.Offer = offer with { State = OfferState.Offer };
                    changed = true;
                    Log.Info("nearby", $"connect {Mac.Format(pair.Address)} cancelled: offer {offer.State} -> Offer");
                }
            }
            if (changed)
            {
                Publish();
            }
        }
        if (changed)
        {
            OffersChanged?.Invoke();
        }
    }

    /// <summary>"Not now" (or the UI closing a Connected offer): hides the offer until the lid closes and opens again.</summary>
    public void Dismiss(ulong address)
    {
        bool changed;
        lock (_lock)
        {
            changed = _pairs.TryGetValue(address, out Pair? pair) && pair.Offer is not null;
            if (changed)
            {
                Log.Info("nearby", $"offer {Mac.Format(address)} dismissed (was {pair!.Offer!.State})");
                pair.CancelConnect();
                pair.Offer = null;
                Publish();
            }
        }
        if (changed)
        {
            OffersChanged?.Invoke();
        }
    }

    public void Dispose()
    {
        Log.Info("nearby", "dispose");
        _connections.LinkChanged -= OnLinkChanged;
        _connections.Ready -= OnSessionReady;
        _connections.DisconnectRequested -= OnDisconnectRequested;
        _connections.DevicesChanged -= Refresh;
        if (_radioNotify != 0)
        {
            Native.CM_Unregister_Notification(_radioNotify);
        }
        lock (_scanLock)
        {
            _disposed = true;
#if PAIRSIDE_LIVE
            StopWindowsWatcher();
            Volatile.Write(ref _nativeWatcherStarted, false);
#endif
            NearbyNative.wpn_ble_stop();
        }
        lock (_lock)
        {
            _expiry.Dispose();
            foreach (Pair pair in _pairs.Values)
            {
                pair.CancelConnect();
                pair.Dispose();
            }
            _pairs.Clear();
            _resolved.Clear();
        }
        if (_self.IsAllocated)
        {
            _self.Free();
        }
    }

    // Helper DLL: serialized calls on WinRT thread-pool threads.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe void OnAdvert(nint context, ulong address, byte addressType, short rssi, byte* data, uint length)
    {
        // Windows reports a device it stopped hearing (~60 s after its last advert) with RSSI -127 and that advert's old
        // payload: not an advert.
        try
        {
            if (rssi != LostRssi && GCHandle.FromIntPtr(context).Target is NearbyService self)
            {
                self.HandleAdvert(address, addressType, rssi, new ReadOnlySpan<byte>(data, (int)length));
            }
        }
        catch (Exception e)
        {
            // An exception escaping an unmanaged callback ends the process unlogged.
            Log.Error("nearby", "advert handler failed", e);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe uint OnRadioNotify(nint notify, nint context, int action, byte* data, uint size)
    {
        if (action == Native.CmNotifyActionInterfaceArrival && GCHandle.FromIntPtr(context).Target is NearbyService self)
        {
            ThreadPool.QueueUserWorkItem(static s => s.RestartScan(), self, preferLocal: false);
        }
        return 0;
    }

    // The helper's watcher stops silently when it aborts (e.g. radio off); stop + start revives it.
    // Arrival and wake take precedence over delayed retries from the previous radio.
    private unsafe void RestartScan(bool finderChange = false, bool retry = false)
    {
        lock (_scanLock)
        {
            if (_disposed)
            {
                return;
            }
#if PAIRSIDE_LIVE
            bool finderRequested = Volatile.Read(ref _finderRequested) != 0;
            if (finderChange && WindowsScanRunning() && _windowsFinderActive == (finderRequested && !_scanRecovery.PassiveOnly))
            {
                return;
            }
            _scanRecovery.Begin(Environment.TickCount64, retry, resetAdapter: !finderChange && !retry);
            bool finderActive = finderRequested && !_scanRecovery.PassiveOnly;
#endif
            NearbyNative.wpn_ble_stop();
#if PAIRSIDE_LIVE
            StopWindowsWatcher();
            Volatile.Write(ref _nativeWatcherStarted, false);
            // After startup races have had a chance to settle, avoid repeatedly
            // activating two scanners against an unplugged or disabled adapter.
            if (_scanRecovery.CheckAdapter && Native.GetInterfaces(Native.RadioInterface).Count == 0)
            {
                ScheduleScanRetry(NearbyScanRecovery.Failure.NoAdapter, "waiting for Bluetooth");
                return;
            }
            if (TryStartWindowsWatcher(finderActive) || (finderActive && TryStartWindowsWatcher(false)))
            {
                return;
            }
#endif
            int hr = NearbyNative.wpn_ble_start(&OnAdvert, GCHandle.ToIntPtr(_self));
#if PAIRSIDE_LIVE
            Volatile.Write(ref _nativeWatcherStarted, hr >= 0);
            if (hr < 0)
            {
                ScheduleScanRetry(NearbyScanRecovery.Failure.Start, $"start failed (0x{hr:X8})");
                return;
            }
#endif
            Log.Info("nearby", $"BLE watcher restarted, hr=0x{hr:X8}");
        }
    }

    internal void OnSystemResume()
    {
        if (!AppIdentity.IsPairside) return;
        _connections.OnSystemResume();
        _ = Task.Run(() =>
        {
            Log.Info("nearby", "resuming discovery after Windows wake");
            RestartScan();
        });
    }

    private void OnDisconnectRequested(ulong address)
    {
        lock (_lock)
        {
            if (!_pairs.TryGetValue(address, out Pair? pair)) return;
            pair.Reconnect.Hold(pair.Present && !pair.LidOpen);
            ++pair.OfferCycle;
        }
    }

    private void HandleAdvert(ulong address, byte addressType, short rssi, ReadOnlySpan<byte> data)
    {
        while (Proximity.TryReadField(ref data, out ReadOnlySpan<byte> field))
        {
            if (Proximity.IsCaseBroadcast(field))
            {
                HandleCaseBroadcast(rssi, field);
            }
            else if (Proximity.IsValid(address, addressType, field))
            {
                HandlePairedAdvert(address, rssi, field);
            }
        }
    }

    private void HandlePairedAdvert(ulong address, short rssi, ReadOnlySpan<byte> data)
    {
        bool changed;
        bool nearbyChanged;
        bool caseChanged;
        ulong caseOpened = 0;
        lock (_lock)
        {
            if (!_resolved.TryGetValue(address, out Pair? pair))
            {
                pair = Resolve(address);
                if (_resolved.Count >= MaxResolvedAddresses)
                {
                    _resolved.Clear();
                }
                _resolved.Add(address, pair);
            }
            if (pair is null)
            {
                CountAndLog(ref _misses, ref _missWindowStart, "matched no paired AirPods");
                return;
            }
            // The resolved address never expires and bytes 5-8 are clear: an advert counts only when its encrypted
            // levels confirm the clear ones, so a captured advert with flipped bits does nothing.
            AirPodsModel model = pair.Offer?.Model ?? Models.FromProximityId(Proximity.ModelId(data)) ?? Models.FromModelNumber(pair.ModelNumber) ?? Models.Unknown;
            if (Proximity.ReadBatteries(data, pair.EncCipher, model.SingleBattery, pair.Offer?.Batteries ?? default,
                out PodBatteries observed) is not { } batteries)
            {
                CountAndLog(ref _drops, ref _dropWindowStart, "dropped (encrypted levels do not confirm the clear ones)");
                return;
            }
            var previousModel = pair.ObservedModel;
            pair.ObservedModel = Models.FromProximityId(Proximity.ModelId(data)) ?? previousModel;
            Battery caseSample = observed.Case;
            if (Proximity.HasDockedEarbudSignal(data, observed))
            {
                pair.InCaseSignal = CaseSignal.Observe(pair.InCaseSignal, rssi, direct: false);
            }
            else if (!Proximity.IsBudInCase(data))
            {
                pair.InCaseSignal = null;
            }
            bool wasNearby = pair.Nearby;
            bool wasPresent = pair.Present;
            bool wasOpen = pair.LidOpen;
            bool wasBudInCase = pair.BudInCase;
            changed = Update(pair, data, model, batteries);
            caseChanged = caseSample.Percent is not null && StoreCaseReading(pair, caseSample, direct: false);
            nearbyChanged = pair.ObservedModel != previousModel || pair.Nearby != wasNearby ||
                (!model.SingleBattery && (!wasPresent || wasOpen != pair.LidOpen))
                || (pair.Nearby && pair.ObservedBatteries != observed);
            pair.ObservedBatteries = observed;
            if (!pair.Reconnect.Held && ((!wasOpen && pair.LidOpen) || (wasBudInCase && !pair.BudInCase)) && Models.FromModelNumber(pair.ModelNumber)?.SingleBattery != true)
            {
                caseOpened = pair.Address;
            }
            if (changed)
            {
                Publish();
            }
        }
        Raise(changed, nearbyChanged);
        if (caseChanged)
        {
            CaseBatteryChanged?.Invoke();
        }
        if (caseOpened != 0)
        {
            CaseOpened?.Invoke(caseOpened);
        }
    }

    // Under _lock.
    private static void CountAndLog(ref int count, ref long windowStart, string what)
    {
        long now = Environment.TickCount64;
        if (count++ == 0)
        {
            windowStart = now;
        }
        if (now - windowStart >= MissLogIntervalMs)
        {
            Log.Info("nearby", $"{count} proximity adverts {what} in the last {now - windowStart} ms");
            count = 0;
        }
    }

    private Pair? Resolve(ulong address)
    {
        foreach (Pair pair in _pairs.Values)
        {
            if (Proximity.Resolves(pair.IrkCipher, address))
            {
                return pair;
            }
        }
        return null;
    }

    private void HandleCaseBroadcast(short rssi, ReadOnlySpan<byte> data)
    {
        bool changed;
        lock (_lock)
        {
            if (!_caseFrameSeen)
            {
                _caseFrameSeen = true;
                Log.Info("nearby", "Windows delivered a charging-case battery record");
            }
            Pair? match = null;
            PodBatteries batteries = default;
            AirPodsModel? pro3 = Models.FromProximityId(0x2027);
            int candidates = 0;
            bool anyKnownHeader = false;
            foreach (Pair pair in _pairs.Values)
            {
                if ((pair.ObservedModel ?? Models.FromModelNumber(pair.ModelNumber)) != pro3)
                {
                    continue;
                }
                candidates++;
                bool valid = Proximity.TryReadCaseBroadcast(data, pair.EncCipher, out PodBatteries reading, out bool knownHeader);
                anyKnownHeader |= knownHeader;
                if (!valid)
                {
                    continue;
                }
                if (match is not null)
                {
                    return;
                }
                match = pair;
                batteries = reading;
            }
            if (match is null)
            {
                if (!_caseFrameRejected)
                {
                    _caseFrameRejected = true;
                    Log.Info("nearby", $"case record had no valid paired reading: paired Pro 3 candidates={candidates}, expected format decoded={anyKnownHeader}");
                }
                return;
            }
            if (!match.DirectCaseSeen && (batteries.Case.Percent ?? batteries.Left.Percent ?? batteries.Right.Percent) is not null)
            {
                match.DirectCaseSeen = true;
                Log.Info("nearby", "received battery telemetry from a paired charging case");
            }
            match.CaseSignal = CaseSignal.Observe(match.CaseSignal, rssi, direct: true);
            // An identical packet still locates the case, but cannot refresh charge levels.
            match.CaseFrames ??= new CaseFrameHistory();
            if (!match.CaseFrames.Accept(data)) return;
            changed = batteries.Case.Percent is not null && StoreCaseReading(match, batteries.Case, direct: true);
            changed |= StoreCaseBudReading(match, batteries);
        }
        if (changed)
        {
            CaseBatteryChanged?.Invoke();
        }
    }

    // A valid report with empty slots removes the old readings immediately.
    private static bool StoreCaseBudReading(Pair pair, PodBatteries batteries)
    {
        var previous = pair.CaseBudBroadcast;
        if (batteries.Left.Percent is null && batteries.Right.Percent is null)
        {
            pair.CaseBudBroadcast = null;
            return previous is not null;
        }
        pair.CaseBudBroadcast = new(batteries.Left, batteries.Right, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        long now = Environment.TickCount64;
        if (previous is { } last && last.Left == batteries.Left && last.Right == batteries.Right && now - pair.LastCaseBudsPublished < 10_000)
            return false;
        pair.LastCaseBudsPublished = now;
        return true;
    }

    // Under _lock. A missing battery never refreshes the timestamp of the previous value.
    private static bool StoreCaseReading(Pair pair, Battery battery, bool direct)
    {
        long now = Environment.TickCount64;
        if (!direct && pair.CaseBroadcast is { Direct: true } && now - pair.LastCaseReceived < GoneMs)
        {
            return false;
        }
        bool changed = pair.CaseBroadcast is not { } previous || previous.Battery != battery || previous.Direct != direct;
        if (pair.CaseBroadcast is null && !direct)
        {
            Log.Info("nearby", "received a case battery reading relayed by paired earbuds");
        }
        pair.CaseBroadcast = new(battery, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), direct);
        pair.LastCaseReceived = now;
        if (!changed && now - pair.LastCasePublished < 10_000)
        {
            return false;
        }
        pair.LastCasePublished = now;
        return true;
    }

    // Under _lock. model and batteries come from HandleAdvert's check of the advert.
    private bool Update(Pair pair, ReadOnlySpan<byte> data, AirPodsModel model, PodBatteries batteries)
    {
        pair.LastSeen = Environment.TickCount64;
        bool arrived = !pair.Present;
        if (arrived)
        {
            Log.Info("nearby", $"{Mac.Format(pair.Address)} arrived (adverts seen), linkUp={pair.LinkUp}");
            pair.Present = true;
            // Every other present pair expires earlier, so an armed timer is already due first.
            if (!_expiryArmed)
            {
                _expiryArmed = true;
                _expiry.Change(GoneMs, Timeout.Infinite);
            }
        }
        bool wasOpen = pair.LidOpen;
        pair.LidOpen = Proximity.IsLidOpen(data);
        if (!model.SingleBattery) pair.Reconnect.ObserveLid(pair.LidOpen);
        bool budInCase = Proximity.IsBudInCase(data);
        if (arrived || wasOpen != pair.LidOpen || budInCase != pair.BudInCase)
        {
            Log.Info("nearby", $"{Mac.Format(pair.Address)} lid {(pair.LidOpen ? "open" : "closed")}, bud in case={budInCase}, linkUp={pair.LinkUp}");
        }
        pair.BudInCase = budInCase;
        pair.InClosedCase = !pair.LidOpen && Proximity.AreBothInCase(data);
        if (pair.Offer is { } offer)
        {
            if (!offer.Model.SingleBattery && !pair.LidOpen && offer.State is OfferState.Offer or OfferState.Failed)
            {
                Log.Info("nearby", $"offer {Mac.Format(pair.Address)} removed: lid closed (was {offer.State})");
                pair.Offer = null;
                return true;
            }
            if (pair.LinkUp || batteries == offer.Batteries)
            {
                return false;
            }
            pair.Offer = offer with { Batteries = batteries };
            return true;
        }
        if (pair.LinkUp)
        {
            return false;
        }
        // AirPods Max have no lid or case signal: offered on arrival (after 45 s unseen). Others: lid opening with a bud in the case.
        if (model.SingleBattery ? !arrived : (!pair.LidOpen || wasOpen || !budInCase))
        {
            return false;
        }
        pair.Offer = new NearbyOffer(pair.Address, pair.Name, model, batteries, OfferState.Offer);
        long cycle = ++pair.OfferCycle;
        if (_hardwareControlsAvailable && AppIdentity.IsPairside && !pair.Reconnect.Held &&
            _connections.Settings.Ui.AutoConnectDevices.Contains(Mac.Format(pair.Address)))
            _ = Task.Run(() => ConnectAsync(pair.Address, cycle));
        Log.Info("nearby", $"offer {Mac.Format(pair.Address)} created ({model.Name})");
        return true;
    }

    private void OnExpiry()
    {
        bool changed = false;
        bool nearbyChanged = false;
        lock (_lock)
        {
            long now = Environment.TickCount64;
            long next = long.MaxValue;
            foreach (Pair pair in _pairs.Values)
            {
                if (!pair.Present)
                {
                    continue;
                }
                long due = pair.LastSeen + GoneMs;
                if (due > now)
                {
                    next = Math.Min(next, due);
                    continue;
                }
                // Expiry also clears the observed lid for a connected pair.
                nearbyChanged = true;
                pair.Present = false;
                if ((pair.ObservedModel ?? Models.FromModelNumber(pair.ModelNumber))?.SingleBattery == true)
                    pair.Reconnect.EndHeadphoneVisit();
                pair.LidOpen = false;
                Log.Info("nearby", $"{Mac.Format(pair.Address)} gone (no adverts for 45 s), offer={pair.Offer?.State.ToString() ?? "none"}");
                if (pair.Offer is { State: OfferState.Offer or OfferState.Failed })
                {
                    pair.Offer = null;
                    changed = true;
                }
            }
            _expiryArmed = next != long.MaxValue;
            if (_expiryArmed)
            {
                _expiry.Change(next - now, Timeout.Infinite);
            }
            if (changed)
            {
                Publish();
            }
        }
        Raise(changed, nearbyChanged);
    }

    // CM notification thread.
    private void OnLinkChanged(ulong address, bool up)
    {
        bool changed = false;
        bool nearbyChanged = false;
        lock (_lock)
        {
            if (_pairs.TryGetValue(address, out Pair? pair))
            {
                bool wasNearby = pair.Nearby;
                changed = SetLinkUp(pair, up);
                nearbyChanged = pair.Nearby != wasNearby;
            }
            if (changed)
            {
                Publish();
            }
        }
        Raise(changed, nearbyChanged);
        // No radio-state event exists in Core; a link coming up also means the radio is on.
        if (up)
        {
            ThreadPool.QueueUserWorkItem(static s => s.RestartScan(finderChange: true), this, preferLocal: false);
        }
    }

    // Under _lock. Windows can bring the link up while the user is looking at an idle offer.
    private bool SetLinkUp(Pair pair, bool up)
    {
        bool changed = pair.LinkUp != up;
        if (changed)
        {
            Log.Info("nearby", $"{Mac.Format(pair.Address)} link {(up ? "up" : "down")}, connect waiting={pair.Link is not null}, offer={pair.Offer?.State.ToString() ?? "none"}");
        }
        pair.LinkUp = up;
        if (!up)
        {
            if (changed && pair.Offer is { State: OfferState.AutoConnecting or OfferState.Connected } interrupted)
            {
                RestoreIdleOffer(pair, interrupted);
                return true;
            }
            return false;
        }
        pair.Link?.TrySetResult();
        if (changed && pair.Offer is { State: OfferState.Offer or OfferState.Failed } offer)
        {
            pair.Offer = offer with { State = OfferState.AutoConnecting };
            int attempt = ++pair.AutoConnectAttempt;
            long deadline = Environment.TickCount64 + (long)ConnectTimeout.TotalMilliseconds;
            _ = Task.Run(() => ObserveWindowsConnectAsync(pair, attempt, deadline));
            return true;
        }
        return false;
    }

    private async Task ObserveWindowsConnectAsync(Pair pair, int attempt, long deadline)
    {
        // Wait for the attach already triggered by the Windows link. This path never pages the AirPods.
        await WaitForReadyAsync(pair.Address, deadline).ConfigureAwait(false);
        lock (_lock)
        {
            if (!_pairs.TryGetValue(pair.Address, out Pair? current) || current != pair ||
                pair.AutoConnectAttempt != attempt || !pair.LinkUp ||
                pair.Offer is not { State: OfferState.AutoConnecting } offer)
            {
                return;
            }
            if (IsReady(pair.Address))
            {
                pair.Offer = offer with { State = OfferState.Connected };
            }
            else
            {
                RestoreIdleOffer(pair, offer);
            }
            Log.Info("nearby", $"offer {Mac.Format(pair.Address)} after Windows reconnect: {pair.Offer?.State.ToString() ?? "none"}");
            Publish();
        }
        OffersChanged?.Invoke();
    }

    // Windows can switch playback to this pair after the popup's initial wait has expired.
    // Reconcile the idle offer when that connection actually becomes ready.
    private void OnSessionReady(AapSession session) => ThreadPool.QueueUserWorkItem(_ =>
    {
        lock (_lock)
        {
            if (_disposed || _connections.Session != session || !IsReady(session.Address) ||
                !_pairs.TryGetValue(session.Address, out Pair? pair) || pair.Reconnect.Held ||
                pair.Offer is not { State: OfferState.Offer or OfferState.Failed } offer)
                return;
            pair.Offer = offer with { State = OfferState.Connected };
            Log.Info("nearby", $"offer {Mac.Format(session.Address)} confirmed by ready session");
            Publish();
        }
        OffersChanged?.Invoke();
    });

    // Under _lock. A fresh manual offer makes sense only while the device is still nearby and available.
    private static void RestoreIdleOffer(Pair pair, NearbyOffer offer) =>
        pair.Offer = pair.Present && (offer.Model.SingleBattery || pair.LidOpen)
            ? offer with { State = OfferState.Offer }
            : null;

    // Pairs = paired AirPods with proximity keys. Serialized so an older device list never overwrites a newer one.
    private void Refresh()
    {
        bool changed = false;
        bool nearbyChanged = false;
        lock (_refreshLock)
        {
            List<KnownDevice> devices = _connections.GetDevices();
            lock (_lock)
            {
                int generation = ++_generation;
                bool keysChanged = false;
                foreach (KnownDevice device in devices)
                {
                    if (_connections.Settings.GetKeys(device.Address) is not { } keys)
                    {
                        continue;
                    }
                    if (!_pairs.TryGetValue(device.Address, out Pair? pair))
                    {
                        Log.Info("nearby", $"pair {Mac.Format(device.Address)} added (has keys), linkUp={device.LinkUp}");
                        pair = new Pair(device.Address);
                        _pairs.Add(device.Address, pair);
                    }
                    if (pair.SetKeys(keys))
                    {
                        keysChanged = true;
                    }
                    pair.Generation = generation;
                    pair.ModelNumber = device.ModelNumber;
                    if (pair.Name != device.Name)
                    {
                        pair.Name = device.Name;
                        if (pair.Offer is { } offer)
                        {
                            pair.Offer = offer with { Name = device.Name };
                            changed = true;
                        }
                    }
                    bool wasNearby = pair.Nearby;
                    changed |= SetLinkUp(pair, device.LinkUp);
                    nearbyChanged |= pair.Nearby != wasNearby;
                }
                foreach (Pair pair in _pairs.Values)
                {
                    if (pair.Generation != generation)
                    {
                        Log.Info("nearby", $"pair {Mac.Format(pair.Address)} removed (unpaired or keys gone)");
                        _pairs.Remove(pair.Address);
                        pair.CancelConnect();
                        pair.Dispose();
                        changed |= pair.Offer is not null;
                        nearbyChanged |= pair.Present;
                        keysChanged = true;
                    }
                }
                if (keysChanged)
                {
                    _resolved.Clear();
                }
                if (changed)
                {
                    Publish();
                }
            }
        }
        Raise(changed, nearbyChanged);
    }

    // Outside _lock.
    private void Raise(bool offersChanged, bool nearbyChanged)
    {
        if (offersChanged)
        {
            OffersChanged?.Invoke();
        }
        if (nearbyChanged)
        {
            NearbyChanged?.Invoke();
        }
    }

    // Under _lock.
    private void Publish()
    {
        int count = 0;
        foreach (Pair pair in _pairs.Values)
        {
            if (pair.Offer is not null)
            {
                count++;
            }
        }
        var offers = new NearbyOffer[count];
        int i = 0;
        foreach (Pair pair in _pairs.Values)
        {
            if (pair.Offer is { } offer)
            {
                offers[i++] = offer;
            }
        }
        Volatile.Write(ref _offers, offers);
    }

    // All members are used under _lock.
    private sealed class Pair(ulong address) : IDisposable
    {
        private ProximityKeys? _keys;

        public ulong Address { get; } = address;
        public Aes IrkCipher { get; private set; } = null!;
        public Aes EncCipher { get; private set; } = null!;
        public string Name { get; set; } = "";
        public string? ModelNumber { get; set; }
        public AirPodsModel? ObservedModel { get; set; }
        public bool LinkUp { get; set; }
        public bool Present { get; set; }
        public NearbyReconnect Reconnect { get; } = new();
        public bool LidOpen { get; set; }
        /// <summary>Last advert's bud-in-case flag; only used to log changes.</summary>
        public bool BudInCase { get; set; }
        /// <summary>Last advert: lid closed with both buds in the case (the case sends a short burst, then goes silent).</summary>
        public bool InClosedCase { get; set; }
        public PodBatteries ObservedBatteries { get; set; }
        public long LastSeen { get; set; }
        public int Generation { get; set; }
        public long OfferCycle { get; set; }
        public int AutoConnectAttempt { get; set; }
        public NearbyOffer? Offer { get; set; }
        public CaseBroadcast? CaseBroadcast { get; set; }
        public CaseBudBroadcast? CaseBudBroadcast { get; set; }
        public CaseSignal? CaseSignal { get; set; }
        public CaseSignal? InCaseSignal { get; set; }
        public bool DirectCaseSeen { get; set; }
        public CaseFrameHistory? CaseFrames { get; set; }
        public long LastCaseReceived { get; set; }
        public long LastCasePublished { get; set; }
        public long LastCaseBudsPublished { get; set; }
        public bool Nearby => Present && !LinkUp && !InClosedCase;
        /// <summary>Completed when the link comes up during a connect; cancelled to abandon the connect.</summary>
        public TaskCompletionSource? Link { get; set; }
        public CancellationTokenSource? ConnectCancellation { get; set; }

        /// <summary>False when <paramref name="keys"/> is the instance already in use (SettingsStore replaces it on change).</summary>
        public bool SetKeys(ProximityKeys keys)
        {
            if (ReferenceEquals(_keys, keys))
            {
                return false;
            }
            Dispose();
            _keys = keys;
            CaseBroadcast = null;
            CaseBudBroadcast = null;
            CaseSignal = null;
            InCaseSignal = null;
            DirectCaseSeen = false;
            CaseFrames = null;
            ObservedModel = null;
            ObservedBatteries = default;
            IrkCipher = Proximity.CreateIrkCipher(keys.Irk);
            EncCipher = Proximity.CreateCipher(keys.EncKey);
            return true;
        }

        public void CancelConnect()
        {
            Link?.TrySetCanceled();
            Link = null;
            ConnectCancellation?.Cancel();
            ConnectCancellation = null;
        }

        public void Dispose()
        {
            IrkCipher?.Dispose();
            EncCipher?.Dispose();
        }
    }
}
