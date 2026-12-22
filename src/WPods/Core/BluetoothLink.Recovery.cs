namespace WPods.Core;

internal sealed partial class BluetoothLink
{
    private readonly Func<int, Task> _delay;
    private long _recovery;

    public BluetoothLink() : this(Task.Delay) { }
    internal BluetoothLink(Func<int, Task> delay) => _delay = delay;

    // Sleep can suppress HCI edges even when the radio interface never leaves.
    // Re-read only known pairs. Never page a device or force a new session.
    internal async Task RecoverAsync()
    {
        try
        {
            long generation;
            (ulong Address, Entry Device, long Revision)[] snapshot;
            lock (_lock)
            {
                if (_disposed || !_self.IsAllocated) return;
                generation = ++_recovery;
                snapshot = _devices.Select(item => (item.Key, item.Value, item.Value.Revision)).ToArray();
            }
            HashSet<ulong> pendingDown = [];
            foreach (int delay in new[] { 350, 1_200, 3_000 })
            {
                await _delay(delay).ConfigureAwait(false);
                lock (_lock)
                {
                    if (_disposed || generation != _recovery) return;
                }
                var paths = Native.GetInterfaces(Native.RadioInterface);
                lock (_lock)
                {
                    if (_disposed || generation != _recovery) return;
                    foreach (string path in paths)
                        if (!_radioByPath.ContainsKey(path) && RegisterRadio(path))
                            Log.Info("link", "recovered radio notifications");
                }
                foreach (var (address, device, revision) in snapshot)
                {
                    lock (_lock)
                    {
                        if (_disposed || generation != _recovery) return;
                        if (device.Revision != revision || _devices.GetValueOrDefault(address) != device) continue;
                    }
                    // Query outside the lock. The UI and HCI callback must
                    // remain responsive even when the adapter is powering up.
                    bool? connected = TryQuery(address, out _, readName: false);
                    lock (_lock)
                    {
                        if (_disposed || generation != _recovery) return;
                        if (device.Revision != revision || _devices.GetValueOrDefault(address) != device) continue;
                        if (!connected.HasValue || connected.Value == device.Up)
                        {
                            pendingDown.Remove(address);
                            continue;
                        }
                        // Early disconnected snapshots can be transient. Require
                        // two successive valid reports before dropping a session.
                        if (!connected.Value && pendingDown.Add(address)) continue;
                        device.Up = connected.Value;
                    }
                    Log.Info("link", $"recovered {Mac.Format(address)} link {(connected.Value ? "up" : "down")}");
                    LinkChanged?.Invoke(address, connected.Value);
                }
            }
        }
        catch (Exception e)
        {
            Log.Error("link", "radio recovery failed", e);
        }
    }
}
