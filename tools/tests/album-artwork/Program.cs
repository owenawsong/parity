using WPods.Audio;

static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);
var start = Gate();
var unblock = Gate();
var released = Gate();
using var old = new CancellationTokenSource();
var caller = Environment.CurrentManagedThreadId;
int worker = 0;
var stale = AlbumArtworkReader.ReadAsync(async token =>
{
    worker = Environment.CurrentManagedThreadId;
    start.SetResult();
    try { await unblock.Task; return "wrong song"; }
    finally { released.SetResult(); }
}, old.Token);
await start.Task.WaitAsync(TimeSpan.FromSeconds(3));
if (worker == caller) throw new Exception("Thumbnail opened on UI thread.");
old.Cancel();
if (await stale.WaitAsync(TimeSpan.FromSeconds(1)) != null || released.Task.IsCompleted)
    throw new Exception("Cancellation disposed an active native read or returned stale art.");
if (await AlbumArtworkReader.ReadAsync(_ => Task.FromResult<string?>("next"), default) != "next")
    throw new Exception("Blocked thumbnail prevented another track.");
using var second = new CancellationTokenSource();
var both = Gate();
var occupied = AlbumArtworkReader.ReadAsync(async _ =>
{
    both.SetResult();
    await unblock.Task;
    return "late";
}, second.Token);
await both.Task.WaitAsync(TimeSpan.FromSeconds(3));
int queued = 0;
for (int i = 0; i < 100; i++)
{
    using var skip = new CancellationTokenSource();
    var result = AlbumArtworkReader.ReadAsync(_ =>
    {
        Interlocked.Increment(ref queued);
        return Task.FromResult<string?>("queued");
    }, skip.Token);
    skip.Cancel();
    if (await result.WaitAsync(TimeSpan.FromSeconds(1)) != null) throw new Exception("Stale queue result.");
}
second.Cancel();
if (await occupied != null || queued != 0) throw new Exception("Concurrent native read limit exceeded.");
unblock.SetResult();
await released.Task.WaitAsync(TimeSpan.FromSeconds(3));
if (await AlbumArtworkReader.ReadAsync(_ => throw new IOException(), default) != null)
    throw new Exception("Failed image broke playback.");
if (await AlbumArtworkReader.ReadAsync(_ => Task.FromResult<string?>("fresh"), default)
        .WaitAsync(TimeSpan.FromSeconds(3)) != "fresh") throw new Exception("Permit lost.");
Console.WriteLine("Album art passed blocked player, prompt cancellation, 100 skipped covers, bounded streams and recovery.");
