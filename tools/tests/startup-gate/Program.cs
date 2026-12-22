using WPods.Core;

// Use isolated handles. Never start a desktop app or open the real service mutex.
internal static class Program
{
    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException(detail);
    }

    [STAThread]
    private static void Main()
    {
        using var shutdown = new AutoResetEvent(false);
        using var activation = new AutoResetEvent(false);
        string isolated = $@"Local\Parity.Test.Frontend.{Guid.NewGuid():N}";
        using var frontend = new Mutex(false, isolated);
        var gate = new FrontendGate(shutdown, activation, frontend);
        static bool NoPrompt(FrontendGate _) => throw new InvalidOperationException("Unexpected login dialog.");

        Require(gate.Enter(false, NoPrompt) == DesktopLaunch.Foreground, "Ordinary launch should open.");
        frontend.ReleaseMutex();
        Require(gate.Enter(true, NoPrompt) == DesktopLaunch.Background, "Sign-in should stay hidden.");
        frontend.ReleaseMutex();

        foreach (bool abandon in new[] { false, true })
        {
            using var blocked = new ManualResetEventSlim();
            using var quit = new ManualResetEventSlim();
            var desktop = new Thread(() =>
            {
                using var owner = new Mutex(false, isolated);
                owner.WaitOne();
                blocked.Set();
                if (!quit.Wait(5000)) throw new TimeoutException("Stuck waiting for desktop quit.");
                if (!abandon) owner.ReleaseMutex();
            });
            desktop.Start();
            Require(blocked.Wait(2000), "Contender never acquired control.");
            Require(gate.Enter(false, _ => true) == DesktopLaunch.Exit, "Prompt bypassed the desktop lock.");
            Require(gate.Enter(false, visible =>
            {
                // Manual cancellation leaves the other app in control.
                Require(visible.Next() == FrontendGate.Signal.Waiting, "Both frontends gained control.");
                activation.Set();
                Require(visible.Next() == FrontendGate.Signal.Activate, "A repeated launch should focus the prompt.");
                return false;
            }) == DesktopLaunch.Exit, "Cancel should exit Parity.");

            shutdown.Set();
            Require(gate.Enter(true, NoPrompt) == DesktopLaunch.Exit, "Installer shutdown must unblock sign-in.");
            if (abandon)
            {
                activation.Set();
                var result = gate.Enter(true, visible =>
                {
                    quit.Set();
                    Require(desktop.Join(2000), "Contender failed to quit.");
                    return visible.Next() == FrontendGate.Signal.Acquired;
                });
                Require(result == DesktopLaunch.Foreground, "Foreground request during quiet startup was lost.");
            }
            else
            {
                quit.Set();
                Require(gate.Enter(true, NoPrompt) == DesktopLaunch.Background, "Sign-in must resume silently.");
                Require(desktop.Join(2000), "Contender failed to exit.");
            }
            frontend.ReleaseMutex(); // Prove that the waiting STA owns the lock.
        }
        Console.WriteLine("Startup handoff passed silent login, foreground activation, cancellation, shutdown and abandoned ownership.");
        using var delivery = new AutoResetEvent(false);
        using var reported = new AutoResetEvent(false);
        int exits = 0, activations = 0;
        void Quit()
        {
            if (++exits == 1) throw new InvalidOperationException("Simulated dispatch failure");
            delivery.Set();
        }
        void Activate() { activations++; delivery.Set(); }
        shutdown.Set();
        using (var signals = new DesktopSignals(shutdown, activation, Quit, Activate, _ => reported.Set()))
        {
            Require(reported.WaitOne(3000), "Lost early shutdown");
            shutdown.Set();
            Require(delivery.WaitOne(3000) && exits == 2, "Retry lost after dispatch failure");
            activation.Set();
            Require(delivery.WaitOne(3000) && activations == 1, "Activation lost after retry");
            shutdown.Set();
            Require(delivery.WaitOne(3000) && exits == 3, "Repeated shutdown not forwarded");
        }
        using (var signals = new DesktopSignals(null, activation, Quit, Activate, _ => reported.Set()))
        {
            activation.Set();
            Require(delivery.WaitOne(3000) && activations == 2 && exits == 3, "Activation-only routing");
        }
        Console.WriteLine("Desktop signals passed early shutdown, dispatch failure, repeated retries and activation.");
    }
}
