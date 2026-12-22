using System.IO.Pipes;
using System.Text;
using WPods;
using WPods.Core;

// Exercise the desktop status reader over a unique local message-mode pipe.
// No live system service, microphone or Bluetooth adapter participates.
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
using var host = new NamedPipeServerStream(ServicePipes.ServicePipe, PipeDirection.InOut, 1,
    PipeTransmissionMode.Message, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 0, 4096);
using var client = new ServiceStatus();
int versionNotifications = 0;
client.ActiveVersionChanged += () => Interlocked.Increment(ref versionNotifications);
client.Start();
await host.WaitForConnectionAsync(deadline.Token);
host.Write([0x20, 1]);
await AnnounceVersion("0.32.3");
if (await client.ReadStereoAsync(1) != null) throw new Exception("Older service was queried.");
await AnnounceVersion("0.33.0.0");
while (Volatile.Read(ref versionNotifications) < 2)
    await Task.Delay(5, deadline.Token);
if (Volatile.Read(ref versionNotifications) != 2) throw new Exception("Unexpected Bluetooth version notifications.");
if (await client.ReadStereoAsync(0) != null) throw new Exception("Empty device was queried.");
if (await client.ReadStereoAsync(1UL << 48) != null) throw new Exception("Invalid device was queried.");
var first = client.ReadStereoAsync(1);
int firstQuery = await Read(1);
var second = client.ReadStereoAsync(2);
int secondQuery = await Read(2);
if (firstQuery == secondQuery || await first != null) throw new Exception("First check was not retired.");
host.Write(new StereoRecovery(StereoStage.Refused, 10, 7).Response(firstQuery));
host.Write(new StereoRecovery((StereoStage)255, 15, 9).Response(secondQuery));
var observed = new StereoRecovery(StereoStage.Media, 4230, 146);
host.Write(observed.Response(secondQuery));
if (await second != observed) throw new Exception("A stale or malformed response overtook the selected pair.");
var timeout = client.ReadStereoAsync(1);
int expired = await Read(1);
if (await timeout != null) throw new Exception("Missing reply invented an outcome.");
var repeated = client.ReadStereoAsync(1);
int current = await Read(1);
host.Write(observed.Response(expired));
host.Write(default(StereoRecovery).Response(current));
if (await repeated != default(StereoRecovery)) throw new Exception("Late answer reached another check.");
// With zero inbound quota, a service that stops reading can block even
// the 13-byte request. The desktop must still respond to other actions.
var stalled = Task.Run(() => client.ReadStereoAsync(2));
await Task.Delay(75, deadline.Token);
var snapshot = await Task.Run(() => client.Snapshot()).WaitAsync(TimeSpan.FromSeconds(1));
if (snapshot.State != ServiceState.Running || await stalled.WaitAsync(TimeSpan.FromSeconds(2)) != null)
    throw new Exception("An unresponsive service blocked a status check.");
var closing = client.ReadStereoAsync(2);
await Read(2);
client.Dispose();
if (await closing != null || client.Snapshot().Version != "") throw new Exception("Pipe lost but diagnostics survived.");
Console.WriteLine("Stereo report passed version gating, two pairs, invalid and stale replies, timeouts, backpressure, retry and shutdown.");

async Task AnnounceVersion(string expected)
{
    host.Write([0x22, 0, 0, .. Encoding.UTF8.GetBytes(expected + "\0\0\0")]);
    while (client.Snapshot().Version != expected) await Task.Delay(3, deadline.Token);
}

async Task<int> Read(ulong expected)
{
    var bytes = new byte[64];
    int count = await host.ReadAsync(bytes, deadline.Token);
    if (!StereoRecovery.ReadQuery(bytes.AsSpan(0, count), out int id, out ulong address) || address != expected)
        throw new Exception("Status requested for an unexpected device.");
    return id;
}

namespace WPods.Core
{
    internal static class AppIdentity { internal static readonly bool IsPairside = true; }
    internal static class Log
    {
        public static void Info(string origin, string message) { }
        public static void Warn(string origin, string message) { }
    }

    internal static class ServicePipes
    {
        internal static readonly string ServicePipe = $"Parity.Test.{Guid.NewGuid():N}";
        internal const byte ServiceStateMessage = 0x20, ServiceRetryMessage = 0x21, UpdateInfoMessage = 0x22,
            SetAutoUpdateMessage = 0x23, CheckUpdateMessage = 0x24, UpdateNowMessage = 0x25, AppStartedMessage = 0x26;

        internal static NamedPipeClientStream Connect(string name, out int error)
        {
            var stream = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            stream.Connect(2000);
            stream.ReadMode = PipeTransmissionMode.Message;
            error = 0;
            return stream;
        }
    }
}
