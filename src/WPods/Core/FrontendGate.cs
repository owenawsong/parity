namespace WPods.Core;

internal enum DesktopLaunch { Exit, Background, Foreground }

// WPods holds its desktop mutex on its main thread for the entire session.
// Acquire it on Parity's main thread too. The service may have only one controller.
internal sealed class FrontendGate(EventWaitHandle shutdown, EventWaitHandle activation, Mutex frontend)
{
    internal enum Signal { Exit, Activate, Acquired, Waiting }
    private readonly WaitHandle[] _signals = [shutdown, activation, frontend];
    private bool _acquired;

    internal DesktopLaunch Enter(bool startup, Func<FrontendGate, bool> prompt)
    {
        // At login, sleep in Windows without a timer or a modal dialog. Clicking
        // the app later promotes that same launch to an interactive one.
        while (true)
        {
            switch (Next(block: startup))
            {
                case Signal.Exit: return DesktopLaunch.Exit;
                case Signal.Activate: startup = false; break;
                case Signal.Acquired: return startup ? DesktopLaunch.Background : DesktopLaunch.Foreground;
                case Signal.Waiting:
                    // A dialog result alone can never grant control of the audio session.
                    _acquired = false;
                    return prompt(this) && _acquired ? DesktopLaunch.Foreground : DesktopLaunch.Exit;
            }
        }
    }

    internal Signal Next(bool block = false)
    {
        try
        {
            int index = WaitHandle.WaitAny(_signals, block ? Timeout.Infinite : 0);
            _acquired = index == 2;
            return index switch
            {
                0 => Signal.Exit,
                1 => Signal.Activate,
                2 => Signal.Acquired,
                _ => Signal.Waiting,
            };
        }
        catch (AbandonedMutexException e) when (e.MutexIndex == 2)
        {
            // WPods exits without ReleaseMutex. Windows grants us ownership
            // with this exception. There is no shared mutable state to repair.
            _acquired = true;
            return Signal.Acquired;
        }
    }
}
