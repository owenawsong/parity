using WPods.Core;
using System.Runtime.InteropServices;
#if PAIRSIDE_LIVE
using System.Runtime.InteropServices.Marshalling;
#endif

namespace WPods.Audio;

// Windows reports several changes while switching endpoints. Read once they settle,
// and drop results queued for a previous route or a closed window.
internal sealed partial class OutputRouteWatch : IDisposable
{
    private readonly Lock _gate = new();
    private readonly System.Threading.Timer _timer;
    private readonly SynchronizationContext _ui;
    private readonly Action<AudioEndpoints.PlaybackOutput?> _publish;
    private int _revision;
    private bool _disposed;
#if PAIRSIDE_LIVE
    private readonly Lock _volumeGate = new();
    private AudioEndpoints.IAudioEndpointVolume? _volume;
    private nint _volumeCallback;
    private string? _volumeId;
    private int _volumeSilence;
    private int _volumeRefreshQueued;
    private bool _reopenVolume;
    private int _routeRetries;
    private static int _nextToken;
    private static readonly Guid VolumeContext = Guid.NewGuid();
    private readonly System.Threading.Timer? _volumeTimer;
    private readonly Func<bool>? _stillConnected;
    private AudioEndpoints.PlaybackOutput? _target;
    private bool _scheduled;
    private int? _pendingLevel;
    private bool? _pendingMute;
#endif
    internal ulong Address { get; }
    internal int ControlSession { get; }

    internal OutputRouteWatch(ulong address, SynchronizationContext ui, Action<AudioEndpoints.PlaybackOutput?> publish,
        int controlSession = 0, Func<bool>? stillConnected = null)
    {
        Address = address;
        _ui = ui;
        _publish = publish;
        _timer = new System.Threading.Timer(Read);
        ControlSession = controlSession;
#if PAIRSIDE_LIVE
        if (controlSession != 0 && stillConnected != null)
        {
            _stillConnected = stillConnected;
            _volumeTimer = new System.Threading.Timer(UpdateVolume);
        }
#endif
        DefaultOutputWatcher.PlaybackRouteChanged += RouteChanged;
        // The flyout sizes itself to its controls. Avoid a delayed extra row
        // when opening it on a route Windows already knows.
        if (controlSession != 0) _timer.Change(0, Timeout.Infinite);
        else Refresh();
    }

    private void RouteChanged()
    {
        lock (_gate)
        {
#if PAIRSIDE_LIVE
            // Revoke the old token before waiting for Windows to settle. Even
            // an A → B → A change must invalidate a drag that began on A.
            _target = null;
            _reopenVolume = true;
            _routeRetries = 0;
            _pendingLevel = null;
            _pendingMute = null;
#endif
            Refresh();
        }
    }

    internal void Refresh()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _revision++;
            _timer.Change(325, Timeout.Infinite);
        }
    }

    private void Read(object? unused)
    {
#if PAIRSIDE_LIVE
        lock (_volumeGate) ReadRoute();
#else
        ReadRoute();
#endif
    }

    private void ReadRoute()
    {
        int revision;
#if PAIRSIDE_LIVE
        bool reopen;
#endif
        lock (_gate)
        {
            if (_disposed) return;
            revision = _revision;
#if PAIRSIDE_LIVE
            reopen = _reopenVolume;
            _reopenVolume = false;
#endif
        }
        AudioEndpoints.PlaybackOutput? output = null;
        try
        {
            output = AudioEndpoints.ReadPlaybackOutput(Address);
        }
        catch (Exception e) when (e is COMException or InvalidCastException or InvalidComObjectException)
        {
            // The Windows audio service can restart while an endpoint is being read.
        }
#if PAIRSIDE_LIVE
        // Windows can reuse a Bluetooth endpoint ID across disconnects while
        // replacing the underlying volume object. Read the replacement's level
        // and resubscribe once per settled route, never replay the old level.
        if (reopen) ReleaseVolume();
        bool available = RefreshVolume(output?.Id, out int percent, out bool muted);
        lock (_gate)
        {
            if (_disposed || revision != _revision) return;
            // After wake Windows can announce the correct endpoint before it
            // accepts volume subscriptions. There may be no second notification.
            // Re-read only, never replay a slider change from a previous route.
            // Device container IDs can also arrive one enumeration later than
            // the endpoint itself. Keep writes disabled until ownership is known.
            if (output == null || (ControlSession != 0 && output.OnPair is null) ||
                (output.OnPair == true && !available))
            {
                int delay = _routeRetries switch { 0 => 200, 1 => 600, 2 => 1500, _ => 0 };
                if (delay != 0)
                {
                    _routeRetries++;
                    _timer.Change(delay, Timeout.Infinite);
                }
            }
            else _routeRetries = 0;
            if (output != null) output = output with { Silence = (AudioEndpoints.PlaybackSilence)Volatile.Read(ref _volumeSilence) };
            if (available && output is { OnPair: true } && _volumeTimer != null)
            {
                if (_target?.Id != output.Id)
                {
                    _pendingLevel = null;
                    _pendingMute = null;
                }
                int token = _target?.Id == output.Id ? _target.VolumeToken : Interlocked.Increment(ref _nextToken);
                _target = output = output with { VolumeToken = token, Volume = percent, Muted = muted };
            }
            else
            {
                _target = null;
                _pendingLevel = null;
                _pendingMute = null;
            }
        }
#endif
        _ui.Post(_ =>
        {
            lock (_gate)
            {
                if (_disposed || revision != _revision) return;
            }
            _publish(output);
        }, null);
    }

#if PAIRSIDE_LIVE
    private unsafe bool RefreshVolume(string? deviceId, out int percent, out bool isMuted)
    {
        percent = 0;
        isMuted = false;
        if (!string.Equals(deviceId, _volumeId, StringComparison.OrdinalIgnoreCase))
        {
            ReleaseVolume();
            if (deviceId == null) return false;
            try
            {
                _volume = AudioEndpoints.OpenOutputVolume(deviceId);
                if (_volume == null) return false;
                _volumeCallback = (nint)ComInterfaceMarshaller<IVolumeCallback>.ConvertToUnmanaged(new VolumeCallback(this));
                if (_volume.RegisterControlChangeNotify(_volumeCallback) < 0)
                {
                    ReleaseVolume();
                    return false;
                }
                _volumeId = deviceId;
            }
            catch (Exception e) when (e is COMException or InvalidCastException or InvalidComObjectException) { ReleaseVolume(); }
        }
        if (_volume is not { } volume) return false;
        try
        {
            if (volume.GetMute(out int muted) < 0 || volume.GetMasterVolumeLevelScalar(out float level) < 0 ||
                !float.IsFinite(level) || level is < 0 or > 1)
            {
                ReleaseVolume();
                return false;
            }
            percent = (int)MathF.Round(level * 100);
            isMuted = muted != 0;
            Volatile.Write(ref _volumeSilence, (int)AudioEndpoints.OutputSilence(muted != 0, level));
            return true;
        }
        catch (Exception e) when (e is COMException or InvalidCastException or InvalidComObjectException) { ReleaseVolume(); return false; }
    }

    private void OnVolumeChanged(bool muted, float level)
    {
        if ((_volumeTimer == null && Volatile.Read(ref _volumeSilence) == (int)AudioEndpoints.OutputSilence(muted, level)) ||
            Interlocked.Exchange(ref _volumeRefreshQueued, 1) != 0) return;
        // The callback only queues work. Core Audio calls and locks stay on the worker.
        ThreadPool.UnsafeQueueUserWorkItem(static watch =>
        {
            Interlocked.Exchange(ref watch._volumeRefreshQueued, 0);
            lock (watch._gate)
            {
                if (watch._disposed) return;
                if (watch._target != null) watch.ScheduleVolume();
                else watch.Refresh();
            }
        }, this, preferLocal: false);
    }

    internal bool QueueVolume(int token, int? level, bool? muted)
    {
        lock (_gate)
        {
            if (_disposed || _target?.VolumeToken != token || level is < 0 or > 100 ||
                (level == null) == (muted == null)) return false;
            // Coalesce repeated slider positions without dropping an adjacent
            // mute press. Moving the slider never implies a change to mute.
            _pendingLevel = level ?? _pendingLevel;
            _pendingMute = muted ?? _pendingMute;
            ScheduleVolume();
            return true;
        }
    }

    private void ScheduleVolume()
    {
        if (_scheduled) return;
        _scheduled = true;
        _volumeTimer!.Change(20, Timeout.Infinite);
    }

    private void UpdateVolume(object? unused)
    {
        lock (_volumeGate)
        {
            AudioEndpoints.PlaybackOutput target;
            int? level;
            bool? mute;
            lock (_gate)
            {
                _scheduled = false;
                if (_disposed || _target == null) return;
                target = _target;
                level = _pendingLevel;
                mute = _pendingMute;
                _pendingLevel = null;
                _pendingMute = null;
            }
            bool Current()
            {
                lock (_gate) return !_disposed && _target == target && _stillConnected!();
            }
            if (!Current()) return;
            if (_volume is not { } endpoint || _volumeId != target.Id) { RouteChanged(); return; }
            try
            {
                if (level != null || mute != null)
                {
                    // Verify the current physical container (or owned Windows
                    // mix) again, even if a default-change callback is delayed.
                    // Always write to the original endpoint, never a new default.
                    if (AudioEndpoints.ReadPlaybackOutput(Address) is not { OnPair: true } route || route.Id != target.Id)
                    {
                        RouteChanged();
                        return;
                    }
                    if ((mute == true && Current() && endpoint.SetMute(1, in VolumeContext) < 0) ||
                        (level is int percent && Current() && endpoint.SetMasterVolumeLevelScalar(percent / 100f, in VolumeContext) < 0) ||
                        (mute == false && Current() && endpoint.SetMute(0, in VolumeContext) < 0))
                    {
                        RouteChanged();
                        return;
                    }
                }
            }
            catch (Exception e) when (e is COMException or InvalidCastException or InvalidComObjectException)
            {
                RouteChanged();
                return;
            }
            if (!Current()) return;
            if (!RefreshVolume(target.Id, out int actual, out bool muted))
            {
                RouteChanged();
                return;
            }
            var updated = target with { Volume = actual, Muted = muted,
                Silence = (AudioEndpoints.PlaybackSilence)Volatile.Read(ref _volumeSilence) };
            if (level == null && mute == null && updated == target) return;
            lock (_gate)
            {
                if (_disposed || _target != target) return;
                _target = updated;
            }
            _ui.Post(_ =>
            {
                lock (_gate)
                {
                    if (_disposed || _target != updated || _pendingLevel != null || _pendingMute != null) return;
                }
                _publish(updated);
            }, null);
        }
    }

    private unsafe void ReleaseVolume()
    {
        if (_volumeCallback != 0)
        {
            try
            {
                if (_volumeId != null) _volume?.UnregisterControlChangeNotify(_volumeCallback);
            }
            catch (Exception e) when (e is COMException or InvalidCastException or InvalidComObjectException) { } // retired by the audio service
            ComInterfaceMarshaller<IVolumeCallback>.Free((void*)_volumeCallback);
            _volumeCallback = 0;
        }
        if (_volume != null && Marshal.IsComObject(_volume)) Marshal.ReleaseComObject(_volume);
        _volume = null;
        _volumeId = null;
        Volatile.Write(ref _volumeSilence, 0);
    }

    [GeneratedComInterface, Guid("657804FA-D6AD-4496-8A60-352752AF4F89")]
    internal partial interface IVolumeCallback
    {
        [PreserveSig] int OnNotify(nint data);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct VolumeNotification
    {
        public Guid Context;
        public int Muted;
        public float MasterVolume;
    }

    [GeneratedComClass]
    private sealed partial class VolumeCallback(OutputRouteWatch watch) : IVolumeCallback
    {
        public unsafe int OnNotify(nint data)
        {
            if (data != 0)
            {
                var notification = (VolumeNotification*)data;
                watch.OnVolumeChanged(notification->Muted != 0, notification->MasterVolume);
            }
            return 0;
        }
    }
#endif

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            DefaultOutputWatcher.PlaybackRouteChanged -= RouteChanged;
            _timer.Dispose();
#if PAIRSIDE_LIVE
            _volumeTimer?.Dispose();
#endif
        }
#if PAIRSIDE_LIVE
        ThreadPool.UnsafeQueueUserWorkItem(static watch =>
        {
            lock (watch._volumeGate) watch.ReleaseVolume();
        }, this, preferLocal: false);
#endif
    }
}
