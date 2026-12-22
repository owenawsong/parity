using WPods.Core;

Native.Devices[1] = false;
Native.Devices[2] = true;
var events = new List<(ulong Address, bool Up)>();
var intervals = new List<int>();
Action? beforeProbe = null;
using var link = new BluetoothLink(delay =>
{
    intervals.Add(delay);
    beforeProbe?.Invoke();
    return Task.CompletedTask;
});
link.LinkChanged += (address, up) => events.Add((address, up));
link.Start();
// Existing radio path, no HCI edge for either pair during sleep.
Native.Devices[1] = true;
Native.Devices[2] = false;
await link.RecoverAsync();
if (!link.IsUp(1) || link.IsUp(2)) throw new Exception("Lost link changes left the old pair attached after wake.");
if (!events.SequenceEqual([(1UL, true), (2UL, false)]) || !intervals.SequenceEqual([350, 1200, 3000]))
    throw new Exception("Wrong link event order, duplicate transition or unbounded polls.");
if (Native.Attempts != 1) throw new Exception("A healthy radio was registered twice.");
if (Native.Reads != 5) throw new Exception("Expected two initial reads, one up check and two down checks.");

events.Clear();
intervals.Clear();
beforeProbe = () => Native.Devices[1] = intervals.Count switch { 1 => false, 2 => null, _ => false };
await link.RecoverAsync();
if (events.Count != 0 || !link.IsUp(1)) throw new Exception("A missing device snapshot closed a live session.");
beforeProbe = null;

// The Windows read says down, but an HCI report races it and confirms the connection.
Native.DuringRead = () =>
{
    Native.DuringRead = null;
    Native.Report(1, true);
};
await link.RecoverAsync();
if (!link.IsUp(1) || events.Count != 0) throw new Exception("A stale query beat a live HCI report.");
Native.Devices[1] = true;
Native.DuringRead = () =>
{
    Native.DuringRead = null;
    Native.Report(1, false);
};
await link.RecoverAsync();
if (link.IsUp(1) || !events.SequenceEqual([(1UL, false)]))
    throw new Exception("A stale wake probe reconnected a freshly disconnected device.");
events.Clear();
Native.DuringRead = () =>
{
    Native.DuringRead = null;
    Native.Report(1, false);
};
link.Recheck(1);
if (link.IsUp(1) || events.Count != 0) throw new Exception("Failed control retry beat a newer disconnect.");
link.Recheck(1);
if (!link.IsUp(1) || !events.SequenceEqual([(1UL, true)])) throw new Exception("Valid control recheck was lost.");
Native.Devices[1] = false;
Native.DuringRead = () =>
{
    Native.DuringRead = null;
    Native.Report(1, true);
};
link.Recheck(1);
if (!link.IsUp(1) || events.Count != 1) throw new Exception("A stale failed control read detached a live pair.");
link.Dispose();

// Access to an adapter's handle can lag interface enumeration. Recover without
// waiting for a second USB arrival and never leave a polling loop running.
Native.Register = false;
Native.Attempts = 0;
using (var cold = new BluetoothLink(delay =>
{
    if (delay == 1200) Native.Register = true;
    return Task.CompletedTask;
}))
{
    cold.Start();
    if (Native.Attempts != 3) throw new Exception("Initial HCI registration failure was permanent.");
    Native.Report(2, true);
    if (!cold.IsUp(2)) throw new Exception("Recovered notification handle didn't receive an edge.");
}

// A second wake supersedes pending work and closing cancels the final pass.
var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var pending = new BluetoothLink(_ => gate.Task);
pending.Start();
int before = Native.Reads;
var first = pending.RecoverAsync();
var second = pending.RecoverAsync();
gate.SetResult();
await Task.WhenAll(first, second);
if (Native.Reads - before > 6) throw new Exception("Overlapping wake events started duplicate probes.");
gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
before = Native.Reads;
var last = pending.RecoverAsync();
pending.Dispose();
gate.SetResult();
await last;
if (Native.Reads != before || Native.OpenHandles != 0) throw new Exception("Stale scan or leaked radio handle.");

// Enumeration can precede a readable pairing record. The ACL was already up
// before the service started, so Windows won't send another HCI edge.
using (var pairing = new BluetoothLink())
{
    pairing.Start();
    var listed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    int changes = 0;
    pairing.DevicesChanged += () =>
    {
        changes++;
        listed.TrySetResult();
    };
    pairing.LinkChanged += (address, up) =>
    {
        if (address == 3 && up) connected.TrySetResult();
    };
    Native.Devices[3] = null;
    Native.ReportInstance(3, Native.CmNotifyActionDeviceInstanceEnumerated);
    await listed.Task.WaitAsync(TimeSpan.FromSeconds(3));
    if (pairing.IsUp(3)) throw new Exception("Unreadable pairing was reported connected.");
    Native.Devices[3] = true;
    Native.ReportInstance(3, Native.CmNotifyActionDeviceInstanceStarted);
    await connected.Task.WaitAsync(TimeSpan.FromSeconds(3));
    if (!pairing.IsUp(3) || changes != 1 || Native.OpenHandles != 0)
        throw new Exception("Service startup missed the ACL, duplicated the pairing or leaked a radio.");
    if (pairing.Snapshot().Single(device => device.Address == 3).Name != "Test buds")
        throw new Exception("The newly readable name was lost after service startup.");
}
Console.WriteLine("Bluetooth link passed missed up/down, transient failures, live HCI precedence, startup registration, repeated wake, exit and late service start.");
