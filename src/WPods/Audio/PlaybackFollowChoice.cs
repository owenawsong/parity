#if PAIRSIDE_LIVE
namespace WPods.Audio;

internal sealed class PlaybackFollowChoice
{
    private string? _seen, _attempted;
    private long _since;

    // A route change needs two stable observations. A failed start does not immediately retry.
    internal bool ShouldApply(string? source, long now)
    {
        if (source != _seen)
        {
            _seen = source;
            _since = now;
            return false;
        }
        if (source == null || source == _attempted || now - _since < 1500) return false;
        _attempted = source;
        return true;
    }

    // A process exit ends that playback session. Ignore late exits from a
    // different player and require fresh observations after a relaunch.
    internal bool Reset(string? exitedSource = null)
    {
        if (exitedSource != null && exitedSource != _attempted) return false;
        _seen = _attempted = null;
        return true;
    }
}
#endif
