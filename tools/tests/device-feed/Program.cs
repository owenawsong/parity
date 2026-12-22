using System.IO.Pipes;
using System.Text.Json;
using WPods.Core;
static void Check(bool pass) { if (!pass) throw new InvalidOperationException("Unexpected device snapshot"); }
string name = "Parity.Test." + Guid.NewGuid().ToString("N");
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(14));
DeviceState? state = null;
async Task<JsonElement> ReadAsync()
{
    using var client = new NamedPipeClientStream(".", name, PipeDirection.In, PipeOptions.Asynchronous);
    await client.ConnectAsync(2500, timeout.Token);
    using var reader = new StreamReader(client);
    string? line = await reader.ReadLineAsync(timeout.Token);
    Check(line is not null && !line.Contains("address") && !line.Contains("bpm") && !line.Contains("serial"));
    return JsonSerializer.Deserialize<JsonElement>(line!);
}
using (var server = new DeviceFeed(() => DeviceFeed.Snapshot(Volatile.Read(ref state)), name))
{
    Check((await ReadAsync()).GetProperty("status").GetString() == "disconnected");
    var device = new DeviceState(0, 0, PodSettings.None) { ModelNumber = "A3053" };
    Volatile.Write(ref state, device);
    Check((await ReadAsync()).GetProperty("status").GetString() == "unavailable");
    device.Status = SessionStatus.Ready;
    device.SetBattery(4, new Battery(73, BatteryStatus.Discharging));
    device.SetBattery(8, new Battery(61, BatteryStatus.Charging));
    device.ReportListeningMode(3, Environment.TickCount64);
    device.PushListeningMode(2, Environment.TickCount64);
    for (int i = 0; i < 25; i++)
    {
        var data = await ReadAsync();
        Check(data.GetProperty("mode").GetString() == "transparency");
        Check(data.GetProperty("model").GetString() == "AirPods 4");
        var batteries = data.GetProperty("batteries");
        Check(batteries.GetProperty("case").GetProperty("charging").GetBoolean());
        Check(batteries.GetProperty("left").GetProperty("percent").GetInt32() == 73);
        Check(batteries.GetProperty("right").ValueKind == JsonValueKind.Null);
    }
    device.SetBattery(4, new Battery(null, BatteryStatus.Disconnected));
    device.SetBattery(8, default);
    var removed = (await ReadAsync()).GetProperty("batteries");
    Check(removed.GetProperty("left").ValueKind == JsonValueKind.Null);
    Check(removed.GetProperty("case").ValueKind == JsonValueKind.Null);
    Check(device.BatteryReportAt(2)?.Value.Percent == 61);
    Volatile.Write(ref state, null);
    Check((await ReadAsync()).GetProperty("batteries").GetProperty("case").ValueKind == JsonValueKind.Null);
    using var stalled = new NamedPipeClientStream(".", name, PipeDirection.In, PipeOptions.Asynchronous);
    await stalled.ConnectAsync(2000, timeout.Token);
    Check((await ReadAsync()).GetProperty("status").GetString() == "disconnected");
}
using var restarted = new DeviceFeed(() => DeviceFeed.Snapshot(null), name);
Check((await ReadAsync()).GetProperty("version").GetInt32() == 1);
Console.WriteLine("Device feed passed missing data, reported mode, 25 reconnects, stalled reader and shutdown.");
namespace WPods.Core
{
    internal static class Log
    {
        public static void Info(string category, string message) { }
        public static void Warn(string category, string message) => Console.WriteLine(message);
    }
}
