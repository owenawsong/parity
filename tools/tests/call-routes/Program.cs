using WPods.Audio;
using WPods.Core;

if (args.Contains("--active-airpods-inputs"))
{
    // Read Windows session metadata only. Do not start a capture or print device IDs.
    var active = AudioEndpoints.ActiveMicrophones()
        .Where(input => input.Input.Contains("AirPods", StringComparison.OrdinalIgnoreCase)
            || input.Input.Contains("A2DP", StringComparison.OrdinalIgnoreCase))
        .Select(input => input.App).Distinct().ToArray();
    Console.WriteLine(active.Length == 0 ? "No matching active input sessions." :
        "Apps using an AirPods input: " + string.Join(", ", active));
    return;
}

static void Check(bool result, string message)
{
    if (!result) throw new InvalidOperationException(message);
}

Check(AudioEndpoints.CanSelectCallInput("pair", "pair", "usb", "pair", true), "An external call microphone was rejected.");
Check(AudioEndpoints.CanSelectCallInput("usb", "usb", "pair", "pair", false), "A valid return to the paired microphone failed.");
Check(!AudioEndpoints.CanSelectCallInput("webcam", "usb", "pair", "pair", false), "Stale undo replaced a new default.");
Check(!AudioEndpoints.CanSelectCallInput("pair", "pair", "unplugged", "pair", false), "An inactive input was accepted.");
Check(!AudioEndpoints.CanSelectCallInput("pair", "pair", "pair", "pair", true), "A no-op took ownership of the default.");

// Replay a call already in progress and one that starts while the OS is looking up the device.
var sessionEnd = new TaskCompletionSource();
int polls = 0, attempts = 0, applied = 0;
bool inCall = true;
await HandsFreeAttachPolicy.DisableWhenIdleAsync(sessionEnd.Task, () => true, () => inCall,
    isAllowed =>
    {
        attempts++;
        if (attempts == 1) inCall = true;
        if (!isAllowed()) return Task.FromResult(false);
        applied++;
        return Task.FromResult(true);
    }, interval =>
    {
        polls++;
        Check(interval.TotalSeconds == (polls == 1 ? 10 : 1), "Incorrect Hands-Free settle interval");
        if (polls >= 2) inCall = false;
        if (polls > 3) throw new InvalidOperationException("Hands-Free retry did not finish");
        return Task.CompletedTask;
    });
Check(polls == 3 && attempts == 2 && applied == 1, "Automatic Hands-Free disable interrupted a call or missed its end.");
foreach (bool detach in new[] { true, false })
{
    bool wanted = true;
    var end = new TaskCompletionSource();
    var wait = new TaskCompletionSource();
    var pending = HandsFreeAttachPolicy.DisableWhenIdleAsync(end.Task, () => wanted, () => false,
        _ => throw new InvalidOperationException("A stale attach changed Hands-Free"), _ => wait.Task);
    Check(!pending.IsCompleted, "Hands-Free did not wait for endpoint setup");
    if (detach) end.SetResult();
    else { wanted = false; wait.SetResult(); }
    await pending.WaitAsync(TimeSpan.FromSeconds(1));
}
Console.WriteLine("Automatic Hands-Free disable waited for endpoint setup, respected calls, detaches and preference changes.");

AudioEndpoints.SpotifyRoute = null;
Check(SpatialApp.FromKey("unknown") == null, "Unrecognized spatial player accepted.");
Check(SpatialApp.FromMediaSession("Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic") == "mediaPlayer", "Packaged Media Player metadata missing.");
Check(SpatialApp.FromMediaSession(@"C:\Apps\VLC\vlc.exe") == "vlc", "Classic VLC metadata missing.");
Check(SpatialApp.FromMediaSession("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify") == "spotify", "Packaged Spotify missing.");
Check(SpatialApp.FromMediaSession("Microsoft.ZuneMusic_somethingElse!Fake") == null, "Unrelated player metadata leaked.");
Check(SpatialApp.FromMediaSession("chrome.exe") == null, "Browser metadata leaked into a selected player's room.");
Check(SpatialApp.FromKey("windowsMix")?.IsWindowsMix == true && !SpatialApp.Supported.Any(a => a.IsWindowsMix), "Windows mix treated as a per-app route.");
Check(SpatialApp.FromMediaSession("AppleInc.AppleMusicWin_nzyj5cx40ttqa!App") == "appleMusic", "Apple Music metadata was lost.");
var players = SpatialApp.AppsFromSessions([
    new("", @"C:\Apps\Edge\msedge.exe", "USB speakers"),
    new("", @"c:\apps\Edge\MSEDGE.EXE", "Other speakers"),
    new("", @"D:\Portable\msedge.exe", "USB speakers"),
    new("AppleInc.AppleMusicWin_nzyj5cx40ttqa!App", @"C:\WindowsApps\AppleMusic.exe", "Headphones"),
    new("", @"C:\Windows\system32\svchost.exe", "Headphones"),
    new("", @"C:\Apps\Pairside.exe", "Headphones")
]);
var edges = players.Where(p => p.DisplayName == "Microsoft Edge").ToArray();
Check(edges.Length == 2 && edges[0].Key != edges[1].Key, "Browser processes were merged by name or duplicated by output.");
Check(players.Count(a => a.Key == "appleMusic") == 1 && players.All(a => a.ProcessName != "svchost" && a.ProcessName != "Pairside"), "Duplicate or excluded source offered.");
Check(SpatialApp.FromKey(edges[0].Key) == edges[0] && SpatialApp.FromKey(@"C:\Apps\Arbitrary.exe") == null, "Selection failed to enforce the source registry.");
Check(SpatialApp.RestoreDescriptor(edges[0].Key, edges[0].ProcessName, edges[0].Identity) == edges[0], "Restart lost the selected portable player.");
Check(SpatialApp.RestoreDescriptor(edges[0].Key, edges[0].ProcessName, edges[1].Identity) == null, "Recovery accepted another executable's identity.");
Console.WriteLine("Source discovery passed for packaged media, multi-process browsers, portable copies and system exclusions.");
uint external = (uint)Environment.ProcessId + 1;
Check(AudioEndpoints.IsExternalActiveSession(1, external), "An active external input was lost.");
Check(!AudioEndpoints.IsExternalActiveSession(0, external), "An idle app was presented as recording.");
Check(!AudioEndpoints.IsExternalActiveSession(2, external), "An expired session was presented as recording.");
Check(!AudioEndpoints.IsExternalActiveSession(1, (uint)Environment.ProcessId), "Parity listed its own test.");
Check(!AudioEndpoints.IsExternalActiveSession(1, 0), "A system session was identified as a call app.");
Check(AudioEndpoints.CaptureAppName(@"C:\Apps\ms-teams.exe", "") == "Microsoft Teams", "Unexpected call app label.");
Check(AudioEndpoints.CaptureAppName(@"C:\Apps\Audio Lab.exe", "") == "Audio Lab", "Executable path escaped into the UI.");
Check(AudioEndpoints.CaptureAppName("", "Example.App") == "Example.App", "Packaged app identity was lost.");
Console.WriteLine("Passed active, idle, expired, self and system session checks and capture app labels.");

const string sink = "spatial bridge", speakers = "desk speakers", buds = "pair output", hdmi = "HDMI";
string?[] roles = [sink, sink];
int writes = 0;
void Restore(string? originalConsole, string? originalMedia) =>
    SpotifyRouting.RestoreOwnedRoles(sink, originalConsole, originalMedia, r => roles[r],
        (r, value) => { writes++; roles[r] = value; });
Restore(null, null);
Check(roles.All(r => r == null) && writes == 2, "Call handoff did not return both player roles to follow Windows.");
roles = [sink, hdmi];
writes = 0;
Restore(speakers, buds);
Check(roles[0] == speakers && roles[1] == hdmi && writes == 1, "A changed media output was overwritten at handoff.");
roles = [hdmi, buds];
writes = 0;
Restore(speakers, buds);
Check(roles[0] == hdmi && roles[1] == buds && writes == 0, "Retry overwrote a later selection.");

Check(AudioEndpoints.ComparePlaybackChoice(speakers, buds, speakers) == AudioEndpoints.PlaybackChange.Pending, "Fresh selection was denied.");
Check(AudioEndpoints.ComparePlaybackChoice(speakers, buds, buds) == AudioEndpoints.PlaybackChange.Selected, "AirPods were already selected.");
Check(AudioEndpoints.ComparePlaybackChoice(speakers, buds, hdmi) == AudioEndpoints.PlaybackChange.Superseded, "Stale request overwrote a new media output.");
Check(AudioEndpoints.ComparePlaybackChoice(speakers, buds, null) == AudioEndpoints.PlaybackChange.Superseded, "Disconnected output was treated as the original.");
Check(AudioEndpoints.ComparePlaybackChoice(null, buds, null) == AudioEndpoints.PlaybackChange.Pending, "A call mic cannot be chosen when Windows has no call default.");
Check(AudioEndpoints.ComparePlaybackChoice(null, buds, speakers) == AudioEndpoints.PlaybackChange.Superseded, "A call mic choice would replace a newer valid default.");
int? Channels(string id) => id == buds ? 2 : id == "call" ? 1 : null;
Check(AudioEndpoints.SelectPairRenderEndpoint([buds, "call"], "call", Channels, false) == "call", "The user's default playback should remain selected for general audio.");
Check(AudioEndpoints.SelectPairRenderEndpoint([buds, "call"], "call", Channels, true) == buds, "Spatial playback chose a mono Hands-Free endpoint.");
Check(AudioEndpoints.SelectPairRenderEndpoint([buds, "call"], null, Channels, false) == buds, "The stereo endpoint was lost when Windows used another device.");
Check(AudioEndpoints.SelectPairRenderEndpoint([buds, "unknown"], null, Channels, true) == null, "An ambiguous endpoint was selected automatically.");
Check(AudioEndpoints.SelectPairRenderEndpoint(["call"], null, Channels, true) == null, "A mono-only device was offered spatial playback.");
Check(AudioEndpoints.SelectPairRenderEndpoint(["unknown"], "unknown", Channels, true) == null, "An unconfirmed format was treated as stereo.");
Check(AudioEndpoints.OutputSilence(true, 0f) == AudioEndpoints.PlaybackSilence.Muted, "Mute should explain a zero volume on a muted output.");
Check(AudioEndpoints.OutputSilence(false, 0f) == AudioEndpoints.PlaybackSilence.ZeroVolume, "Zero Windows master volume was lost.");
Check(AudioEndpoints.OutputSilence(false, .001f) == AudioEndpoints.PlaybackSilence.None, "Quiet playback was mistaken for silence.");
Console.WriteLine("Passed call handoff, per-role recovery, repeated restoration, and post-call output reselection.");

var music = new AudioEndpoints.MediaPlayerRoute("Spotify", true, false);
var browser = new AudioEndpoints.MediaPlayerRoute("msedge", true, false);
AudioEndpoints.PlayerStream[] split = [new("", @"C:\Apps\Spotify.exe", true, true), new("", @"C:\Apps\msedge.exe", false, true)];
Check(AudioEndpoints.SelectPairPlayer(split, [browser, music], true) == 1, "A gesture selected a player on different speakers.");
Check(AudioEndpoints.SelectPairPlayer(split, [music, music with { Playing = false, Paused = true }], true) == -1,
    "Two player sessions with the same app identity were treated as one.");
var paused = music with { Playing = false, Paused = true };
AudioEndpoints.PlayerStream[] parked = [split[0] with { Active = false }, split[1]];
Check(AudioEndpoints.SelectPairPlayer(parked, [paused, browser], false) == -1 &&
    AudioEndpoints.SelectPairPlayer(parked, [paused, browser], true) == 0, "Paused playback was selected for the wrong action.");
Check(AudioEndpoints.SelectPairPlayer([split[0], split[1] with { OnPair = true }], [music, browser], true) == -1,
    "A gesture targeted one of two streams playing through the AirPods.");
Check(AudioEndpoints.SelectPairPlayer([split[0], split[0] with { OnPair = false }], [music], true) == -1,
    "A player with conflicting active outputs was treated as safe to control.");
Console.WriteLine("Passed player routing for head gestures and in-ear playback, including ambiguous and paused sessions.");

var track = new AudioEndpoints.EarTrack("Song", "Artist", "Album", 4);
Check(AudioEndpoints.SameEarTrack(track, track with { }, false, true),
    "A Windows metadata refresh or rewrapped session prevented resuming the same track.");
Check(!AudioEndpoints.SameEarTrack(track, track with { Title = "Next song" }, true, true) &&
    !AudioEndpoints.SameEarTrack(null, null, false, false) &&
    !AudioEndpoints.SameEarTrack(null, null, true, true),
    "Playback could resume on a changed or unidentifiable track.");
Check(AudioEndpoints.CanResumePairPlayer([], "Spotify", originalOutputStillMatches: true),
    "A player that released its paused audio stream could not resume on its verified output.");
Check(AudioEndpoints.CanResumePairPlayer([split[0] with { OnPair = false, Active = false }], "Spotify", true),
    "A dormant session on a previous speaker blocked the currently verified AirPods route.");
Check(!AudioEndpoints.CanResumePairPlayer([], "Spotify", originalOutputStillMatches: null) &&
    !AudioEndpoints.CanResumePairPlayer(parked, "Spotify", originalOutputStillMatches: false) &&
    !AudioEndpoints.CanResumePairPlayer([split[0] with { OnPair = false }], "Spotify", originalOutputStillMatches: true),
    "An unknown or conflicting output qualified for resuming.");
const string airpodsInterface = @"\\?\SWD#MMDEVAPI#airpods#{e6327cad-dcec-4949-ae8a-991e976a79d2}";
var originalEarRoles = new SpotifyRouting.EarOutputRoles("speakers", airpodsInterface);
Check(originalEarRoles.Uses("airpods") && originalEarRoles.Matches(new("speakers", airpodsInterface)) &&
    !originalEarRoles.Matches(new("speakers", "different")) && !originalEarRoles.Matches(new(null, airpodsInterface)) &&
    !new SpotifyRouting.EarOutputRoles("speakers", "different").Uses("airpods"),
    "Resume fallback lost a valid split setup or ignored a later output change.");
Console.WriteLine("Earbud resume passed refreshed metadata, expired audio streams, and changed tracks or outputs.");

Check(AudioEndpoints.FollowPlayer([split[0]], [music, browser with { Playing = false }]) == ("Spotify", false),
    "The single identified player on AirPods did not qualify.");
Check(AudioEndpoints.FollowPlayer([split[0]], [paused]) == (null, false), "A paused app qualified for automatic switching.");
Check(AudioEndpoints.FollowPlayer([split[0] with { OnPair = false }], [music]) == (null, false),
    "An app on the wrong endpoint qualified for automatic switching.");
Check(AudioEndpoints.FollowPlayer([split[0]], [music, browser]) == (null, true),
    "An unidentified competing player was ignored.");
Check(AudioEndpoints.FollowPlayer([split[0]], [music, paused]) == (null, true),
    "Two media sessions with one app identity were treated as a single source.");
Check(AudioEndpoints.FollowPlayer(split, [music]) == (null, true),
    "An active audio stream without a media session was ignored.");

var follow = new PlaybackFollowChoice();
Check(!follow.ShouldApply("spotify", 0) && !follow.ShouldApply("spotify", 1000) && follow.ShouldApply("spotify", 2000),
    "A profile was applied without stable playback.");
Check(!follow.ShouldApply(null, 4000) && !follow.ShouldApply("spotify", 6000) && !follow.ShouldApply("spotify", 8000),
    "A transient gap caused a repeat route change.");
Check(!follow.ShouldApply("appleMusic", 9000) && !follow.ShouldApply("spotify", 9400) &&
    !follow.ShouldApply("spotify", 11400), "A brief competing app made the previous route restart.");
Check(!follow.ShouldApply("appleMusic", 12000) && follow.ShouldApply("appleMusic", 14000),
    "A newly stable source did not trigger a change.");
follow.Reset();
Check(!follow.ShouldApply("appleMusic", 15000) && follow.ShouldApply("appleMusic", 17000),
    "An explicit resume did not permit reapplying the current source.");
Check(!follow.Reset("spotify") && !follow.ShouldApply("appleMusic", 19000),
    "A late exit for a different player restarted the active source.");
Check(follow.Reset("appleMusic") && !follow.Reset("appleMusic"),
    "The current player's exit must release its previous attempt exactly once.");
Check(!follow.ShouldApply("appleMusic", 20000) && !follow.ShouldApply("appleMusic", 21000) &&
    follow.ShouldApply("appleMusic", 22000) && !follow.ShouldApply("appleMusic", 24000),
    "A relaunched player must reapply once after fresh stable observations.");
Check(!follow.ShouldApply(null, 26000) && !follow.ShouldApply("appleMusic", 50000) &&
    !follow.ShouldApply("appleMusic", 52000), "Silence alone retried an existing route.");
follow.Reset();
Check(!follow.ShouldApply("spotify", 54000) && !follow.Reset("appleMusic") && follow.ShouldApply("spotify", 56000),
    "An obsolete exit interrupted a new playback choice.");
Console.WriteLine("Passed automatic playback matching, conflict handling, debounce and player relaunch.");
var inheritedOutput = new SpotifyRouting.Saved("sink", null, null);
Check(SpotifyRouting.UsesPairOutput("pair", "PAIR", inheritedOutput), "An unchanged AirPods default was rejected.");
Check(!SpotifyRouting.UsesPairOutput("pair", "speakers", inheritedOutput),
    "Automatic routing tried to take over after the default output changed.");
Check(!SpotifyRouting.UsesPairOutput("pair", "pair", inheritedOutput with { Console = "explicit-speakers" }),
    "Automatic routing tried to override an explicit app output.");

if (args.Contains("--windows-routes"))
{
    var routes = AudioEndpoints.ReadDefaults();
    var apps = AudioEndpoints.ActiveMicrophones();
    Check(apps.Distinct().Count() == apps.Length, "Duplicate app and endpoint pair.");
    Check(apps.All(a => a.App.Length > 0 && a.Endpoint.Length > 0 && a.Input.Length > 0), "Incomplete active route.");
    Console.WriteLine($"Windows endpoint metadata: media output={routes.Output != null}, call output={routes.CommunicationsOutput != null}, call input={routes.CommunicationsInput != null}, active app/input pairs={apps.Length}.");
    var discovered = SpatialApp.DiscoverPlaybackApps();
    Console.WriteLine("Windows spatial playback choices: " + string.Join(", ", discovered.Select(s => s.DisplayName)));
}

if (args.Contains("--spatial-policy"))
{
    // Touch only this test executable's per-app Windows mixer settings.
    var app = new SpatialApp("parity-route-regression", "CallRoutes");
    var output = AudioEndpoints.ReadDefaults().Output ?? throw new Exception("No playback device.");
    int pid = Environment.ProcessId;
    try
    {
        SpotifyRouting.Apply(app, pid, output.Id);
        Check(SpotifyRouting.Owns(pid, output.Id) && SpotifyRouting.Pending(app), "Windows did not apply the selected output.");
        try
        {
            SpotifyRouting.Restore(app, -1);
            throw new Exception("A different process cleared the recovery journal.");
        }
        catch (IOException) { }
        Check(SpotifyRouting.Pending(app), "Wrong identity discarded the recovery journal.");
        Check(SpotifyRouting.RestoreAvailable(app), "Recovery failed to find the original app.");
    }
    finally { SpotifyRouting.Restore(app, pid); }
    Check(!SpotifyRouting.Pending(app), "Route recovery is incomplete.");
    Console.WriteLine("Windows confirmed both per-app output roles and their restoration on the isolated test executable.");
}
