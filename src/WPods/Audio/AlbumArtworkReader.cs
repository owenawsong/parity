namespace WPods.Audio;

internal static class AlbumArtworkReader
{
    // Shared across windows. Allow the new song through if the previous player's
    // thumbnail stalls, but never accumulate an unbounded number of open streams.
    private static readonly SemaphoreSlim Slots = new(2, 2);

    internal static async Task<string?> ReadAsync(Func<CancellationToken, Task<string?>> decode, CancellationToken stop)
    {
        try
        {
            await Slots.WaitAsync(stop).ConfigureAwait(false);
            // Only cancel the wait. Cancelling a WinRT codec operation from Bind
            // can synchronously dispose the input on the UI thread while it is
            // still in use. The worker owns it through the last native completion.
            var worker = Task.Run(async () =>
            {
                try
                {
                    if (stop.IsCancellationRequested) return null;
                    return await decode(stop).ConfigureAwait(false);
                }
                catch (Exception) { return null; } // The media session may already be gone.
                finally { Slots.Release(); }
            });
            var result = await worker.WaitAsync(stop).ConfigureAwait(false);
            return stop.IsCancellationRequested ? null : result;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return null; }
    }
}
