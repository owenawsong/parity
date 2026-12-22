using NAudio.CoreAudioApi;
using WPods.Audio;

static void Check(bool ok, string issue)
{
    if (!ok) throw new InvalidOperationException(issue);
}

var pair = new AudioEndpointVolume(.5f);
var slider = new AudioEndpointVolume(.9f);
using (var link = new SpatialVolumeLink(pair, slider, () => true))
{
    Check(slider.MasterVolumeLevelScalar == .5f, "Initial slider did not inherit the pair's level.");
    // Windows switches playback roles between construction and Start. The
    // Bluetooth device can finish restoring its own state during that gap.
    pair.Change(.25f, true);
    link.Start();
    Check(slider.Mute && slider.MasterVolumeLevelScalar == .25f, "Lost pair mute or level during handoff.");
    slider.Change(.3f, slider.Mute);
    Check(SpinWait.SpinUntil(() => pair.MasterVolumeLevelScalar == .3f, 2000), "Slider did not reach the pair.");
}
Check(pair.Mute, "A slider movement undid the pair's mute after reconnect.");

using (var link = new SpatialVolumeLink(pair, slider, () => false))
{
    pair.Change(.2f, false);
    link.Start();
    Check(slider.Mute && slider.MasterVolumeLevelScalar == .3f, "Handoff wrote to a route no longer owned.");
}

using (var link = new SpatialVolumeLink(pair, slider, () => true))
{
    link.Start();
    // A device mute arrives while the worker is reading the slider.
    slider.AfterMuteRead = () => pair.Change(.1f, true);
    slider.Change(.8f, false);
    Check(SpinWait.SpinUntil(() => slider.MasterVolumeLevelScalar == .1f && slider.Mute, 2000),
        "A stale slider update overwrote a newer device notification.");
}
Check(pair.Mute && pair.MasterVolumeLevelScalar == .1f, "Newer device state did not survive sync.");
Console.WriteLine("Passed spatial volume handoff, lost route and overlapping device/slider changes.");

// No Windows audio libraries or hardware are used by this test.
namespace NAudio.CoreAudioApi
{
    internal sealed record AudioVolumeNotificationData(Guid EventContext);

    internal sealed class AudioEndpointVolume(float initial)
    {
        private volatile float _level = initial;
        private volatile bool _mute;
        internal Guid NotificationGuid { get; set; }
        internal event Action<AudioVolumeNotificationData>? OnVolumeNotification;
        internal Action? AfterMuteRead;
        internal float MasterVolumeLevelScalar
        {
            get => _level;
            set { _level = value; OnVolumeNotification?.Invoke(new(NotificationGuid)); }
        }
        internal bool Mute
        {
            get
            {
                bool value = _mute;
                Interlocked.Exchange(ref AfterMuteRead, null)?.Invoke();
                return value;
            }
            set { _mute = value; OnVolumeNotification?.Invoke(new(NotificationGuid)); }
        }
        internal void Change(float level, bool muted)
        {
            _level = level;
            _mute = muted;
            OnVolumeNotification?.Invoke(new(Guid.Empty));
        }
    }
}
