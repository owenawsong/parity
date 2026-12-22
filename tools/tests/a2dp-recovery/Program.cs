using System.Buffers.Binary;
using WPods;
using WPods.Service;

const ushort handle = 0x42, signalLocal = 0x40, signalRemote = 0x60, mediaLocal = 0x41, mediaRemote = 0x61;
const ulong address = 0x020000000001;
const byte start = 7, suspend = 9, seid = 0x18;
var proxy = new HciProxy();
byte[] query = StereoRecovery.Query(1234, address);
Check(StereoRecovery.ReadQuery(query, out int request, out ulong pair) && request == 1234 && pair == address,
    "Stereo check request did not round-trip");
Check(!StereoRecovery.ReadQuery(query.AsSpan(1), out _, out _) &&
    !StereoRecovery.ReadQuery(StereoRecovery.Query(1234, 0), out _, out _) &&
    !StereoRecovery.ReadQuery(StereoRecovery.Query(1234, 1ul << 55), out _, out _), "Invalid pair accepted");
var example = new StereoRecovery(StereoStage.NoMedia, 3210, 1000);
Check(StereoRecovery.ReadResponse(example.Response(31), out int ticket, out var parsed) &&
    ticket == 31 && parsed == example, "Stereo check status did not round-trip");
Check(!StereoRecovery.ReadResponse(query, out _, out _) &&
    !StereoRecovery.ReadResponse(new StereoRecovery((StereoStage)245, 0, 0).Response(1), out _, out _) &&
    !StereoRecovery.ReadResponse(new StereoRecovery(StereoStage.Media, 250, 300).Response(1), out _, out _) &&
    !StereoRecovery.ReadResponse(new StereoRecovery(StereoStage.Media, 600001, 200).Response(1), out _, out _),
    "Invalid stereo result accepted");
var output = new System.Collections.Concurrent.ConcurrentQueue<Urb>();
var links = new List<(ulong, bool)>();
proxy.AclChanged += addr => links.Add((addr, proxy.AclUp(addr)));
proxy.SetSender(output.Enqueue);
proxy.FeedEvents([0x0e, 4, 1, 3, 0x0c, 0], complete: true);
Connect(handle, 1);
Connect(handle + 1, 2);
Check(links.SequenceEqual([(address, true), (address + 1, true)]), "Classic link notifications");
proxy.FeedEvents([0x3e, 4, 1, 0, 0x70, 0], true);
Check(links.Count == 2, "LE connection changed Classic presence");

var opened = await OpenAap(handle, address);
ushort aap = opened.Local;
var second = await OpenAap(handle + 1, address + 1);
ushort otherAap = second.Local;
// The peer refused a request. A late success plus a mismatched source on the next request must open nothing.
Out(1, Signal(2, 1, Words(0x19, 0x44)));
In(1, Signal(3, 1, Words(0x64, 0x44, 2, 0)));
In(1, Signal(3, 1, Words(0x64, 0x44, 0, 0)));
Out(1, Signal(2, 2, Words(0x19, signalLocal)));
In(1, Signal(3, 2, Words(0x64, 0x45, 0, 0)));
In(1, Signal(3, 2, Words(0, signalLocal, 1, 0)));
// The final response follows another command in a fragmented L2CAP PDU.
byte[] response = Frame(handle, 1, [.. Signal(10, 45, []), .. Signal(3, 2, Words(signalRemote, signalLocal, 0, 0))]);
DrainWindows();
var original = Fragments(response, 7);
foreach (var fragment in original)
{
    proxy.FeedAcl(fragment.AsSpan(0, 2));
    proxy.FeedAcl(fragment.AsSpan(2));
}
Check(DrainWindows().SequenceEqual(original.SelectMany(frame => frame)), "Combined Windows signaling changed fragment boundaries or content");
// The peer opens the media channel. Windows returns pending, then success in a combined, fragmented reply.
In(1, Signal(2, 3, Words(0x19, mediaRemote)));
Out(1, Signal(3, 3, Words(0, mediaRemote, 1, 0)));
foreach (var fragment in Fragments(Frame(handle, 1, [.. Signal(10, 6, []), .. Signal(3, 3, Words(mediaLocal, mediaRemote, 0, 0))]), 6))
    Check(proxy.ReserveOut(fragment, () => false), "Fragmented Windows signaling refused");

MicCycle();
Silent("No music");
Check(proxy.ReadStereoRecovery(address).Stage == StereoStage.Skipped, "No music was marked as media");
Out(signalRemote, [0x10, start, seid]);
MicCycle();
Silent("Unanswered Windows START");
In(signalLocal, [0x13, start, 0x31]);
MicCycle();
Silent("Rejected Windows START");
StartMusic();
MicCycle(handle + 1, otherAap);
Silent("Other pair's mic affected playback");

// The mic STOP request alone is insufficient. A real on->off report begins recovery for this pair.
Mic(true);
Check(proxy.Send(opened.Channel, [4, 0, 4, 0, 0x58, 0, 0, 0, 2]), "AAP STOP send failed");
Dequeue(0x6f);
Silent("Unconfirmed mic STOP");
Mic(false);
var hold = Own(suspend);
Mic(false);
Silent("Duplicate mic-off report");
// The Windows response with the same label but another signal is forwarded.
DrainWindows();
In(signalLocal, [(byte)(hold.Label | 2), start]);
Check(DrainWindows().AsSpan().SequenceEqual(Frame(handle, signalLocal, [(byte)(hold.Label | 2), start])), "Unrelated reply stolen");
Answer(hold, accepted: true);
var resume = Own(start);
Check(resume.Label != hold.Label, "SUSPEND and START shared a transaction");
// Synthetic analogue of the stock service's late SUSPEND rejection while START was pending.
// Neither the old label nor a different operation using the active label answers START.
var waiting = opened.Channel.Link.Avdtp!.Own;
Check(waiting != null, "No START pending after SUSPEND acceptance");
Check(proxy.ReadStereoRecovery(address).Stage == StereoStage.Pending, "Missing pending restart");
foreach (byte[] unrelated in new byte[][] {
    [(byte)(hold.Label | 3), suspend, seid, 0x31],
    [(byte)(resume.Label | 3), suspend, seid, 0x31],
    [(byte)(resume.Label | 3), start, seid + 4, 0x31]
})
{
    In(signalLocal, unrelated);
    Check(opened.Channel.Link.Avdtp!.Own == waiting, "Wrong rejection consumed pending START");
    Check(DrainWindows().SequenceEqual(Frame(handle, signalLocal, unrelated)), "Unrelated reply was swallowed");
    Silent("Unrelated reply injected another command");
}
Answer(resume, accepted: true);
Check(DrainWindows().Length == 0, "Private reply reached Windows");
Out(0x6f, [1, 2, 3]);
Out(mediaRemote, []);
Check(opened.Channel.Link.Avdtp!.AwaitingMedia != null, "Unrelated or empty packet counted as media");
Check(proxy.ReadStereoRecovery(address).Stage == StereoStage.Accepted, "Reply counted as audio");
Out(mediaRemote, [1, 2, 3]);
Check(opened.Channel.Link.Avdtp!.AwaitingMedia == null, "Missed first Windows media payload after accepted START");
Check(proxy.ReadStereoRecovery(address).Stage == StereoStage.Media && proxy.ReadStereoRecovery(address + 1) == default,
    "Transport report leaked across pairs");
Check(opened.Channel.Link.Avdtp.Snapshot(Environment.TickCount64 + StereoRecovery.LifetimeMs + 1) == default, "Stale restart retained");
Silent("Media observation queued a command");

// A START reply can cross a new capture. Preserve confirmed playback for its
// next stop, but don't credit media during capture to the previous recording.
MicCycle();
Answer(Own(suspend), accepted: true);
resume = Own(start);
Mic(true);
Answer(resume, accepted: true);
Out(mediaRemote, [1]);
Check(proxy.ReadStereoRecovery(address).Stage == StereoStage.Interrupted, "Late START credited media during capture");
Mic(false);
Answer(Own(suspend), accepted: true);
resume = Own(start);
Answer(resume, accepted: true);
Out(mediaRemote, [1]);
Check(proxy.ReadStereoRecovery(address).Stage == StereoStage.Media, "Next recording lost its own media check");

// Windows is already using 15 labels. We could send SUSPEND but have no distinct
// transaction for START. Leave playback alone and recover once the congestion clears.
for (int i = 0; i < 15; i++) Out(signalRemote, [(byte)(i << 4), 1]);
MicCycle();
Silent("Suspended music without a free label to restart it");
for (int i = 0; i < 15; i++) In(signalLocal, [(byte)((i << 4) | 2), 1]);
DrainWindows();
for (int i = 0; i < 20; i++)
{
    MicCycle();
    hold = Own(suspend);
    Check(hold.Label != resume.Label, "Consecutive recoveries reused a START label");
    Answer(hold, accepted: true);
    resume = Own(start);
    Check(hold.Label != resume.Label, "Label rotation failed after wrap");
    Answer(resume, accepted: true);
    Out(mediaRemote, [1]);
}

// Windows can run an unrelated query using the label we just chose. Before
// dispatch we can move aside. After dispatch, both replies remain distinguishable.
MicCycle();
var crowded = Dequeue(signalRemote);
byte reserved = crowded.Fragments![0][8];
for (int i = 0; i < 16; i++)
    if ((i << 4) != reserved) Out(signalRemote, [(byte)(i << 4), 1]);
Obsolete(crowded, "SUSPEND dispatched after a Windows query took the final spare label");
Check(proxy.ReadStereoRecovery(address).Stage == StereoStage.Interrupted, "Lost cancelled restart status");
for (int i = 0; i < 16; i++)
    if ((i << 4) != reserved) In(signalLocal, [(byte)((i << 4) | 2), 1]);
DrainWindows();
MicCycle();
var collision = Dequeue(signalRemote);
byte queryLabel = collision.Fragments![0][8];
Out(signalRemote, [queryLabel, 1]);
Obsolete(collision, "Queued SUSPEND reused a newly claimed Windows label");
hold = Own(suspend);
Check(hold.Label != queryLabel, "Replacement SUSPEND used Windows' active label");
In(signalLocal, [(byte)(queryLabel | 2), 1]);
Out(signalRemote, [hold.Label, 1]);
Answer(hold, accepted: true);
In(signalLocal, [(byte)(hold.Label | 2), 1]);
Answer(Own(start), accepted: true);
Check(DrainWindows().SequenceEqual(Frame(handle, signalLocal, [(byte)(queryLabel | 2), 1])
    .Concat(Frame(handle, signalLocal, [(byte)(hold.Label | 2), 1]))), "Unrelated Windows replies lost");

// A mic reopen can overtake the ACL worker. Never play out a stale SUSPEND, and retain
// knowledge that Windows was streaming if the old SUSPEND never reached the controller.
MicCycle();
var idleSuspend = Dequeue(signalRemote);
MicCycle();
Obsolete(idleSuspend, "Queued SUSPEND survived mic reopen");
hold = Own(suspend);
Mic(true);
Answer(hold, accepted: true);
Silent("START while mic reopened");
Mic(false);
resume = Own(start);
Mic(true);
Answer(resume, accepted: true);
Silent("START reply during new recording caused a second restart");
Mic(false);
hold = Own(suspend);
Answer(hold, accepted: true);
var idleStart = Dequeue(signalRemote);
MicCycle();
Obsolete(idleStart, "Old START survived mic reopen");
Answer(Own(start), accepted: true); // Already suspended: never SUSPEND a second time.
Silent("Unexpected second restart");

// When both on/off reports arrive before the first answer, finish the existing
// exchange just once. A peer-side pause during the wait must still take priority.
MicCycle();
hold = Own(suspend);
MicCycle();
Silent("Overlapping SUSPEND while previous request was still awaiting a reply");
Answer(hold, accepted: true);
Answer(Own(start), accepted: true);
Silent("Duplicate START after fast mic cycle");
MicCycle();
hold = Own(suspend);
Mic(true);
Answer(hold, accepted: true);
In(signalLocal, [0x50, suspend, seid]);
Mic(false);
Silent("Resumed after peer suspended while the mic was reopened");
StartMusic();

// Windows changes its mind while SUSPEND is in flight.
MicCycle();
hold = Own(suspend);
Out(signalRemote, [0x40, suspend, seid]);
Answer(hold, accepted: true);
Silent("Resumed during Windows pause");
In(signalLocal, [0x42, suspend]);
MicCycle();
Silent("Paused playback");

// Windows may reuse a private transaction label. Both SUSPEND requests went over the air.
// Deliver exactly one response to Windows and never continue the private recovery.
StartMusic();
MicCycle();
hold = Own(suspend);
DrainWindows();
Out(signalRemote, [hold.Label, suspend, seid]);
Answer(hold, accepted: true);
Answer(hold, accepted: false);
Check(DrainWindows().SequenceEqual(Frame(handle, signalLocal, [(byte)(hold.Label | 2), suspend])), "Duplicate colliding response reached Windows");
Silent("Colliding Windows pause caused a restart");

StartMusic();
MicCycle();
hold = Own(suspend);
Answer(hold, accepted: false);
Silent("Resumed on rejected SUSPEND");
MicCycle();
hold = Own(suspend);
In(signalLocal, [(byte)(hold.Label | 2), suspend, 0]); // ACCEPT must not have a payload.
MicCycle();
Silent("Malformed ACCEPT authorized a restart");
StartMusic();
MicCycle();
hold = Own(suspend);
Answer(hold, accepted: true);
Answer(Own(start), accepted: false);
MicCycle();
Silent("Rejected private START inferred playback");

// No reply at all. On an idle link the watchdog must clear the request without
// injecting a START. Reusing Windows' last label must not recycle our timed-out label.
StartMusic();
MicCycle();
hold = Own(suspend);
await Task.Delay(1100);
Check(opened.Channel.Link.Avdtp!.Own == null, "Unanswered SUSPEND still pending on idle link");
MicCycle();
Silent("Lost SUSPEND reply resumed playback");
StartMusic();
MicCycle();
var newHold = Own(suspend);
Check(hold.Label != newHold.Label, "Reused unanswered SUSPEND label");
DrainWindows();
Answer(hold, accepted: true);
Silent("Late SUSPEND reply matched newer request");
Check(DrainWindows().Length == 0, "Late SUSPEND reply reached Windows");
Answer(newHold, accepted: true);
resume = Own(start);
await Task.Delay(1100);
MicCycle();
Silent("Lost START reply inferred playback");
StartMusic();
MicCycle();
Answer(Own(suspend), accepted: true);
var newResume = Own(start);
Check(resume.Label != newResume.Label, "Reused unanswered START label");
DrainWindows();
Answer(resume, accepted: true);
Check(DrainWindows().Length == 0, "Late START reply reached Windows");
Answer(newResume, accepted: false);
MicCycle();
Silent("Late private START overrode rejection of newer START");

// Queue time and over-the-air reply time have independent budgets.
StartMusic();
MicCycle();
await Task.Delay(600);
hold = Own(suspend);
await Task.Delay(600);
Answer(hold, accepted: true);
Answer(Own(start), accepted: true);
MicCycle();
var expired = Dequeue(signalRemote);
await Task.Delay(1100);
Obsolete(expired, "Queued SUSPEND sent after its deadline");
MicCycle();
hold = Own(suspend);
Mic(true);
Answer(hold, accepted: true);
await Task.Delay(1100);
Mic(false);
Silent("Long mic session replayed old START");

// Neither an app START on its own nor an outdated off report should authorize
// resumption. The old AAP START itself is stale if STOP or a later capture overtakes it.
StartMusic();
MicCycle();
hold = Own(suspend);
var firstCapture = AppMic(true);
Answer(hold, accepted: true);
Silent("Resumed between app START and mic on");
AppMic(false);
var nextCapture = AppMic(true);
Obsolete(firstCapture, "Replayed old capture START after STOP and a new START");
Check(proxy.TryReserveOwn(nextCapture, out bool discarded) && !discarded, "Valid mic START lost");
Mic(true);
Mic(false);
Silent("Stale off report caused resumption with capture active");
Mic(true);
AppMic(false);
Silent("App STOP by itself authorized resumption");
Mic(false);
Answer(Own(start), accepted: true);

// Incoming call acceptance also needs to yield the mic to Windows. A queued
// capture must stay cancelled even after the controller reports setup failure.
proxy.FeedEvents([4, 10, 2, 0, 0, 0, 0, 2, 0, 0, 0, 2], true); // Incoming eSCO on the other pair.
Check(second.Channel.Link.CallAudio, "Second pair's incoming call was missed");
var preCall = AppMic(true);
Check(proxy.OnCommand([0x29, 4, 6, 1, 0, 0, 0, 0, 2]), "Incoming call ignored pending capture");
var stop = Dequeue(0x6f);
Check(stop.Fragments![0][16] == 2 && proxy.CallAudioHeld(), "Incoming call did not stop and settle mic");
Check(proxy.Send(opened.Channel, [4, 0, 4, 0, 0x58, 0, 0, 0, 9]), "Call-time START failed");
Silent("Accepted new mic START during call setup");
await Task.Delay(550);
Check(!proxy.CallAudioHeld(), "Call setup remained held after mic settled");
proxy.FeedEvents([0x0f, 4, 1, 1, 0x29, 4], true);
Check(!opened.Channel.Link.CallAudio && second.Channel.Link.CallAudio, "One refused call cleared another pair's pending call");
proxy.OnCommand([0x2a, 4, 7, 2, 0, 0, 0, 0, 2, 0x0f]);
Check(!second.Channel.Link.CallAudio, "Rejecting the second call did not release its mic");
Obsolete(preCall, "Call cancellation revived queued mic START");

StartMusic();
MicCycle();
hold = Own(suspend);
proxy.OnCommand([0x28, 4, 2, (byte)handle, 0]);
Answer(hold, accepted: true);
Silent("Call setup during recovery");
StartMusic();
MicCycle();
Silent("Mic stopped during call setup");
proxy.FeedEvents([0x0f, 4, 1, 1, 0x28, 4], true); // setup refused, call no longer pending.

// A quick STOP can arrive before the first mic-on report. A single retry is
// warranted only while the same recording still appears on. It cannot authorize START.
StartMusic();
DispatchMic(true);
DispatchMic(false);
Mic(true);
var retry = await NextStopRetry();
Check(proxy.TryReserveOwn(retry, out discarded) && !discarded, "Still-on mic lost its STOP retry");
await Task.Delay(600);
Silent("Unconfirmed mic release retried twice or started recovery");
Mic(false);
Answer(Own(suspend), accepted: true);
Answer(Own(start), accepted: true);

// A delayed retry must not stop a replacement recording, even after a second STOP.
DispatchMic(true);
Mic(true);
DispatchMic(false);
retry = await NextStopRetry();
DispatchMic(true);
DispatchMic(false);
Obsolete(retry, "Old mic STOP retry interrupted another capture");
Mic(false);
Answer(Own(suspend), accepted: true);
Answer(Own(start), accepted: true);
Mic(true); // A later report must not revive a STOP already acknowledged by this pair.
await Task.Delay(600);
Silent("Confirmed mic-off generated a redundant STOP");
Mic(false);
Answer(Own(suspend), accepted: true);
Answer(Own(start), accepted: true);

// An intervening call cancels even a retry that already reached the ACL queue.
DispatchMic(true);
Mic(true);
DispatchMic(false);
retry = await NextStopRetry();
Check(proxy.OnCommand([0x28, 4, 2, (byte)handle, 0]), "Unreleased mic did not hold call setup");
Check(Dequeue(0x6f).Fragments![0][16] == 2, "Call takeover did not send its own STOP");
Obsolete(retry, "Queued STOP retry survived call takeover");
Mic(false);
Silent("Call takeover allowed stereo recovery");
await Task.Delay(550);
Check(!proxy.CallAudioHeld(), "Call setup did not resume after confirmed mic-off");
proxy.FeedEvents([0x0f, 4, 0, 1, 0x28, 4], true);
proxy.FeedEvents([0x2c, 9, 0, 0x55, 0, 1, 0, 0, 0, 0, 2], true);
Check(opened.Channel.Link.CallAudio && proxy.CallAudioActive, "Accepted call lost its link");
proxy.FeedEvents([0x05, 4, 0, 0x55, 0, 0x13], true);
Check(!opened.Channel.Link.CallAudio && !proxy.CallAudioActive, "Ended call held the mic");
Silent("Call end replayed an old stereo restart");

StartMusic();
MicCycle();
hold = Own(suspend);
Answer(hold, accepted: true);
var queued = Dequeue(signalRemote);
Out(signalRemote, [0x50, suspend, seid]);
Check(!proxy.TryReserveOwn(queued, out bool obsolete) && obsolete, "Deferred START survived Windows pause");

// Closing media cancels a running recovery and a new media channel starts with unknown playback.
StartMusic();
MicCycle();
hold = Own(suspend);
In(1, Signal(6, 9, Words(mediaLocal, mediaRemote)));
Answer(hold, accepted: true);
Silent("Media disconnect resumed playback");
Out(1, Signal(2, 10, Words(0x19, mediaLocal)));
In(1, Signal(3, 10, Words(mediaRemote, mediaLocal, 0, 0)));
MicCycle();
Silent("Media reconnect inherited playback");
StartMusic();
MicCycle();
var pending = Dequeue(signalRemote);
DispatchMic(false); // Cleanup is still valid on the original link.
var cleanupStop = AppMic(false);
Mic(true, handle + 1, otherAap);
Check(proxy.OnCommand([0x28, 4, 2, (byte)(handle + 1), 0]), "Second pair did not hold call setup");
var callStop = Dequeue(0x6f);
proxy.FeedEvents([5, 4, 0, (byte)handle, 0, 0x13], true);
Connect(handle, 3); // Radio reused the old handle for a new address.
Obsolete(cleanupStop, "Deferred cleanup STOP survived handle reuse");
Check(!proxy.TryReserveOwn(pending, out obsolete) && obsolete, "Deferred command survived handle reuse");
Check(!proxy.AclUp(address) && proxy.AclUp(address + 2), "Reused handle kept old address connected");
proxy.OnCommand([3, 0x0c, 0]);
Obsolete(callStop, "Deferred call STOP survived controller reset");
Check(!proxy.AclUp(address + 1) && links.Contains((address + 1, false)) && links.Contains((address + 2, false)), "Classic reset notifications");
Console.WriteLine("Post-mic A2DP passed for confirmed playback, bounded STOP retry, rapid mic reopens, capture supersession, call handoff and isolation, lost/late replies, queue deadlines, signaling fragments, pauses, two pairs and handle reuse.");

void Connect(int h, byte peer)
{
    proxy.FeedEvents([3, 11, 0, (byte)h, 0, peer, 0, 0, 0, 0, 2, 1, 0], true);
    proxy.FeedEvents([8, 4, 0, (byte)h, 0, 1], true);
}
async Task<(AapChannel Channel, ushort Local)> OpenAap(int h, ulong addr)
{
    var opening = proxy.OpenAsync(addr, CancellationToken.None);
    var connect = Dequeue(1).Fragments![0];
    ushort local = BinaryPrimitives.ReadUInt16LittleEndian(connect.AsSpan(14));
    In(1, Signal(3, connect[9], Words(0x6f, local, 0, 0)), h);
    var config = Dequeue(1).Fragments![0];
    In(1, Signal(4, 0x27, Words(local, 0)), h);
    Dequeue(1);
    In(1, Signal(5, config[9], Words(local, 0, 0)), h);
    return ((await opening.WaitAsync(TimeSpan.FromSeconds(2))).Channel ?? throw new Exception("AAP did not open"), local);
}
void Mic(bool on, int h = handle, ushort local = 0) =>
    In(local == 0 ? aap : local, [4, 0, 4, 0, 14, 0, 0, 0, 0, 0, 0, 0, on ? (byte)0x20 : (byte)0], h);
void MicCycle(int h = handle, ushort local = 0) { Mic(true, h, local); Mic(false, h, local); }
Urb AppMic(bool on)
{
    Check(proxy.Send(opened.Channel, [4, 0, 4, 0, 0x58, 0, 0, 0, on ? (byte)9 : (byte)2]), "App mic command refused");
    return Dequeue(0x6f);
}
void DispatchMic(bool on) =>
    Check(proxy.TryReserveOwn(AppMic(on), out bool stale) && !stale, "Current mic command was discarded");
async Task<Urb> NextStopRetry()
{
    using var timeout = new CancellationTokenSource(2000);
    while (output.IsEmpty && !timeout.IsCancellationRequested) await Task.Delay(10);
    Check(!output.IsEmpty, "Ignored mic STOP was never retried");
    var command = Dequeue(0x6f);
    Check(command.Fragments![0][16] == 2, "Expected a STOP retry");
    return command;
}
void Obsolete(Urb urb, string reason) => Check(!proxy.TryReserveOwn(urb, out bool stale) && stale, reason);
void StartMusic() { Out(signalRemote, [0x20, start, seid]); In(signalLocal, [0x22, start]); }
void Out(ushort cid, byte[] data) => Check(proxy.ReserveOut(Frame(handle, cid, data), () => false), "Outbound ACL refused");
void In(ushort cid, byte[] data, int h = handle) => proxy.FeedAcl(Frame(h, cid, data));
void Silent(string why) => Check(output.Count == 0, why);
Urb Dequeue(ushort cid)
{
    Check(output.TryDequeue(out var urb) && urb.Fragments is { Length: 1 } f && BinaryPrimitives.ReadUInt16LittleEndian(f[0].AsSpan(6)) == cid,
        $"Expected service send on CID {cid:X4}");
    return urb!;
}
(byte Label, byte Signal) Own(byte signal)
{
    var urb = Dequeue(signalRemote);
    Check(urb.Seq == handle && proxy.TryReserveOwn(urb, out bool obsolete) && !obsolete, "Unexpected recovery destination or stale command");
    var bytes = urb.Fragments![0];
    Check(bytes.Length == 11 && bytes[9] == signal && bytes[10] == seid, "Wrong stream, SEID, or AVDTP operation");
    return (bytes[8], signal);
}
void Answer((byte Label, byte Signal) cmd, bool accepted) =>
    In(signalLocal, accepted ? [(byte)(cmd.Label | 2), cmd.Signal] : [(byte)(cmd.Label | 3), cmd.Signal, seid, 0x31]);
byte[] DrainWindows()
{
    var result = new List<byte>();
    byte[] buffer = new byte[512];
    int count;
    while ((count = proxy.Take(false, buffer, out _)) > 0) result.AddRange(buffer.AsSpan(0, count));
    return [.. result];
}
static byte[] Signal(byte code, byte id, byte[] data) => [code, id, .. Words(data.Length), .. data];
static byte[] Frame(int h, ushort cid, byte[] data) => [.. Words(h | 0x2000, data.Length + 4, data.Length, cid), .. data];
static byte[][] Fragments(byte[] frame, int first)
{
    var payload = frame[4..];
    return [[.. Words(handle | 0x2000, first), .. payload[..first]], [.. Words(handle | 0x1000, payload.Length - first), .. payload[first..]]];
}
static byte[] Words(params int[] words) => [.. words.SelectMany(w => new byte[] { (byte)w, (byte)(w >> 8) })];
static void Check(bool ok, string reason) { if (!ok) throw new Exception(reason); }
