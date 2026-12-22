using System.Diagnostics;
using WPods.Audio;
using WPods.Core;
using Player = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Manager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using static Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

static void Check(bool condition, string reason)
{
    if (!condition) throw new InvalidOperationException(reason);
}

var player = new Player("music");
var other = new Player("video");
other.Set(Paused);
Manager.Instance.Show(player, other);
var connection = new ConnectionManager();
var device = new AapSession();
var mic = new MicPipeline();
var worker = new EarPause(connection, mic);
int changes = 0;
worker.Media.WindowChanged += () => Interlocked.Increment(ref changes);
connection.Attach(device);
async Task Wear(int count) { device.Report(count); await worker.IdleAsync(); }
var song = new AudioEndpoints.EarTrack("Song", "Band", "Record", 1);
EarMediaTransport.WearPause? Notice() => worker.Media.WindowFor(player, song);
long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

await Wear(2);
Check(player.Pauses == 0 && Notice() is null, "The initial report changed playback.");
await Wear(1);
var first = Notice();
Check(changes > 0 && player.Pauses == 1 && first is { DeviceId: "000000000001", State: "paused" } &&
    first.UntilMs - Now() is > 14000 and <= 15000, "Missing 15-second notice.");
Check(worker.Media.WindowFor(other, song) is null && worker.Media.WindowFor(player, song with { Title = "New" }) is null,
    "A second player or changed track inherited the notice.");
await Wear(0);
Check(first == Notice(), "Removing the second bud extended the window.");
player.OnRead = () => device.Report(2);
await Wear(1);
player.OnRead = null;
Check(player.Plays == 1 && Notice() is null, "The other bud returning during the resume check lost the Play request.");
Console.WriteLine("Passed matching, 15-second deadline, and overlapping bud returns.");

connection.Settings.Window(60);
await Wear(1);
Check(Notice() is { } longer && longer.UntilMs - Now() is > 59000 and <= 60000, "Missing one-minute window.");
worker.ExpireNow();
await worker.IdleAsync();
Check(Notice() is { State: "expired" }, "No expiry feedback.");
await Wear(2);
Check(player.Plays == 1, "Expired pause resumed.");
connection.Settings.Window(0);
await worker.IdleAsync();
Check(Notice() is null, "Preference change left stale expiry feedback.");
player.Set(Playing);
await Wear(1);
await Wear(2);
Check(player.Pauses == 3 && player.Plays == 1 && Notice() is null, "Manual-only preference was ignored.");
Console.WriteLine("Passed 60-second, expired and manual-only windows.");

connection.Settings.Window(15);
await Wear(1);
await Wear(2);
Check(player.Pauses == 3 && player.Plays == 1, "A preexisting pause became automatic.");
player.Set(Playing);
SpotifyRouting.OnCapture = () => player.Set(Paused);
await Wear(1);
SpotifyRouting.OnCapture = null;
await Wear(2);
Check(player.Pauses == 3 && player.Plays == 1, "A manual pause during output lookup was overwritten.");

foreach (string reason in new[] { "manual", "playback", "ambiguous", "closed", "track", "output", "preference", "reconnect", "unknown", "call", "capture", "removed again" })
{
    connection.Settings.Window(15);
    player.Set(Playing);
    await Wear(reason == "removed again" ? 0 : 1);
    Check(Notice() is { State: "paused" }, $"Missing initial pause for {reason}.");
    switch (reason)
    {
        case "manual": worker.Media.ManualAction(); break;
        case "playback": other.Set(Playing); other.Set(Paused); break;
        case "ambiguous": Manager.Instance.Show(player, new Player("music")); Manager.Instance.Show(player, other); break;
        case "closed": Manager.Instance.Show(other); Manager.Instance.Show(player, other); break;
        case "track": player.ChangeSong("New"); break;
        case "output": SpotifyRouting.OutputMatches = false; break;
        case "preference": connection.Settings.Window(0); break;
        case "reconnect": connection.Detach(); connection.Attach(device); break;
        case "unknown": await Wear(-1); break;
        case "call": device.CallAudio = true; break;
        case "capture": mic.Capturing = true; break;
        case "removed again": player.OnRead = () => device.Report(0); break;
    }
    if (reason is "manual" or "playback" or "ambiguous" or "closed")
        Check(Notice() is null, $"Feedback survived {reason}.");
    await Wear(2);
    Check(player.Plays == 1 && Notice() is null, $"Unsafe resume or stale notice after {reason}.");
    player.OnRead = null;
    player.ChangeSong("Song");
    SpotifyRouting.OutputMatches = true;
    mic.Capturing = device.CallAudio = false;
}
Console.WriteLine("Passed explicit pause, competing action, player, track, route, preference, reconnect, and wear safety checks.");

// An interruption is still relevant if it ends before the next wear report.
foreach (string reason in new[] { "completed call", "completed capture", "sleep with setting disabled", "new media session", "Windows sleep" })
{
    await Wear(2);
    player.Set(Playing);
    await Wear(1);
    Check(Notice() is { State: "paused" }, $"Missing pause before {reason}.");
    switch (reason)
    {
        case "completed call": device.Call(true); device.Call(false); break;
        case "completed capture": mic.Capture(true); mic.Capture(false); break;
        case "sleep with setting disabled": device.Sleep(true); device.Sleep(false); break;
        case "new media session":
            var newPlayer = new Player("new");
            Manager.Instance.Show(player, other, newPlayer);
            newPlayer.Set(Paused);
            Manager.Instance.Show(player, other);
            break;
        case "Windows sleep": worker.OnSystemSuspend(); worker.OnSystemResume(); break;
    }
    await Wear(2);
    Check(player.Plays == 1 && Notice() is null, $"The pause was retained or resumed after {reason}.");
}

player.Set(Playing);
await Wear(1);
player.OnRead = () => { device.Sleep(true); device.Sleep(false); };
await Wear(2);
player.OnRead = null;
Check(player.Plays == 1 && Notice() is null, "Sleep during the resume checks did not cancel Play.");

var timeline = new ConnectionTimeline();
worker.Media.Decision += timeline.Record;
connection.Settings.SleepPause(true);
mic.Status = MicStatus.NotActive;
player.Set(Playing);
int pauses = player.Pauses;
device.Sleep(true);
await worker.IdleAsync();
Check(player.Pauses == pauses + 1 && Notice() is null, "Sleep pause opened a wear resume window.");
Check(timeline.Read(1)[0].Kind == ConnectionEvent.SleepPause, "Sleep pause should have its own diagnostic.");
device.Sleep(false);
await Wear(1);
await Wear(2);
Check(player.Plays == 1, "Waking the AirPods and reinserting a bud started playback.");
Console.WriteLine("Passed sleep-only pause and checks for stale resume after a completed call or recording, new player, or sleep.");

player.DelayPauseReport = true;
player.Set(Playing);
int before = player.Pauses;
await Wear(1);
await Wear(0);
Check(player.Pauses == before + 1, "Two removals sent duplicate Pause before the broker reflected it.");
var fastReturn = Wear(2);
await Task.Delay(95);
player.Set(Paused);
await fastReturn;
Check(player.Plays == 2 && timeline.Read(1)[0].Kind == ConnectionEvent.Resume, "Lost fast reinsertion during delayed pause.");
await Wear(1);
fastReturn = Wear(2);
await Task.Delay(40);
worker.Media.ManualAction();
player.Set(Paused);
await fastReturn;
Check(player.Plays == 2 && timeline.Read(1)[0].Kind == ConnectionEvent.ResumeSkipped, "Resumed after a manual action while waiting.");
Console.WriteLine("Passed delayed Pause, rapid double removal, return, intervening manual action and diagnostics.");

// A single broker event may replace a browser tab or a restarted app without
// ever exposing an empty list or two players for the same app.
player.DelayPauseReport = false;
foreach (bool replaceTarget in new[] { true, false })
{
    Manager.Instance.Show(player, other);
    player.Set(Playing);
    await Wear(1);
    Check(Notice() is { State: "paused" }, "Missing pause before session replacement.");
    var replacement = new Player(replaceTarget ? "music" : "video");
    replacement.Set(Paused);
    if (replaceTarget) Manager.Instance.Show(replacement, other);
    else Manager.Instance.Show(player, replacement);
    Check(Notice() is null && worker.Media.WindowFor(replacement, song) is null,
        "A same-app replacement retained an unwatched resume window.");
    await Wear(2);
    Check(player.Plays == 2 && replacement.Plays == 0, "Same-app replacement inherited Play.");
}

// Some Windows brokers replace only the managed wrapper. Native identity still
// matches and an unrelated session closing must not cancel the pending resume.
var original = new WrappedPlayer(17);
Manager.Instance.Show(original, other);
await Wear(1);
var rewrapped = new WrappedPlayer(17);
rewrapped.Set(Paused);
Manager.Instance.Show(rewrapped);
Check(worker.Media.WindowFor(rewrapped, song) is { State: "paused" }, "Rewrapped session lost the notice.");
await Wear(2);
Check(original.Plays + rewrapped.Plays == 1, "Rewrapped original session did not receive one Play.");
Console.WriteLine("Passed same-app session replacement, native wrapper identity and unrelated session closure.");

Manager.Instance.Show(player, other);
player.Set(Playing);
await Wear(1);
player.ChangeSong("Song"); // An earlier refresh is harmless when the track can be verified.
await Wear(2);
Check(player.Plays == 3, "A metadata refresh blocked a verified resume.");
await Wear(1);
player.ChangeSong("Song");
SpotifyRouting.OnVerify = () => player.ChangeSong("Different song");
await Wear(2);
SpotifyRouting.OnVerify = null;
Check(player.Plays == 3 && player.PlaybackStatus == Paused && timeline.Read(1)[0].Kind == ConnectionEvent.TrackChanged,
    "A song selected during output verification inherited Play.");
Console.WriteLine("Passed metadata refresh and track change during output verification.");

player.DelayPauseReport = true;
player.ChangeSong("Song");
int successes = 0;
foreach (var (delay, notify) in new[] { (15, true), (95, true), (550, true), (95, false) })
{
    player.Set(Playing);
    int plays = player.Plays;
    await Wear(1);
    player.Set(Changing);
    var inserting = Wear(2);
    await Task.Delay(delay);
    long reported = Stopwatch.GetTimestamp();
    player.Set(Paused, notify);
    await inserting;
    if (player.Plays == plays + 1)
    {
        successes++;
        Console.WriteLine($"Pause delay {delay} ms (notify={notify}), Paused to Play {Stopwatch.GetElapsedTime(reported, player.LastPlayTick).TotalMilliseconds:F2} ms.");
    }
    else Console.WriteLine($"No Play after {delay} ms (notify={notify}).");
}
Check(successes == 4, "Rapid reinsertion lost playback while waiting for Pause.");
int priorPlays = player.Plays;
await Wear(1);
var delayedReturn = Wear(2);
await Task.Delay(100);
SpotifyRouting.OutputMatches = false;
player.Set(Paused);
await delayedReturn;
Check(player.Plays == priorPlays && timeline.Read(1)[0].Kind == ConnectionEvent.OutputChanged,
    "A changed output during a delayed Pause inherited Play.");
SpotifyRouting.OutputMatches = true;
player.Set(Playing);
await Wear(1);
player.Set(Changing);
await Wear(2);
player.Set(Paused);
Check(player.Plays == priorPlays && !worker.Media.HasPendingPause && timeline.Read(1)[0].Kind == ConnectionEvent.ResumeSkipped,
    "An unsettled Pause left a stale resume request.");
player.DelayPauseReport = false;

foreach (string change in new[] { "refresh", "output", "repeated refresh" })
{
    player.Set(Playing);
    int plays = player.Plays;
    await Wear(1);
    int checks = 0;
    SpotifyRouting.OnVerify = () =>
    {
        checks++;
        if (checks == 1 || change == "repeated refresh") player.ChangeSong("Song");
        if (change == "output") player.OnRead = () => SpotifyRouting.OutputMatches = false;
    };
    await Wear(2);
    SpotifyRouting.OnVerify = player.OnRead = null;
    SpotifyRouting.OutputMatches = true;
    var expected = change switch
    {
        "refresh" => ConnectionEvent.Resume,
        "output" => ConnectionEvent.OutputChanged,
        _ => ConnectionEvent.TrackChanged
    };
    Check(checks == 2 && player.Plays == plays + (change == "refresh" ? 1 : 0) && timeline.Read(1)[0].Kind == expected,
        $"Incorrect retry after {change} during route verification.");
}
Console.WriteLine("Passed late, silent and missing pauses, one metadata retry, changed output and repeated refreshes.");

// During detach ConnectionManager clears Session before awaiting DisposeAsync
// and raising Detached. Keep that gap open through the final route check.
player.Set(Playing);
await Wear(1);
priorPlays = player.Plays;
SpotifyRouting.OnVerify = () => connection.Session = null;
await Wear(2);
SpotifyRouting.OnVerify = null;
bool detachedPlay = player.Plays != priorPlays;
connection.Session = device;
connection.Detach();
connection.Attach(device);
await Wear(2);

// If the same reports arrive before Windows receives Pause, playback can
// continue uninterrupted. A preexisting manual pause stays paused.
foreach (var initialStatus in new[] { Playing, Paused })
{
    player.Set(initialStatus);
    int plays = player.Plays, priorPauses = player.Pauses;
    SpotifyRouting.OnCapture = () => { device.Report(0); device.Report(1); };
    await Wear(1);
    SpotifyRouting.OnCapture = null;
    if (initialStatus == Paused)
    {
        await Wear(0);
        await Wear(1);
    }
    await Wear(2);
    Check(player.Pauses == priorPauses && player.Plays == plays && player.PlaybackStatus == initialStatus,
        $"An uncommitted Pause disturbed {initialStatus} playback.");
}

// Deliver 1 -> 0 -> 1 synchronously inside Pause. The worker has no chance
// to process the empty-ear report separately from the returning bud.
int resumedCycles = 0;
foreach (string interruption in Enumerable.Repeat("none", 12).Concat(["manual", "other playback", "track", "unknown", "removed again"]))
{
    player.ChangeSong("Song");
    player.Set(Playing);
    int plays = player.Plays, priorPauses = player.Pauses;
    void DuringPause(Player source, Windows.Media.Control.PlaybackInfoChangedEventArgs args)
    {
        if (source.PlaybackStatus != Paused) return;
        device.Report(0);
        switch (interruption)
        {
            case "manual": worker.Media.ManualAction(); break;
            case "other playback": other.Set(Playing); other.Set(Paused); break;
            case "track": player.ChangeSong("Another song"); break;
            case "unknown": device.Report(-1); break;
        }
        device.Report(1);
        if (interruption == "removed again") device.Report(0);
    }
    player.PlaybackInfoChanged += DuringPause;
    await Wear(1);
    player.PlaybackInfoChanged -= DuringPause;
    Check(player.Pauses == priorPauses + 1, $"Duplicate or missing Pause during {interruption}.");
    if (interruption == "none" && player.Plays == plays + 1) resumedCycles++;
    if (interruption != "none") Check(player.Plays == plays, $"Rapid return resumed after {interruption}.");
    await Wear(2);
    Check(player.Plays <= plays + 1, "Second bud sent duplicate Play.");
}
Console.WriteLine($"Rapid single-bud returns resumed {resumedCycles}/12 times. Play while detaching: {detachedPlay}.");
Check(resumedCycles == 12 && !detachedPlay, "Rapid return was lost or detaching session resumed.");

// Windows accepts the first Pause but still reports Playing. While the worker
// is busy, the second bud comes out and then the user explicitly pauses.
player.ChangeSong("Song");
player.Set(Playing);
player.DelayPauseReport = true;
int beforeManual = player.Pauses;
priorPlays = player.Plays;
void PauseManually(ulong address, ConnectionEvent decision)
{
    if (decision != ConnectionEvent.Pause) return;
    worker.Media.Decision -= PauseManually;
    device.Report(0);
    worker.Media.ManualAction();
    device.Report(0); // Duplicate sensor report, not a new removal.
}
worker.Media.Decision += PauseManually;
await Wear(1);
player.Set(Paused);
player.DelayPauseReport = false;
await Wear(1);
await Wear(2);
Check(player.Plays == priorPlays && player.Pauses == beforeManual + 1 && Notice() is null,
    "A queued removal overrode a later manual pause on fast return.");
player.Set(Playing);
await Wear(1);
await Wear(2);
Check(player.Plays == priorPlays + 1 && player.Pauses == beforeManual + 2,
    "A later wear cycle was suppressed by an old manual action.");
Console.WriteLine("Passed manual pause after queued removal and a fresh wear cycle.");

// A Paused notification from the original Pause can predate a transient
// Changing state. Only the current state can confirm that the player settled.
foreach (string action in new[] { "settle", "manual", "different track", "reconnect" })
{
    player.Set(Playing);
    await Wear(1);
    Check(player.PlaybackStatus == Paused && Notice() is not null, "Missing initial Pause.");
    player.Set(Changing);
    int plays = player.Plays;
    var returning = Wear(2);
    await Task.Delay(100);
    switch (action)
    {
        case "manual": worker.Media.ManualAction(); break;
        case "different track": player.ChangeSong("Next"); break;
        case "reconnect": connection.Detach(); connection.Attach(device); device.Report(2); break;
    }
    player.Set(Paused);
    await returning;
    await worker.IdleAsync();
    Check(player.Plays == plays + (action == "settle" ? 1 : 0) && !worker.Media.HasPendingPause,
        $"Stale Pause notification caused incorrect resume after {action}.");
    player.ChangeSong("Song");
}
Console.WriteLine("Passed transient Changing after Pause, manual action, track change and reconnect.");

foreach (string action in new[] { "normal", "changed", "call", "sleep", "ear", "reroute", "other", "closed", "new capture", "wrong session", "stopped early" })
{
    var pair = new AapSession();
    pair.Report(2);
    var music = new Player("music");
    Manager.Instance.Show(music);
    SpotifyRouting.OutputMatches = true;
    bool current = true;
    using var test = new MicTestMusic(pair, () => current);
    bool paused = await test.PauseAsync(action == "wrong session" ? new Player("music") : music,
        () => action != "stopped early");
    Check(paused == (action is not ("wrong session" or "stopped early")), $"Incorrect sample Pause ({action})");
    switch (action)
    {
        case "changed": music.ChangeSong("Next"); break;
        case "call": pair.Call(true); pair.Call(false); break;
        case "sleep": pair.Sleep(true); pair.Sleep(false); break;
        case "ear": pair.Report(1); pair.Report(2); break;
        case "reroute": SpotifyRouting.OutputMatches = false; break;
        case "other": music.Set(Playing); music.Set(Paused); break;
        case "closed": current = false; break;
    }
    bool resumed = await test.RestoreAsync(() => action != "new capture");
    Check(resumed == (action == "normal") && music.Plays == (resumed ? 1 : 0), $"Incorrect sample resume ({action})");
    Check(!await test.RestoreAsync(() => true), "Stale microphone resume.");
}
Console.WriteLine("Mic test music returned only to the original worn pair, session, track and output.");

sealed class WrappedPlayer(nint identity) : Player("music"), WinRT.IWinRTObject
{
    public WinRT.IWinRTObject NativeObject => this;
    public nint ThisPtr => identity;
}
