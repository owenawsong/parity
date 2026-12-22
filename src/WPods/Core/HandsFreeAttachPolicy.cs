namespace WPods.Core;

internal static class HandsFreeAttachPolicy
{
    // Windows enumerates both playback profiles on connection. Disabling HFP in
    // that window can leave an otherwise connected pair with a silent stereo output.
    internal static async Task DisableWhenIdleAsync(Task ended, Func<bool> stillWanted, Func<bool> inCall,
        Func<Func<bool>, Task<bool>> apply, Func<TimeSpan, Task> delay)
    {
        var wait = TimeSpan.FromSeconds(10);
        bool MayDisable() => !ended.IsCompleted && stillWanted() && !inCall();
        while (!ended.IsCompleted && stillWanted())
        {
            var elapsed = delay(wait);
            if (await Task.WhenAny(elapsed, ended).ConfigureAwait(false) == ended) return;
            await elapsed.ConfigureAwait(false);
            if (MayDisable() && await apply(MayDisable).ConfigureAwait(false)) return;
            // A call can also begin while Windows is resolving the device.
            wait = TimeSpan.FromSeconds(1);
        }
    }
}
