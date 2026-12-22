namespace WPods.Nearby;

// Serialized by NearbyService's scan lock. A replacement attempt invalidates
// the pending retry, even if the old watcher never reached Started.
internal sealed class NearbyScanRecovery
{
    internal enum Failure { Start, Stopped, CleanStop, Unsupported, NoAdapter }
    internal readonly record struct Retry(long Generation, int DelayMs, bool Report);

    private long _generation;
    private long _startedAt;
    private int _failures;
    private int _emptyStarts;
    private bool _waiting;
    internal bool LegacyOnly { get; private set; }
    internal bool PassiveOnly { get; private set; }
    internal bool CheckAdapter => _failures >= 3;
    internal bool ReportStart => _failures == 0;

    internal void Begin(long now, bool retry, bool resetAdapter)
    {
        ++_generation;
        _waiting = false;
        _startedAt = now;
        if (!retry) _failures = _emptyStarts = 0;
        if (resetAdapter) LegacyOnly = PassiveOnly = false;
    }

    internal Retry? Schedule(long now, Failure reason, bool active = false, bool received = false)
    {
        if (_waiting) return null;
        _waiting = true;
        // A working scan can run for hours without an Apple device in range.
        // It should recover promptly even if the previous startup was difficult.
        if (received || now - _startedAt >= 15_000) _failures = _emptyStarts = 0;

        // Some adapters stop a new extended scan immediately with Success.
        // Only change compatibility after repeated empty starts. Keep the
        // manufacturer filter so the legacy scan can still see case records.
        bool empty = !received && now - _startedAt < 1_000 && reason == Failure.CleanStop;
        _emptyStarts = empty ? _emptyStarts + 1 : 0;
        if (reason == Failure.Unsupported || _emptyStarts >= 2)
        {
            if (LegacyOnly && active) PassiveOnly = true;
            LegacyOnly = true;
            _emptyStarts = 0;
        }

        _failures = Math.Min(_failures + 1, 8);
        int delay = reason == Failure.NoAdapter ? 60_000 : Math.Min(60_000, 750 << (_failures - 1));
        return new(_generation, delay, _failures is 1 or 2 or 4 or 7);
    }

    internal bool IsCurrent(Retry retry) => _waiting && retry.Generation == _generation;
}
