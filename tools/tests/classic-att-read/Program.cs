using System.Buffers.Binary;
using WPods.Service;

byte[] older = BuildProfile(100);
byte[] newer = BuildProfile(104);
byte[] read = [0x0A, 0x18, 0x00];
await CheckReadAsync(672, older, [read], [Reply(0x0B, older)]);
await CheckReadAsync(128, newer, [read], [Reply(0x0B, newer)]);
await CheckReadAsync(48, newer, [read, Blob(47), Blob(94)],
    [Reply(0x0B, newer.AsSpan(0, 47)), [0x1B, 0x18, 0x00, 0xFF],
        Reply(0x0D, newer.AsSpan(47, 47)), Reply(0x0D, newer.AsSpan(94))]);
await CheckReadAsync(105, newer, [read, Blob(104)], [Reply(0x0B, newer), [0x0D]]);
await CheckReadAsync(51, older, [read, Blob(50), Blob(100)],
    [Reply(0x0B, older.AsSpan(0, 50)), Reply(0x0D, older.AsSpan(50)), [0x01, 0x0C, 0x18, 0x00, 0x07]]);
await CheckReadAsync(101, older, [read, Blob(100)], [Reply(0x0B, older), [0x01, 0x0C, 0x18, 0x00, 0x0B]]);

await CheckErrorAsync(128, [read], [[0x01, 0x0A, 0x18, 0x00, 0x05]], "rejected (0x05)");
await CheckErrorAsync(128, [read], [[0x01, 0x0A, 0x18, 0x00, 0x0E]], "0x0E) at handle 0x0018: unlikely error");
await CheckErrorAsync(128, [read], [[0x01, 0x0A, 0x00, 0x00, 0x06]], "rejected (0x06)");
await CheckErrorAsync(128, [read], [[0x01, 0x0C, 0x18, 0x00, 0x05]], "Invalid Classic ATT error");
await CheckErrorAsync(128, [read], [[0x01, 0x0A, 0x18, 0x00]], "Invalid Classic ATT error");
await CheckErrorAsync(128, [read], [[0x01, 0x0A, 0x17, 0x00, 0x05]], "unexpected attribute handle");
await CheckErrorAsync(128, [read], [[0x0D]], "Unexpected Classic ATT response");
await CheckErrorAsync(128, [read], [[]], "Invalid Classic ATT PDU length");
await CheckErrorAsync(128, [read], [[0x1B, 0x18]], "Invalid Classic ATT notification");
await CheckErrorAsync(128, [read], [[0x1B, 0x00, 0x00]], "Invalid Classic ATT notification");
await CheckErrorAsync(128, [read], Enumerable.Repeat<byte[]>([0x1B, 0x18, 0x00], 9).ToArray(), "Too many Classic ATT notifications");
await CheckErrorAsync(48, [read], [Reply(0x0B, older)], "Invalid Classic ATT PDU length");
await CheckErrorAsync(48, [read, Blob(47)],
    [Reply(0x0B, older.AsSpan(0, 47)), [0x01, 0x0C, 0x18, 0x00, 0x07]], "rejected (0x07)");
await CheckErrorAsync(128, [read], [Reply(0x0B, new byte[105])], "exceeds 104 bytes");
await CheckErrorAsync(105, [read, Blob(104)], [Reply(0x0B, newer), [0x0D, 0x00]], "exceeds 104 bytes");
await CheckErrorAsync(128, [read], [Reply(0x0B, older.AsSpan(0, 99))], "Unrecognized Classic ATT Transparency profile (99 bytes)");
await CheckErrorAsync(128, [read], [Reply(0x0B, ChangeFloat(older, 11, 0.5f))], "Unrecognized Classic ATT Transparency profile (100 bytes)");
await CheckErrorAsync(128, [read], [Reply(0x0B, ChangeFloat(newer, 25, float.NaN))], "Unrecognized Classic ATT Transparency profile (104 bytes)");

using var cancellation = new CancellationTokenSource();
var waitingForReply = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var readTask = ClassicAttRead.ReadTransparencyAsync(128, (_, _) => ValueTask.CompletedTask, WaitForCancellation, cancellation.Token);
await waitingForReply.Task.WaitAsync(TimeSpan.FromSeconds(1));
cancellation.Cancel();
try
{
    await readTask;
    throw new InvalidOperationException("Read unexpectedly completed after caller cancellation.");
}
catch (OperationCanceledException) { }

try
{
    await ClassicAttRead.ReadTransparencyAsync(128, (_, _) => ValueTask.CompletedTask, WaitForCancellation, CancellationToken.None);
    throw new InvalidOperationException("Read unexpectedly completed without a peer response.");
}
catch (TimeoutException e) when (e.InnerException is OperationCanceledException) { }

Console.WriteLine("Classic ATT passed complete and split profile reads, exact endings, frame validation, remote errors, cancellation and deadline.");

async ValueTask<byte[]> WaitForCancellation(CancellationToken token)
{
    waitingForReply.TrySetResult();
    await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, token);
    throw new InvalidOperationException("The simulated peer has no response.");
}

static byte[] BuildProfile(int length)
{
    byte[] raw = new byte[length];
    for (int i = 0; i < length / sizeof(float); i++)
    {
        float value = i is 0 or 11 or 23 ? 1 : i / 20f;
        BinaryPrimitives.WriteSingleLittleEndian(raw.AsSpan(i * sizeof(float)), value);
    }
    return raw;
}

static byte[] ChangeFloat(byte[] original, int index, float value)
{
    byte[] raw = [.. original];
    BinaryPrimitives.WriteSingleLittleEndian(raw.AsSpan(index * sizeof(float)), value);
    return raw;
}

static byte[] Blob(int offset) => [0x0C, 0x18, 0x00, (byte)offset, (byte)(offset >> 8)];

static byte[] Reply(byte opcode, ReadOnlySpan<byte> bytes) => [opcode, .. bytes];

static async Task CheckReadAsync(int mtu, byte[] expected, byte[][] requests, byte[][] responses)
{
    var replay = new Replay(requests, responses);
    byte[] returned = await ClassicAttRead.ReadTransparencyAsync(mtu, replay.Send, replay.Receive, CancellationToken.None);
    if (!returned.AsSpan().SequenceEqual(expected))
    {
        throw new InvalidOperationException("The record changed during reassembly.");
    }
    replay.RequireComplete();
}

static async Task CheckErrorAsync(int mtu, byte[][] requests, byte[][] responses, string expected)
{
    var replay = new Replay(requests, responses);
    try
    {
        _ = await ClassicAttRead.ReadTransparencyAsync(mtu, replay.Send, replay.Receive, CancellationToken.None);
        throw new InvalidOperationException($"Read unexpectedly succeeded. Expected: {expected}");
    }
    catch (IOException e) when (e.Message.Contains(expected, StringComparison.Ordinal)) { }
    replay.RequireComplete();
}

sealed class Replay(byte[][] requests, byte[][] responses)
{
    private int _sent;
    private int _received;

    public ValueTask Send(ReadOnlyMemory<byte> pdu, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_sent == requests.Length || !pdu.Span.SequenceEqual(requests[_sent]))
        {
            throw new InvalidOperationException($"Unexpected ATT request {Convert.ToHexString(pdu.Span)}.");
        }
        _sent++;
        return ValueTask.CompletedTask;
    }

    public ValueTask<byte[]> Receive(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_received == responses.Length)
        {
            throw new InvalidOperationException("Read continued past the expected ATT response.");
        }
        return ValueTask.FromResult(responses[_received++]);
    }

    public void RequireComplete()
    {
        if (_sent != requests.Length || _received != responses.Length)
        {
            throw new InvalidOperationException("Read ended before all expected ATT packets were exchanged.");
        }
    }
}
