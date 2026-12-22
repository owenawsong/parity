using System.Runtime.InteropServices;
using WPods.Core;
using Timer = System.Threading.Timer;

namespace WPods.Audio;

/// <summary>
/// Conversation awareness on the host, relative to the pair's verified multimedia endpoint volume at the start
/// of the conversation (the "start" volume). The AirPods report a 0x4B level (Apple captures: 1/2 = person started
/// speaking, lowest volume; intermediate values = intermediate volume; 8/9 = normal): level 1 or 2 starts an episode
/// and sets start x DuckPercent / 100 (the pair's "Lower media to" host setting); levels 3..7 step back up toward the
/// start volume (<see cref="Recovery"/>); 8/9 restore the start volume. The AirPods often stop at an intermediate level
/// and rarely send 8/9, so no new level for 2 s after a 3..7 step also restores; 1/2 cancel that wait. DuckPercent is
/// read on every change, so moving its slider during an episode re-sets the current level at once. Every change after
/// the first, and the restore, happen only while the volume is still the one WPods set; a volume the user changed ends
/// the episode and is kept. No episode starts while an app captures from the virtual mic, and one running when capture
/// starts is restored. Also restores when the feature is turned off, the session detaches and on
/// <see cref="Dispose"/>. Create before <see cref="ConnectionManager.Start"/>.
/// </summary>
public sealed class ConversationDucker : IDisposable
{
    private const int NoRequest = 0;
    private const int RestoreRequest = -1;
    private const int QuietRequest = -2; // no level for QuietMs after a 3..7 step
    private const int LowestLevel = 2;
    private const int LastStepLevel = 7;
    private const int QuietMs = 2000;
    private const float SameVolumeTolerance = 0.005f;

    private static readonly Guid VolumeContext = Guid.NewGuid();
    private sealed record Request(int Level, AapSession? Owner);
    private readonly ConnectionManager _connections;
    private readonly MicPipeline _mic;
    private volatile bool _disposed;
    private readonly SettingsStore _settings;
    private readonly Lock _lock = new();
    private readonly Timer _quiet;
    private AapSession? _session;
    private Action<DeviceChange>? _changed;
    private Request? _pending;
    private bool _reapply; // DuckPercent changed during an episode
    private volatile bool _capturing; // an app captures from the virtual mic
    private volatile int _percent; // DuckPercent of the last volume set
    // Under _lock (COM work runs on thread-pool threads, which are MTA).
    private AudioEndpoints.IAudioEndpointVolume? _volume;
    private string? _endpoint;
    private AapSession? _episode;
    private float _start;
    private int _level; // last level applied in this episode
    private float _set = float.NaN; // last volume WPods set in this episode
    private volatile bool _active;

    public ConversationDucker(ConnectionManager connections, MicPipeline mic)
    {
        _connections = connections;
        _mic = mic;
        _settings = connections.Settings;
        DefaultOutputWatcher.PlaybackRouteChanged += OnRouteChanged;
        _quiet = new Timer(static s => ((ConversationDucker)s!).OnQuiet(), this, Timeout.Infinite, Timeout.Infinite);
        connections.Attached += OnAttached;
        connections.Detached += OnDetached;
        _settings.HostSettingsChanged += OnHostSettingsChanged;
        mic.CaptureChanged += OnCaptureChanged;
        // An app may already capture before this subscribed.
        _capturing = mic.Capturing;
    }

    /// <summary>
    /// Share of the way from the ducked volume back to the start volume, indexed by level 0..7 (0 unused). Levels 1-2
    /// are the lowest; Apple's captures only say intermediate values are intermediate volumes, so the five values between
    /// the floor (2) and normal (8) get equal steps of 1/6: every reported step is the same small rise, so the return
    /// sounds gradual (paced by the AirPods' own level reports) and never jumps. Linear in the endpoint's scalar volume,
    /// which already follows Windows' audio taper (the volume slider position).
    /// </summary>
    private static ReadOnlySpan<float> Recovery => [0f, 0f, 0f, 1f / 6, 2f / 6, 3f / 6, 4f / 6, 5f / 6];

    /// <summary>Restores the volume synchronously (call on exit).</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DefaultOutputWatcher.PlaybackRouteChanged -= OnRouteChanged;
        _connections.Attached -= OnAttached;
        _connections.Detached -= OnDetached;
        _settings.HostSettingsChanged -= OnHostSettingsChanged;
        _mic.CaptureChanged -= OnCaptureChanged;
        if (_session is { } session) session.Changed -= _changed;
        // Waited on a thread-pool thread: the COM objects were created in the MTA.
        Task.Run(Run).Wait();
        // Last: the restore ends the episode through _quiet. A later OnQuiet only queues a Run that finds nothing active.
        _quiet.Dispose();
    }

    private void OnAttached(AapSession session)
    {
        Volatile.Write(ref _session, session);
        _changed = change => OnChanged(session, change);
        session.Changed += _changed;
    }

    private void OnDetached(AapSession session)
    {
        session.Changed -= _changed;
        _changed = null;
        Interlocked.CompareExchange(ref _session, null, session);
        Post(RestoreRequest);
    }

    private void OnRouteChanged()
    {
        if (_active) Queue();
    }

    private void OnChanged(AapSession session, DeviceChange change)
    {
        if (Volatile.Read(ref _session) != session)
        {
            return;
        }
        if ((change & DeviceChange.ConversationLevel) != 0)
        {
            byte? level = session.State.ConversationLevel;
            Log.Info("ducker", $"conversation level {level}");
            Post(level switch
            {
                >= 1 and <= LastStepLevel => level.Value,
                8 or 9 => RestoreRequest,
                _ => NoRequest,
            }, session);
        }
        if ((change & DeviceChange.Settings) != 0 && _active && session.State.ConversationAwareness == false)
        {
            Log.Info("ducker", "conversation awareness turned off");
            Post(RestoreRequest, session);
        }
    }

    // Raised on the UI thread. Kept apart from _pending so it never replaces a level; a pending level reads the new
    // DuckPercent anyway.
    private void OnHostSettingsChanged(ulong address, HostSettings settings)
    {
        if (_active && settings.DuckPercent != _percent && Volatile.Read(ref _session)?.Address == address)
        {
            Log.Info("ducker", $"lower to -> {settings.DuckPercent} %");
            Volatile.Write(ref _reapply, true);
            Queue();
        }
    }

    // Raised on the capture-state wait thread under the mic's locks: only records and posts.
    private void OnCaptureChanged(bool capturing)
    {
        _capturing = capturing;
        Log.Info("ducker", $"mic capture {(capturing ? "started" : "stopped")}");
        if (capturing)
        {
            Post(RestoreRequest);
        }
    }

    // Only when nothing is pending: a pending level means the conversation went on, a pending restore covers it.
    private void OnQuiet()
    {
        if (Interlocked.CompareExchange(ref _pending, new Request(QuietRequest, Volatile.Read(ref _session)), null) == null)
        {
            Queue();
        }
    }

    // Latest request wins; Changed may run on the caller's (UI) thread, so COM work is moved to the pool.
    private void Post(int request, AapSession? owner = null)
    {
        if (request == NoRequest)
        {
            return;
        }
        Volatile.Write(ref _pending, new Request(request, owner));
        Queue();
    }

    private void Queue() => ThreadPool.UnsafeQueueUserWorkItem(static d => d.Run(), this, preferLocal: false);

    private void Run()
    {
        lock (_lock)
        {
            var next = Interlocked.Exchange(ref _pending, null);
            var current = Volatile.Read(ref _session);
            bool reapply = Interlocked.Exchange(ref _reapply, false);
            // A new pair can report speech before the detach worker runs.
            // Its first level must not inherit the previous pair's start gain.
            if (_active && (_episode != current || current != _connections.Session)) Restore();
            if (_disposed || _capturing || current?.State.ConversationAwareness == false)
            {
                Restore();
                return;
            }
            if (next?.Owner != null && next.Owner != current) return;
            int request = next?.Level ?? NoRequest;
            if (request == RestoreRequest)
            {
                Restore();
            }
            else if (request > NoRequest)
            {
                if (current != null) Apply(current, request);
            }
            else
            {
                // A 1/2 applied after the timer fired cancels the quiet restore.
                if (request == QuietRequest && _active && _level > LowestLevel)
                {
                    Log.Info("ducker", $"no level for {QuietMs} ms after level {_level}");
                    Restore();
                }
                if (_active && current != null && OutputFor(current) != _endpoint) Restore();
                if (reapply) Reapply();
            }
        }
    }

    private void Restore()
    {
        if (!_active)
        {
            return;
        }
        if (IsStillOurs())
        {
            if (SetVolume(_start)) Log.Info("ducker", $"restore to {_start:0.00}");
        }
        else
        {
            Log.Info("ducker", "restore skipped: volume changed by the user while ducked");
        }
        EndEpisode();
    }

    // Level 1/2 starts an episode (saves the start volume, keeps the endpoint until the restore); 3..7 only step a
    // running episode and arm the quiet timer, 1/2 disarm it. Nothing starts while an app captures from the mic.
    private void Apply(AapSession session, int level)
    {
        if (session != _connections.Session || session != Volatile.Read(ref _session) || session.State.Status != SessionStatus.Ready)
        {
            Restore();
            return;
        }
        if (!_active)
        {
            if (level > LowestLevel)
            {
                return;
            }
            if (!TryOpenEndpoint(session))
            {
                Log.Warn("ducker", "duck skipped: default render endpoint not available");
                return;
            }
            if (!TryGetVolume(out float start))
            {
                Log.Warn("ducker", "duck skipped: volume not readable");
                EndEpisode();
                return;
            }
            _episode = session;
            _start = start;
            _active = true;
            Log.Info("ducker", $"episode start: volume {start:0.00}");
        }
        _level = level;
        _quiet.Change(level > LowestLevel ? QuietMs : Timeout.Infinite, Timeout.Infinite);
        SetLevelVolume(session, $"level {level}");
    }

    // DuckPercent moved during an episode: the current level again with the new percent. Never starts an episode and
    // leaves the quiet timer alone (no new level arrived).
    private void Reapply()
    {
        if (!_active || Volatile.Read(ref _session) is not { } session)
        {
            return;
        }
        SetLevelVolume(session, $"lower to changed, level {_level}");
    }

    // The ducked volume is start x DuckPercent / 100, read from the settings on every change.
    private void SetLevelVolume(AapSession session, string reason)
    {
        int percent = _settings.Get(session.Address).DuckPercent;
        float ducked = _start * percent / 100f;
        float volume = ducked + (_start - ducked) * Recovery[_level];
        _percent = percent;
        // Pin the handle and validate its identity again after opening it.
        // Never retarget an in-flight conversation to a new default output.
        if (OutputFor(session) != _endpoint || _disposed || _capturing ||
            session != _connections.Session || session != Volatile.Read(ref _session) ||
            session.State.Status != SessionStatus.Ready || session.State.ConversationAwareness == false)
        {
            Restore();
            return;
        }
        // A manual slider adjustment can happen even during the first lookup.
        var expected = float.IsNaN(_set) ? _start : _set;
        if (!TryGetVolume(out float current) || MathF.Abs(current - expected) > SameVolumeTolerance)
        {
            Log.Info("ducker", $"{reason}: volume changed during verification, kept; episode ended");
            EndEpisode();
            return;
        }
        if (!SetVolume(volume))
        {
            Restore();
            return;
        }
        Log.Info("ducker", $"{reason}: lower to {percent} % = {ducked:0.00}, volume {volume:0.00} (start {_start:0.00})");
    }

    // The endpoint stores volume in dB steps, so a scalar read back can differ slightly from the one set.
    private bool IsStillOurs() =>
        !float.IsNaN(_set) && TryGetVolume(out float current) && MathF.Abs(current - _set) <= SameVolumeTolerance;

    private static string? OutputFor(AapSession session)
    {
        try
        {
            return AudioEndpoints.ReadPlaybackOutput(session.Address) is { OnPair: true } route ? route.Id : null;
        }
        catch (Exception e) when (e is COMException or InvalidCastException) { return null; }
    }

    private bool TryOpenEndpoint(AapSession session)
    {
        var id = OutputFor(session);
        if (id == null) return false;
        try
        {
            _volume = AudioEndpoints.OpenOutputVolume(id);
            if (_volume == null) return false;
            _endpoint = id;
            return true;
        }
        catch (Exception e) when (e is COMException or InvalidCastException) { return false; }
    }

    private void EndEpisode()
    {
        _quiet.Change(Timeout.Infinite, Timeout.Infinite);
        if (_volume != null && Marshal.IsComObject(_volume)) Marshal.ReleaseComObject(_volume);
        _volume = null;
        _endpoint = null;
        _episode = null;
        _set = float.NaN;
        _active = false;
    }

    private bool TryGetVolume(out float level)
    {
        level = 0;
        try
        {
            return _volume != null && _volume.GetMasterVolumeLevelScalar(out level) >= 0 && level is >= 0 and <= 1;
        }
        catch (Exception e) when (e is COMException or InvalidCastException) { return false; }
    }

    private bool SetVolume(float level)
    {
        try
        {
            if (_volume == null || _volume.SetMasterVolumeLevelScalar(level, in VolumeContext) < 0) return false;
            _set = level;
            return true;
        }
        catch (Exception e) when (e is COMException or InvalidCastException) { return false; }
    }
}
