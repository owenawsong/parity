#if PAIRSIDE_LIVE
using System.Runtime.InteropServices;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Storage.Streams;
using WPods.Core;

namespace WPods.Nearby;

public sealed partial class NearbyService
{
    private const ushort AppleCompanyId = 0x004c;
    private BluetoothLEAdvertisementWatcher? _windowsWatcher;
    private int _finderRequested;
    private bool _windowsFinderActive;
    private readonly NearbyScanRecovery _scanRecovery = new();
    private bool _receivedAdvert;
    private bool _nativeWatcherStarted;

    internal string DiscoveryStatus => WindowsScanRunning()
        ? "watching" : Volatile.Read(ref _nativeWatcherStarted) ? "legacy" : "waiting";

    private bool WindowsScanRunning()
    {
        try { return Volatile.Read(ref _windowsWatcher)?.Status == BluetoothLEAdvertisementWatcherStatus.Started; }
        catch (Exception e) when (IsScannerUnavailable(e)) { return false; }
    }

    private static bool IsScannerUnavailable(Exception e) =>
        e is COMException or InvalidOperationException or UnauthorizedAccessException or NotSupportedException;

    internal void SetFinderActive(bool active)
    {
        int desired = active ? 1 : 0;
        if (Interlocked.Exchange(ref _finderRequested, desired) != desired)
        {
            ThreadPool.QueueUserWorkItem(static service => service.RestartScan(finderChange: true), this, preferLocal: false);
        }
    }

    // Called under _scanLock. Match the company only: a case record can follow an unrelated Continuity field.
    private bool TryStartWindowsWatcher(bool finderActive)
    {
        try
        {
            var watcher = new BluetoothLEAdvertisementWatcher
            {
                ScanningMode = finderActive ? BluetoothLEScanningMode.Active : BluetoothLEScanningMode.Passive,
                AllowExtendedAdvertisements = !_scanRecovery.LegacyOnly,
            };
            if (finderActive)
            {
                watcher.SignalStrengthFilter.SamplingInterval = TimeSpan.Zero;
            }
            using var company = new DataWriter();
            company.WriteBytes([0x4c, 0x00]);
            watcher.AdvertisementFilter.BytePatterns.Add(new BluetoothLEAdvertisementBytePattern(
                BluetoothLEAdvertisementDataTypes.ManufacturerSpecificData, 0, company.DetachBuffer()));
            Volatile.Write(ref _receivedAdvert, false);
            Volatile.Write(ref _windowsWatcher, watcher);
            watcher.Received += OnWindowsAdvert;
            watcher.Stopped += OnWindowsWatcherStopped;
            watcher.Start();
            _windowsFinderActive = finderActive;
            if (_scanRecovery.ReportStart)
                Log.Info("nearby", finderActive ? "case finder foreground BLE scan started" : "BLE watcher started for AirPods and charging-case broadcasts");
            return true;
        }
        catch (Exception e) when (e is ArgumentException || IsScannerUnavailable(e))
        {
            StopWindowsWatcher();
            if (_scanRecovery.ReportStart)
                Log.Warn("nearby", $"BLE watcher could not start (finder={finderActive}): 0x{e.HResult:X8}");
            return false;
        }
    }

    private void StopWindowsWatcher()
    {
        if (Interlocked.Exchange(ref _windowsWatcher, null) is { } watcher)
        {
            // Removal may invalidate the WinRT object before we can detach.
            // Each cleanup is independent and late events fail the identity check.
            try { watcher.Received -= OnWindowsAdvert; } catch (Exception e) when (IsScannerUnavailable(e)) { }
            try { watcher.Stopped -= OnWindowsWatcherStopped; } catch (Exception e) when (IsScannerUnavailable(e)) { }
            try { watcher.Stop(); } catch (Exception e) when (IsScannerUnavailable(e)) { }
        }
    }

    private void OnWindowsWatcherStopped(BluetoothLEAdvertisementWatcher watcher, BluetoothLEAdvertisementWatcherStoppedEventArgs reason)
    {
        if (!ReferenceEquals(watcher, Volatile.Read(ref _windowsWatcher))) return;
        BluetoothError error = reason.Error;
        // Do not block a WinRT callback on Start or Stop holding the scan lock.
        ThreadPool.QueueUserWorkItem(_ =>
        {
            lock (_scanLock)
            {
                if (_disposed || !ReferenceEquals(watcher, _windowsWatcher)) return;
                var failure = error switch
                {
                    BluetoothError.Success => NearbyScanRecovery.Failure.CleanStop,
                    BluetoothError.NotSupported => NearbyScanRecovery.Failure.Unsupported,
                    _ => NearbyScanRecovery.Failure.Stopped,
                };
                ScheduleScanRetry(failure, $"stopped ({error})", _windowsFinderActive, Volatile.Read(ref _receivedAdvert));
            }
        });
    }

    private void ScheduleScanRetry(NearbyScanRecovery.Failure failure, string reason, bool active = false, bool received = false)
    {
        if (_scanRecovery.Schedule(Environment.TickCount64, failure, active, received) is not { } retry) return;
        if (retry.Report)
            Log.Warn("nearby", $"BLE watcher {reason}, retry in {retry.DelayMs} ms (legacy={_scanRecovery.LegacyOnly})");
        _ = RetryScanAsync(retry);
    }

    private async Task RetryScanAsync(NearbyScanRecovery.Retry retry)
    {
        await Task.Delay(retry.DelayMs).ConfigureAwait(false);
        lock (_scanLock)
        {
            if (!_disposed && _scanRecovery.IsCurrent(retry)) RestartScan(retry: true);
        }
    }

    private void OnWindowsAdvert(BluetoothLEAdvertisementWatcher watcher, BluetoothLEAdvertisementReceivedEventArgs report)
    {
        try
        {
            short rssi = report.RawSignalStrengthInDBm;
            if (rssi == LostRssi || !ReferenceEquals(Volatile.Read(ref _windowsWatcher), watcher))
            {
                return;
            }
            Volatile.Write(ref _receivedAdvert, true);
            foreach (BluetoothLEManufacturerData section in report.Advertisement.GetManufacturerDataByCompanyId(AppleCompanyId))
            {
                using var reader = DataReader.FromBuffer(section.Data);
                var data = new byte[reader.UnconsumedBufferLength];
                reader.ReadBytes(data);
                byte type = report.BluetoothAddressType == BluetoothAddressType.Random ? (byte)1 : (byte)0;
                HandleAdvert(report.BluetoothAddress, type, rssi, data);
            }
        }
        catch (Exception e)
        {
            Log.Error("nearby", "advert handler failed", e);
        }
    }
}
#endif
