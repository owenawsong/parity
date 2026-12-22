#if PAIRSIDE_LIVE
using System.IO.Pipes;
using System.Text.Json;

namespace WPods.Core;

// One newline-terminated, read-only snapshot per connection. No request body,
// network listener, poll timer, sensor subscriptions or persisted enable flag.
internal sealed class DeviceFeed : IDisposable
{
    internal const string Name = "Parity.Device.v1";
    private readonly CancellationTokenSource _stop = new();
    private readonly NamedPipeServerStream _pipe;
    private readonly Task _worker;
    private int _disposed;
    internal bool Active => !_worker.IsCompleted && Volatile.Read(ref _disposed) == 0;

    internal DeviceFeed(Func<byte[]> read, string name = Name)
    {
        _pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 0, 4096);
        _worker = ServeAsync(read, _stop.Token);
    }

    private async Task ServeAsync(Func<byte[]> read, CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                await _pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
                try
                {
                    byte[] snapshot = read();
                    stop.ThrowIfCancellationRequested();
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    deadline.CancelAfter(2000);
                    await _pipe.WriteAsync(snapshot, deadline.Token).ConfigureAwait(false);
                    // Disconnect discards unread bytes on Windows. Allow the reader
                    // to close its end after ReadLine. Never interpret any input.
                    await _pipe.ReadAsync(new byte[1], deadline.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!stop.IsCancellationRequested) { }
                catch (IOException) { /* A client can leave without reading. */ }
                // Closing this instance before creating the next would release
                // the name. Keep ownership while waiting for the next reader.
                finally { if (!stop.IsCancellationRequested) _pipe.Disconnect(); }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (stop.IsCancellationRequested) { }
        catch (Exception e) { Log.Warn("device feed", e.GetType().Name); }
        finally { _pipe.Dispose(); }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _stop.Cancel();
        _pipe.Dispose();
        _stop.Dispose();
    }

    internal static byte[] Snapshot(DeviceState? state)
    {
        var ready = state?.Status == SessionStatus.Ready;
        var model = ready ? Models.FromModelNumber(state!.ModelNumber) : null;
        object? Part(int slot)
        {
            if (!ready || state!.BatteryReportAt(slot) is not { Value.Percent: <= 100 } r ||
                r.Value.Status is BatteryStatus.Disconnected or BatteryStatus.Unknown) return null;
            // History preserves the last numeric report when a part disappears.
            // The integration must only expose a reading still present in this session.
            var current = slot switch
            {
                0 => state.LeftBattery, 1 => state.RightBattery,
                2 => state.CaseBattery, _ => state.HeadphoneBattery,
            };
            if (current != r.Value) return null;
            return new { percent = r.Value.Percent, charging = r.Value.Status == BatteryStatus.Charging, reportedAtMs = r.At };
        }
        var status = state is null ? "disconnected" : ready ? "ready" : "unavailable";
        var mode = ready ? state!.ReportedListeningMode : null;
        var snapshot = new {
            version = 1, status, model = model?.Name,
            mode = mode.HasValue ? JsonNamingPolicy.CamelCase.ConvertName(mode.Value.ToString()) : null,
            batteries = new { left = Part(0), right = Part(1), @case = Part(2), headphones = Part(3) },
            sampledAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(snapshot);
        return [..json, (byte)'\n'];
    }
}
#endif
