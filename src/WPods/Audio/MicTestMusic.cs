#if PAIRSIDE_LIVE
using WPods.Core;
using Player = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;

namespace WPods.Audio;

/// <summary>A sample may own one Pause. Never share ownership with ear-detection auto-resume.</summary>
internal sealed class MicTestMusic : IDisposable
{
    private readonly EarMediaTransport _media = new();
    private readonly AapSession _pair;
    private readonly Func<bool> _active;
    private readonly int _worn;
    private int _invalid;
    private bool _paused;

    internal MicTestMusic(AapSession pair, Func<bool> active)
    {
        _pair = pair;
        _active = active;
        _worn = Worn();
        pair.Changed += Changed;
        pair.CallAudioChanged += Call;
    }

    private int Worn() => EarPlaybackPolicy.Count(_pair.State.PrimaryEar, _pair.State.SecondaryEar,
        Models.FromModelNumber(_pair.State.ModelNumber)?.SingleBattery == true);
    private bool Safe() => Volatile.Read(ref _invalid) == 0 && _pair.State.Status == SessionStatus.Ready &&
        _worn > 0 && Worn() == _worn && _pair.State.SleepState != 1 && !_pair.CallAudio && _active();
    private void Changed(DeviceChange change)
    {
        if (((change & DeviceChange.Ear) != 0 && Worn() != _worn) ||
            ((change & DeviceChange.Sleep) != 0 && _pair.State.SleepState == 1)) Invalidate();
    }
    private void Call(bool active) { if (active) Invalidate(); }
    private void Invalidate()
    {
        Interlocked.Exchange(ref _invalid, 1);
        _media.ManualAction();
    }

    internal async Task<bool> PauseAsync(Player expected, Func<bool> mayBegin)
    {
        if (!Safe() || !mayBegin()) return false;
        _paused = await _media.PauseAsync(_pair.Address, () => Safe() && mayBegin(), expected: expected).ConfigureAwait(false);
        if (_paused) _media.ShowWindow(_pair.Address, long.MaxValue);
        return _paused;
    }

    internal async Task<bool> RestoreAsync(Func<bool> released)
    {
        if (!_paused) return false;
        _paused = false;
        try
        {
            return await _media.ResumeAsync(_pair.Address, () => Safe() && released()).ConfigureAwait(false);
        }
        finally { _media.Forget(); }
    }

    public void Dispose()
    {
        _pair.Changed -= Changed;
        _pair.CallAudioChanged -= Call;
        Invalidate();
        _media.Forget();
    }
}
#endif
