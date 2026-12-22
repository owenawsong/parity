#if PAIRSIDE_LIVE
using WPods.Core;

namespace WPods.Ui;

internal sealed partial class TrayApp
{
    private DeviceFeed? _deviceFeed;
    private bool _deviceFeedUnavailable;

    private void ConfigureDeviceFeed(bool enable)
    {
        _deviceFeedUnavailable = false;
        if (!enable || _deviceFeed?.Active != true)
        {
            _deviceFeed?.Dispose();
            _deviceFeed = null;
            if (enable)
            {
                try
                {
                    _deviceFeed = new DeviceFeed(() =>
                    {
                        var session = _connections.Session;
                        var report = DeviceFeed.Snapshot(session?.State);
                        return _connections.Session == session ? report : DeviceFeed.Snapshot(null);
                    });
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
                {
                    _deviceFeedUnavailable = true;
                    Log.Warn("device feed", e.GetType().Name);
                }
            }
        }
        SendDeviceFeed();
    }

    private void SendDeviceFeed() => PulseMessage(new { type = "deviceFeed", enabled = _deviceFeed?.Active == true,
        unavailable = _deviceFeedUnavailable || _deviceFeed is { Active: false } });
}
#endif
