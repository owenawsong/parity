using System.Net.Sockets;
using System.Reflection;
using WPods;
using WPods.Service;

if (BluetoothServiceIdentity.RadioModel(@"USB\VID_0bda&PID_0852&MI_00\PRIVATE_DATA") != "0BDA:0852" ||
    BluetoothServiceIdentity.RadioModel(@"USB\VID_1234&PID_5678\SECRET") != "1234:5678" ||
    BluetoothServiceIdentity.RadioModel(@"USB\VID_zzzz&PID_9999") != null ||
    BluetoothServiceIdentity.RadioModel(@"USB\VID_0000&PID_12345") != null ||
    BluetoothServiceIdentity.RadioModel("PERSONAL NAME") != null)
    throw new Exception("An adapter identifier was incomplete or included data outside VID and PID.");

const int port = 37123;
foreach (string bus in new[] { "1-1", "1-2" }) // radio and microphone imports
{
    string[] baseline = ["-t", "37123", "attach", "-r", "127.0.0.1", "-b", bus, "--once"];
    foreach (Version version in new[] { new Version(0, 0, 0, 0), new Version(0, 9, 7, 99), new Version(0, 9, 8, 0), new Version(0, 9, 8, 1), new Version(1, 0, 0, 0) })
    {
        string[] expected = version >= new Version(0, 9, 8, 0) ? [.. baseline, "--receive-mode", "low-latency"] : baseline;
        var command = UsbIpServer.AttachCommand(port, bus, version);
        Check(command.ArgumentList.SequenceEqual(expected) && !command.UseShellExecute, $"USB/IP attach arguments for {version}");
    }
}

foreach ((uint input, uint expected) in new (uint, uint)[] { (0, 0), (10, 10), (14, 0), (22, 0), (31, 31), (43, 43) })
{
    Check(RadioDriver.StartupProblem(input) == expected, $"Unexpected Guard treatment of PnP code {input}");
}
Check(Engine.TakeoverFailed(TimeSpan.FromSeconds(59), 0, false), "A short failed takeover escaped the Guard");
Check(!Engine.TakeoverFailed(TimeSpan.FromSeconds(60), 0, false), "A healthy session counted against the Guard");
Check(Engine.TakeoverFailed(TimeSpan.FromMinutes(10), 10, false), "A long-running PnP failure escaped the Guard");
Check(!Engine.TakeoverFailed(TimeSpan.FromSeconds(1), 10, true), "A deliberate resume replug counted against the Guard");

// Use the normal proxy event handler and Engine eligibility check with an in-memory selection. No server or driver starts.
const ulong address = 0x020000000001;
(ulong Address, string Name) selected = (address, "Selected pair");
var engine = new Engine(selected);
const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
T Field<T>(string name) => (T)typeof(Engine).GetField(name, instance)!.GetValue(engine)!;
void Set(string name, object value) => typeof(Engine).GetField(name, instance)!.SetValue(engine, value);
var hci = Field<HciProxy>("_hci");
var running = Field<ManualResetEventSlim>("_running");
var changed = Field<AutoResetEvent>("_micChanged");
var eligibility = typeof(Engine).GetMethod("ConnectedMicLocked", instance)!;
(ulong, string)? Eligible() => ((ulong, string)?)eligibility.Invoke(engine, null);
void Connect(byte peer, byte handle) => hci.FeedEvents([3, 11, 0, handle, 0, peer, 0, 0, 0, 0, 2, 1, 0], complete: true);
void Disconnect(byte handle) => hci.FeedEvents([5, 4, 0, handle, 0, 0x13], complete: true);
void WaitForChange() => Check(changed.WaitOne(TimeSpan.FromSeconds(3)), "Missing Classic link notification");

running.Set();
Check(Eligible() is null, "Persisted selection attached at boot before connection");
Connect(2, 0x43);
WaitForChange();
Check(Eligible() is null, "A different pair enabled the selected mic");
Connect(1, 0x42);
WaitForChange();
Check(Eligible() == selected, "Selected classic link failed to enable the mic");
running.Reset();
Check(Eligible() is null, "A stopped radio enabled the mic");
running.Set();

// A stand-in for the USB/IP import. Port zero means detach closes only this local socket.
using var imported = new TcpClient();
var handle = imported.Client.SafeHandle;
Set("_mic", new MicDevice(address, selected.Name));
Set("_micClient", imported);
Disconnect(0x43);
WaitForChange();
Check(!handle.IsClosed && Eligible() == selected, "An unrelated disconnect removed the selected mic");
Disconnect(0x42);
WaitForChange();
Check(handle.IsClosed && Eligible() is null, "Selected pair disconnect left the virtual endpoint eligible or open");
Connect(1, 0x44);
WaitForChange();
Check(Eligible() == selected, "Reconnecting the selected pair failed to re-enable the mic");
Field<CancellationTokenSource>("_stop").Cancel();
Check(Eligible() is null, "An in-flight attach could publish during shutdown");

Console.WriteLine("USB/IP receive-mode, PnP Guard exclusions, and selected Classic microphone lifecycle passed.");

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
