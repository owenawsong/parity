using System.Runtime.InteropServices;

namespace WPods.Audio;

// Only the selected test input and any separate live monitor need a Windows meter.
// During capture the sample supplies its own level. During replay we draw its waveform.
internal readonly record struct MicMeterPlan(string? Selected, string? SeparateMonitor)
{
    internal static MicMeterPlan For(string? target, string? calls, string? monitor, bool preferCalls, bool waveform)
    {
        string? selected = waveform ? null : preferCalls ? calls ?? target : target ?? calls;
        return new(selected, string.Equals(selected, monitor, StringComparison.OrdinalIgnoreCase) ? null : monitor);
    }
}

internal sealed class ListenInputMeter : IDisposable
{
    private const int Unavailable = int.MinValue;
    private readonly CancellationTokenSource _stop = new();
    private int _level = Unavailable;
    public string Endpoint { get; }
    internal static void Update(ref ListenInputMeter? meter, string? endpoint, bool invalidated)
    {
        if (!invalidated && meter?.Endpoint == endpoint) return;
        meter?.Dispose();
        meter = endpoint is null ? null : new ListenInputMeter(endpoint);
    }
    public int? Level
    {
        get
        {
            int level = Volatile.Read(ref _level);
            return level == Unavailable ? null : level;
        }
    }

    internal ListenInputMeter(string endpoint)
    {
        Endpoint = endpoint;
        var token = _stop.Token;
        _ = Task.Run(() => RunAsync(token));
    }

    internal static int NextDelay(int previous) => previous <= 0 ? 250 : Math.Min(previous, 2000) * 2;

    private async Task RunAsync(CancellationToken token)
    {
        int retry = 0;
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var meter = AudioEndpoints.OpenPeakMeter(Endpoint);
                    if (meter != null)
                    {
                        try
                        {
                            while (!token.IsCancellationRequested && AudioEndpoints.ReadPeak(meter) is int db)
                            {
                                retry = 0;
                                Volatile.Write(ref _level, db);
                                await Task.Delay(125, token).ConfigureAwait(false);
                            }
                        }
                        finally { Marshal.ReleaseComObject(meter); }
                    }
                }
                catch (Exception e) when (e is COMException or InvalidCastException or InvalidComObjectException
                    or UnauthorizedAccessException) { }
                // Windows can republish the same endpoint ID after a profile change.
                Volatile.Write(ref _level, Unavailable);
                retry = NextDelay(retry);
                await Task.Delay(retry, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { Volatile.Write(ref _level, Unavailable); }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }
}
