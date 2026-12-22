using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.ComponentModel;
using WPods.Service;

const ulong address = 0x020000000001;
const ushort handle = 0x42, aapRemote = 0x61, attRemote = 0x62;
byte[] confirmedType = Convert.FromHexString("0502180090534D74AF9E0394DB45ABF7C11C62D5");
var proxy = new HciProxy();
using var outbound = new BlockingCollection<byte[]>();
proxy.SetSender(urb =>
{
    Check(urb.Internal && urb.Seq == handle && urb.Fragments is { Length: 1 }, "Unexpected controller transfer");
    outbound.Add(urb.Fragments![0]);
});
proxy.FeedEvents([0x0e, 4, 1, 3, 0x0c, 0], complete: true);  // HCI_Reset complete
Connect(peer: 1);
await Win32Refusal(proxy.ReadTransparencyAsync(address, CancellationToken.None), Protocol.ErrorNotConnected);
Task<(int Error, AapChannel? Channel)> opening = proxy.OpenAsync(address, CancellationToken.None);
Check(outbound.Count == 0, "A channel was opened before encryption");
proxy.FeedEvents([8, 4, 0, (byte)handle, 0, 1], complete: true);
ushort aapLocal = ConfigureChannel(0x1001, aapRemote);
var opened = await opening.WaitAsync(TimeSpan.FromSeconds(2));
var aap = opened.Channel ?? throw new Exception($"AAP open failed with {opened.Error}");

var read = proxy.ReadTransparencyAsync(address, CancellationToken.None);
await Win32Refusal(proxy.ReadTransparencyAsync(address, CancellationToken.None), Protocol.ErrorBusy);
ushort attLocal = ConfigureChannel(0x001f, attRemote);
Check(attLocal != aapLocal, "ATT reused the AAP CID");
Check(Take(attRemote).AsSpan().SequenceEqual(new byte[] { 0x0a, 0x18, 0 }), "Unexpected ATT request");
CheckAap(1);

// A normal Windows channel on the same link stays visible to Windows.
byte[] windows = Frame(0x40, [1, 2, 3, 4]);
proxy.FeedAcl(windows);
var received = new byte[256];
int count = proxy.Take(events: false, received, out _);
Check(received.AsSpan(0, count).SequenceEqual(windows), "Windows lost a packet or received private channel traffic");

var profile = new byte[104];
BinaryPrimitives.WriteSingleLittleEndian(profile, 1f);
BinaryPrimitives.WriteSingleLittleEndian(profile.AsSpan(9 * 4), .375f);
BinaryPrimitives.WriteSingleLittleEndian(profile.AsSpan(25 * 4), .625f);
// Split one ATT Read Response across HCI ACL fragments and USB transfers.
byte[] response = Frame(attLocal, [0x0b, .. profile]);
const int split = 29;
byte[] first = response[..split];
BinaryPrimitives.WriteUInt16LittleEndian(first.AsSpan(2), split - 4);
proxy.FeedAcl(first.AsSpan(0, 3));
proxy.FeedAcl(first.AsSpan(3));
Check(!read.IsCompleted, "A partial ATT response completed the read");
proxy.FeedAcl([.. Word(handle | 0x1000), .. Word(response.Length - split), .. response[split..]]);
var close = TakeSignal(6);
Check(close.Data.AsSpan().SequenceEqual(Words(attRemote, attLocal)), "The hearing read disconnected the wrong channel");
proxy.FeedAcl(Frame(attLocal, [0x1b, 0x18, 0, 1]));
Check(proxy.Take(false, received, out _) == 0, "Private ATT data leaked while waiting for the disconnect acknowledgement");
Signal(6, 0x34, Words(attLocal, attRemote));  // Crossed peer disconnect
var crossed = TakeSignal(7);
Check(crossed.Id == 0x34 && crossed.Data.AsSpan().SequenceEqual(Words(attLocal, attRemote)), "Crossed disconnect was lost");
var beforeAck = proxy.ReadTransparencyAsync(address, CancellationToken.None);
var newConnect = TakeSignal(2);
Signal(3, newConnect.Id, Words(attRemote, U16(newConnect.Data, 2), 0, 0));
await Win32Refusal(beforeAck, Protocol.ErrorRefused);
Check(outbound.Count == 0, "Reused the remote CID of a channel that was still disconnecting");
// The identifiers cycle through a reserved 64-entry range even if one disconnect is delayed.
for (int i = 0; i < 65; i++)
{
    var pendingRead = proxy.ReadTransparencyAsync(address, CancellationToken.None);
    var connect = TakeSignal(2);
    Check(connect.Id != close.Id, "Wrapped signaling identifier overwrote the pending disconnect");
    Signal(3, connect.Id, Words(0, U16(connect.Data, 2), 2, 0));
    await Win32Refusal(pendingRead, Protocol.ErrorRefused);
}
proxy.FeedAcl(Frame(attLocal, [0x1b, 0x18, 0, 1]));
Check(proxy.Take(false, received, out _) == 0, "ATT lost ownership while the disconnect was pending");
Signal(7, close.Id, close.Data);
var raw = await read.WaitAsync(TimeSpan.FromSeconds(2));
Check(raw.AsSpan().SequenceEqual(profile), "The returned profile differs from the peer's bytes");
CheckAap(2);
Check(proxy.Take(false, received, out _) == 0, "Private traffic reached Windows after reading");

// The peer can refuse the optional Classic ATT service while AAP remains open.
read = proxy.ReadTransparencyAsync(address, CancellationToken.None);
var retry = TakeSignal(2);
Check(U16(retry.Data) == 0x001f, "Retry used the wrong service");
Signal(3, retry.Id, Words(0, U16(retry.Data, 2), 2, 0));
await Win32Refusal(read, Protocol.ErrorRefused);
CheckAap(3);

// An unrelated attribute can return 100 bytes of structurally valid profile data.
// Neither that data nor an absent handle permits a production value read.
byte[] unrelatedType = [.. confirmedType];
unrelatedType[^1] ^= 1;
foreach (byte[] identification in new byte[][] {
    unrelatedType,
    [0x01, 0x04, 0x18, 0, 0x0a],              // attribute not found
    [0x05, 1, 0x18, 0, 0, 0x28],              // different, 16-bit attribute type
    [0x05, 2, 0x19, 0, .. confirmedType[4..]], // correct UUID at the wrong handle
    [.. confirmedType, 0],                     // extra entry bytes outside the single-handle range
})
{
    read = proxy.ReadTransparencyAsync(address, CancellationToken.None);
    attLocal = ConfigureChannel(0x001f, attRemote, confirmIdentity: false);
    ExpectFindInformation(attRemote);
    proxy.FeedAcl(Frame(attLocal, identification));
    proxy.FeedAcl(Frame(attLocal, [0x0b, .. new byte[100]]));
    close = TakeSignal(6);  // Any value read would appear here first.
    Signal(7, close.Id, close.Data);
    await Refused(read);
    CheckAap(3);
}

// A successful connection response still needs a dynamic, unused remote CID.
foreach (ushort unavailable in new ushort[] { 0, 0x1f, aapRemote })
{
    read = proxy.ReadTransparencyAsync(address, CancellationToken.None);
    var connect = TakeSignal(2);
    Signal(3, connect.Id, Words(unavailable, U16(connect.Data, 2), 0, 0));
    await Win32Refusal(read, Protocol.ErrorRefused);
    Check(outbound.Count == 0, "Invalid hearing CID was configured or disconnected");
    CheckAap(3);
}

// Even a successful configuration response must describe one complete Basic Mode channel.
foreach (var configSuffix in new byte[][] {
    [.. Words(1, 0)],                           // continuation flag
    [.. Words(0, 0), 4, 9, 3, 0, 0, 0, 0, 0, 0, 0, 0], // enhanced retransmission mode
    [.. Words(0, 0), 1, 2, 240, 0],            // larger receive MTU than advertised
})
{
    read = proxy.ReadTransparencyAsync(address, CancellationToken.None);
    var connect = TakeSignal(2);
    ushort local = U16(connect.Data, 2);
    Signal(3, connect.Id, Words(attRemote, local, 0, 0));
    var config = TakeSignal(4);
    Signal(5, config.Id, [.. Word(local), .. configSuffix]);
    close = TakeSignal(6);
    Check(close.Data.AsSpan().SequenceEqual(Words(attRemote, local)), "Configuration failure interrupted another channel");
    Signal(7, close.Id, close.Data);
    await Win32Refusal(read, Protocol.ErrorRefused);
    CheckAap(3);
}

// A mandatory reconfiguration can arrive after a read started.
read = proxy.ReadTransparencyAsync(address, CancellationToken.None);
attLocal = ConfigureChannel(0x001f, attRemote);
Take(attRemote);
// A repeated Basic-mode configuration preserves the current MTU when omitted.
Signal(4, 0x26, [.. Words(attLocal, 0), 4, 9, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xc0, 1, 0]);
var repeated = TakeSignal(5);
Check(repeated.Id == 0x26 && U16(repeated.Data, 4) == 0, "A compatible Basic-mode reconfiguration was rejected");
Signal(4, 0x27, [.. Words(attLocal, 0), 0x40, 1, 0]); // unknown mandatory option
var rejected = TakeSignal(5);
Check(rejected.Id == 0x27 && U16(rejected.Data, 4) != 0, "Unsupported reconfiguration reported success");
close = TakeSignal(6);
Signal(7, close.Id, close.Data);
await Refused(read);
CheckAap(3);

// The peer can close ATT during the pending read without ending AAP.
read = proxy.ReadTransparencyAsync(address, CancellationToken.None);
attLocal = ConfigureChannel(0x001f, attRemote);
Check(Take(attRemote).AsSpan().SequenceEqual(new byte[] { 0x0a, 0x18, 0 }), "Read missing after reconnect");
Signal(6, 0x35, Words(attLocal, attRemote));
var closed = TakeSignal(7);
Check(closed.Id == 0x35 && closed.Data.AsSpan().SequenceEqual(Words(attLocal, attRemote)), "Wrong disconnect response");
await Refused(read);
CheckAap(4);

// A delayed success for a cancelled request still names the abandoned ATT CID.
using (var cancel = new CancellationTokenSource())
{
    read = proxy.ReadTransparencyAsync(address, cancel.Token);
    var abandoned = TakeSignal(2);
    ushort abandonedLocal = U16(abandoned.Data, 2);
    cancel.Cancel();
    try { await read.WaitAsync(TimeSpan.FromSeconds(2)); throw new Exception("Cancelled profile read succeeded"); }
    catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
    Signal(3, abandoned.Id, Words(attRemote, abandonedLocal, 0, 0));
    close = TakeSignal(6);
    Check(close.Data.AsSpan().SequenceEqual(Words(attRemote, abandonedLocal)), "Late success disconnected the wrong channel");
    Signal(7, close.Id, close.Data);
    CheckAap(5);
}
proxy.FeedEvents([8, 4, 0, (byte)handle, 0, 0], complete: true);
await Win32Refusal(proxy.ReadTransparencyAsync(address, CancellationToken.None), Protocol.ErrorNotConnected);  // AAP open, encryption off

// Losing the physical ACL ends both clients, with no send to the lost handle.
proxy.FeedEvents([8, 4, 0, (byte)handle, 0, 1], complete: true);
read = proxy.ReadTransparencyAsync(address, CancellationToken.None);
ConfigureChannel(0x001f, attRemote);
Check(Take(attRemote)[0] == 0x0a, "Missing read before link loss");
proxy.FeedEvents([5, 4, 0, (byte)handle, 0, 0x13], complete: true);
await Refused(read);
Check(aap.Messages.TryTake(out var ended) && ended.Length == 5 && ended[0] == Protocol.AapEnded &&
    BinaryPrimitives.ReadInt32LittleEndian(ended.AsSpan(1)) == Protocol.ErrorNotConnected,
    "Physical link loss did not end the AAP client");

Connect(peer: 2);  // No cached AAP service for this other device
proxy.FeedEvents([8, 4, 0, (byte)handle, 0, 1], complete: true);
await Win32Refusal(proxy.ReadTransparencyAsync(address + 1, CancellationToken.None), Protocol.ErrorNotConnected);
proxy.FeedEvents([5, 4, 0, (byte)handle, 0, 0x13], complete: true);

// An encrypted, SDP-identified pair can serve a fresh profile with the UI closed.
// Its smaller receive MTU must carry through to the ATT Read Blob offsets.
Connect(peer: 1);
proxy.FeedEvents([8, 4, 0, (byte)handle, 0, 1], complete: true);
read = proxy.ReadTransparencyAsync(address, CancellationToken.None);
attLocal = ConfigureChannel(0x001f, attRemote, peerMtu: 48);
Check(Take(attRemote).AsSpan().SequenceEqual(new byte[] { 0x0a, 0x18, 0 }), "Missing standalone profile read");
opening = proxy.OpenAsync(address, CancellationToken.None);
var collidingAap = TakeSignal(2);
Signal(3, collidingAap.Id, Words(attRemote, U16(collidingAap.Data, 2), 0, 0));
opened = await opening.WaitAsync(TimeSpan.FromSeconds(2));
Check(opened.Error == Protocol.ErrorRefused && opened.Channel == null && outbound.Count == 0,
    "A colliding AAP opening changed the active hearing bearer");
proxy.FeedAcl(Frame(attLocal, [0x0b, .. profile[..47]]));
for (int offset = 47; offset < profile.Length; offset += 47)
{
    byte[] expected = [0x0c, .. Words(0x18, offset)];
    Check(Take(attRemote).AsSpan().SequenceEqual(expected), $"Missing Read Blob at offset {offset}");
    proxy.FeedAcl(Frame(attLocal, [0x0d, .. profile[offset..Math.Min(offset + 47, profile.Length)]]));
}
close = TakeSignal(6);
Signal(7, close.Id, close.Data);
Check((await read.WaitAsync(TimeSpan.FromSeconds(2))).AsSpan().SequenceEqual(profile), "Reading without AAP lost the profile");
Check(outbound.Count == 0 && proxy.Take(false, received, out _) == 0, "Unexpected outbound or forwarded private traffic");
Console.WriteLine("Encrypted Classic ATT profile read, channel refusal, Windows traffic and AAP coexistence passed.");

ushort ConfigureChannel(ushort psm, ushort remote, ushort peerMtu = 128, bool confirmIdentity = true)
{
    var connect = TakeSignal(2);
    Check(connect.Data.Length == 4 && U16(connect.Data) == psm, $"Expected L2CAP connection to PSM {psm:X4}");
    ushort local = U16(connect.Data, 2);
    Signal(3, connect.Id, Words(remote, local, 0, 0));
    var config = TakeSignal(4);
    Check(config.Data.Length == 8 && U16(config.Data) == remote && config.Data[4] == 1 && config.Data[5] == 2,
        "L2CAP configuration omitted the MTU option");
    if (psm == 0x001f) Check(U16(config.Data, 6) == 128, "Unexpected Classic ATT receive MTU");
    Signal(4, 0x21, [.. Words(local, 0), 1, 2, .. Word(peerMtu)]);
    var answer = TakeSignal(5);
    Check(answer.Id == 0x21 && answer.Data.AsSpan(0, 6).SequenceEqual(Words(remote, 0, 0)),
        "Peer's L2CAP configuration did not receive success on the requested channel");
    byte[] confirmed = Words(local, 0, 0);
    if (psm == 0x001f) confirmed = [.. confirmed, 4, 9, 0, 0, 0, 0, 0, 0, 0, 0, 0];
    Signal(5, config.Id, confirmed);
    if (psm == 0x001f && confirmIdentity)
    {
        ExpectFindInformation(remote);
        proxy.FeedAcl(Frame(local, confirmedType));
    }
    return local;
}

void ExpectFindInformation(ushort remote)
{
    byte[] expected = [0x04, 0x18, 0, 0x18, 0];
    Check(Take(remote).AsSpan().SequenceEqual(expected), "Expected Find Information restricted to handle 0x0018");
}

void CheckAap(byte marker)
{
    byte[] data = [4, 0, 4, 0, 9, 0, marker];
    Check(proxy.Send(aap, data) && Take(aapRemote).AsSpan().SequenceEqual(data), "AAP send lost its channel");
    proxy.FeedAcl(Frame(aapLocal, data));
    byte[] expected = [Protocol.AapData, .. data];
    Check(aap.Messages.TryTake(out var message) && message.AsSpan().SequenceEqual(expected),
        "AAP receive lost its channel");
}

byte[] Take(ushort cid)
{
    if (!outbound.TryTake(out var packet, 1500)) throw new Exception($"No outbound packet for CID {cid:X4}");
    Check(U16(packet) == handle && U16(packet, 2) == packet.Length - 4 &&
        U16(packet, 4) == packet.Length - 8 && U16(packet, 6) == cid, $"Invalid ACL or unexpected CID (wanted {cid:X4})");
    return packet[8..];
}

(byte Id, byte[] Data) TakeSignal(byte code)
{
    var packet = Take(1);
    Check(packet[0] == code && U16(packet, 2) == packet.Length - 4, $"Expected L2CAP signal {code:X2}");
    return (packet[1], packet[4..]);
}

void Signal(byte code, byte id, byte[] data) => proxy.FeedAcl(Frame(1, [code, id, .. Word(data.Length), .. data]));
void Connect(byte peer) => proxy.FeedEvents([3, 11, 0, (byte)handle, 0, peer, 0, 0, 0, 0, 2, 1, 0], complete: true);
byte[] Frame(ushort cid, byte[] data) => [.. Words(handle | 0x2000, 4 + data.Length, data.Length, cid), .. data];
static ushort U16(byte[] data, int offset = 0) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset));
static byte[] Word(int value) => [(byte)value, (byte)(value >> 8)];
static byte[] Words(params int[] values) => values.SelectMany(Word).ToArray();
static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
static async Task Win32Refusal(Task<byte[]> read, int expected)
{
    try { await read.WaitAsync(TimeSpan.FromSeconds(2)); }
    catch (Win32Exception error) when (error.NativeErrorCode == expected) { return; }
    throw new Exception($"Expected hearing read to fail with Win32 code {expected}");
}
static async Task Refused(Task<byte[]> read)
{
    try { await read.WaitAsync(TimeSpan.FromSeconds(2)); }
    catch (Exception error) when (error is IOException or System.Threading.Channels.ChannelClosedException) { return; }
    throw new Exception("Unavailable hearing channel unexpectedly returned a profile");
}
