namespace WPods.Core;

// Dispatch only: both actions must post to the UI, never wait for it. One sleeping
// waiter keeps setup and second launches independent of busy audio worker threads.
internal sealed class DesktopSignals : IDisposable
{
    private readonly ManualResetEvent _stop = new(false);
    private readonly Thread _thread;
    private int _disposed;

    internal DesktopSignals(EventWaitHandle? shutdown, EventWaitHandle activate,
        Action requestExit, Action show, Action<Exception> report)
    {
        WaitHandle[] handles = shutdown is null ? [_stop, activate] : [_stop, shutdown, activate];
        _thread = new Thread(() =>
        {
            while (true)
            {
                int index = WaitHandle.WaitAny(handles);
                if (index == 0) return;
                try
                {
                    // Keep accepting explicit retries even if a prior post failed.
                    if (handles[index] == shutdown) requestExit();
                    else show();
                }
                catch (Exception error) { report(error); }
            }
        }) { Name = "Desktop signals", IsBackground = true };
        _thread.Start();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _stop.Set();
        _thread.Join();
        _stop.Dispose();
    }
}
