using System.Buffers.Binary;
using WPods.Service;

if (args.Length != 0)
{
    SurroundFile.Run(args);
    return;
}

static void Check(bool ok, string message)
{
    if (!ok) throw new Exception(message);
}

static ushort Word(byte[] descriptor, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(descriptor.AsSpan(offset));
byte[] config = SpatialUsbOutput.Configuration(), device = SpatialUsbOutput.Device;
Check(device.Length == 18 && device[1] == 1 && device[17] == 1 && Word(config, 2) == config.Length, "Device/configuration length or count.");
Check(SpatialUsbOutput.String(device[15])?[1] == 3 && SpatialUsbOutput.String(device[16])?[1] == 3, "Missing product or serial.");
byte[] info = UsbIp.DeviceInfo("1-1", device, config, 2);
Check(UsbIp.U32(info, 296) == 2 && info[311] == 2, "Full-speed import metadata.");
var descriptors = new List<byte[]>();
for (int at = 0; at < config.Length;)
{
    int size = config[at];
    Check(size >= 2 && size <= config.Length - at, "Broken descriptor chain.");
    descriptors.Add(config[at..(at + size)]);
    at += size;
}
Check(descriptors.Count == 11, "Unexpected USB topology.");
var interfaces = descriptors.Where(x => x[1] == 4).ToArray();
Check(config[4] == 2 && interfaces.Length == 3 && interfaces.All(x => x[5] == 1), "Audio interface count/class.");
Check(interfaces[0].AsSpan(2, 5).SequenceEqual(new byte[] { 0, 0, 0, 1, 1 }) &&
    interfaces[1].AsSpan(2, 5).SequenceEqual(new byte[] { 1, 0, 0, 1, 2 }) &&
    interfaces[2].AsSpan(2, 5).SequenceEqual(new byte[] { 1, 1, 1, 1, 2 }), "Control, idle and streaming alternate settings.");
var header = descriptors[2];
var input = descriptors[3];
var speaker = descriptors[4];
Check(Word(header, 3) == 0x100 && Word(header, 5) == header.Length + input.Length + speaker.Length &&
    header[7] == 1 && header[8] == interfaces[1][2], "AudioControl header and streaming interface membership.");
Check(input[1] == 0x24 && input[2] == 2 && Word(input, 4) == 0x0101 && input[7] == 6 && Word(input, 8) == 0x003f,
    "Six-channel USB streaming input terminal cluster.");
Check(speaker[1] == 0x24 && speaker[2] == 3 && Word(speaker, 4) == 0x0301 && speaker[7] == input[3] && speaker[3] != input[3],
    "Speaker terminal source.");
var stream = descriptors[7];
var format = descriptors[8];
var endpoint = descriptors[9];
Check(stream[3] == input[3] && Word(stream, 5) == 1 && format[3] == 1 && format[4] == input[7] &&
    format[5] == 2 && format[6] == 16 && format[7] == 1, "AS terminal, Type I format or subframe width.");
int rate = format[8] | format[9] << 8 | format[10] << 16;
Check(rate == 48000 && Word(endpoint, 4) == rate / 1000 * format[4] * format[5] && endpoint[2] == 1 &&
    endpoint[3] == 0x0d && endpoint[6] == 1 && descriptors[10][1] == 0x25 && descriptors[10][3] == 0,
    "48 kHz synchronous OUT packet size, direction, interval or fixed-rate capability.");

// Each source gets a distinct signed marker series continuing through packet boundaries.
// Guard bytes in unused URB slots must never appear in the stream.
static short Marker(int channel, int frame) => (short)((frame * (channel + 13) + 6201 * channel) % 65536 - 32768);
static byte[] Submit(int firstFrame, int[] frames, Layout layout = Layout.Rear51)
{
    int stride = layout.PacketBytes();
    int bytes = frames.Length * stride;
    var pdu = new byte[48 + bytes + 16 * frames.Length];
    UsbIp.P32(pdu, 0, UsbIp.CmdSubmit);
    UsbIp.P32(pdu, 4, 173);
    UsbIp.P32(pdu, 16, 1);
    UsbIp.P32(pdu, 24, (uint)bytes);
    UsbIp.P32(pdu, 28, 145);
    UsbIp.P32(pdu, 32, (uint)frames.Length);
    UsbIp.P32(pdu, 36, 1);
    pdu.AsSpan(48, bytes).Fill(0xaa);
    for (int packet = 0; packet < frames.Length; packet++)
    {
        int offset = packet * stride;
        int descriptor = 48 + bytes + packet * 16;
        UsbIp.P32(pdu, descriptor, (uint)offset);
        UsbIp.P32(pdu, descriptor + 4, (uint)(frames[packet] * layout.FrameBytes()));
        for (int sample = 0; sample < frames[packet]; sample++, firstFrame++)
            for (int channel = 0; channel < layout.Channels(); channel++)
                BinaryPrimitives.WriteInt16LittleEndian(pdu.AsSpan(48 + offset + sample * layout.FrameBytes() + channel * 2), Marker(channel, firstFrame));
    }
    return pdu;
}

int cursor = 0;
foreach (int[] packets in new int[][] { [48, 48, 48], [0, 3, 1, 47, 48], [0], Enumerable.Repeat(48, 255).ToArray() })
{
    var (channels, reply) = SpatialUsbOutput.Decode(Submit(cursor, packets));
    int count = packets.Sum();
    Check(channels.Length == 6 && channels.All(c => c.Length == count), "Wrong frame or channel count.");
    for (int channel = 0; channel < channels.Length; channel++)
        for (int i = 0; i < count; i++)
            Check(channels[channel][i] == Marker(channel, cursor + i), "Channel bleed, offset error, dropped or reordered frame.");
    cursor += count;
    Check(reply.Length == 48 + 16 * packets.Length && UsbIp.U32(reply, 0) == UsbIp.RetSubmit && UsbIp.U32(reply, 4) == 173 &&
        UsbIp.U32(reply, 20) == 0 && UsbIp.U32(reply, 24) == count * 12 && UsbIp.U32(reply, 28) == 145 &&
        UsbIp.U32(reply, 32) == packets.Length && UsbIp.U32(reply, 36) == 0, "OUT completion metadata.");
    for (int i = 0; i < packets.Length; i++)
    {
        int d = 48 + i * 16;
        Check(UsbIp.U32(reply, d) == i * 576 && UsbIp.U32(reply, d + 4) == packets[i] * 12 &&
            UsbIp.U32(reply, d + 8) == packets[i] * 12 && UsbIp.U32(reply, d + 12) == 0, "OUT packet acknowledgement.");
    }
}

static void Reject(byte[] pdu)
{
    try { SpatialUsbOutput.Decode(pdu); }
    catch (InvalidDataException) { return; }
    throw new Exception("Malformed transfer yielded PCM.");
}
byte[] valid = Submit(0, [48, 48]);
int d0 = 48 + 2 * 576, d1 = d0 + 16;
byte[] padded = [.. valid[..(48 + 576)], 0xbe, 0xef, .. valid[(48 + 576)..]];
UsbIp.P32(padded, 24, 1154);
UsbIp.P32(padded, d1 + 2, 578);
var (paddedChannels, _) = SpatialUsbOutput.Decode(padded);
for (int ch = 0; ch < 6; ch++)
    Check(paddedChannels[ch].SequenceEqual(Enumerable.Range(0, 96).Select(i => Marker(ch, i))), "Inter-packet alignment bytes entered the PCM.");
byte[] empty = new byte[64];
valid.AsSpan(0, 48).CopyTo(empty);
UsbIp.P32(empty, 24, 0);
UsbIp.P32(empty, 32, 1);
Check(SpatialUsbOutput.Decode(empty).Channels.All(ch => ch.Length == 0), "Empty OUT packet produced samples.");
foreach (var (position, value) in new (int, uint)[] {
    (0, 2), (12, 1), (16, 2), (24, uint.MaxValue), (32, 0), (32, 256), (32, UsbIp.NoIso),
    (d0 + 4, 575), (d0 + 4, 588), (d1, 575), (d1, 1148), (d1, uint.MaxValue), (d1 + 4, uint.MaxValue),
})
{
    byte[] malformed = [.. valid];
    UsbIp.P32(malformed, position, value);
    Reject(malformed);
}
Reject(valid[..47]);
Reject(valid[..^1]);
Reject([.. valid, 0]);
Console.WriteLine($"Offline UAC1 5.1 descriptors and USB/IP OUT passed: {cursor:N0} ordered frames on each of six channels, exact short-packet completions and malformed-transfer rejection.");

static float[] Impulse(Layout layout, int lane, float yaw)
{
    var pdu = Submit(0, [48, 48, 48, 48, 48, 48, 48, 48], layout);
    pdu.AsSpan(48, 8 * layout.PacketBytes()).Clear();
    BinaryPrimitives.WriteInt16LittleEndian(pdu.AsSpan(48 + lane * 2), 8192);
    var channels = SpatialUsbOutput.Decode(pdu, layout).Channels;
    var output = new float[2 * channels[0].Length];
    new DiscreteRoom(layout, yaw).Process(channels, output);
    return output;
}

static double Balance(float[] signal)
{
    double left = 0, right = 0;
    for (int i = 0; i < signal.Length; i += 2)
    {
        left += signal[i] * signal[i];
        right += signal[i+1] * signal[i+1];
    }
    Check(left > 1e-8 && right > 1e-8, "Silent channel.");
    return 10 * Math.Log10(left / right);
}

static double Difference(float[] signal, float[] reference)
{
    double error = 0, energy = 0;
    for (int i = 0; i < signal.Length; i++)
    {
        error += Math.Pow(signal[i] - reference[i], 2);
        energy += reference[i] * reference[i];
    }
    return Math.Sqrt(error / energy);
}

foreach (var layout in Enum.GetValues<Layout>())
{
    var descriptor = SpatialUsbOutput.Configuration(layout);
    int n = layout == Layout.Surround71 ? 8 : 6;
    int packetSize = n * 48 * 2;
    Check(descriptor[27 + 7] == n && Word(descriptor, 27 + 8) == (ushort)layout, "Channel mask or count mismatch.");
    Check(descriptor[73 + 4] == n && Word(descriptor, 84 + 4) == packetSize, "Packet size or streaming format mismatch.");
    int[] lengths = [48, 0, 27, 48, 7, 48];
    var (pcm, completion) = SpatialUsbOutput.Decode(Submit(0, lengths, layout), layout);
    Check(UsbIp.U32(completion, 24) == lengths.Sum() * n * 2, "Invalid completion.");
    for (int ch = 0; ch < n; ch++)
        Check(pcm[ch].SequenceEqual(Enumerable.Range(0, lengths.Sum()).Select(i => Marker(ch, i))), "Lane mismatch.");

    // Validate each physical position independently. At 90° right the front
    // sources move to the left ear, the rear sources to the right.
    float rear = layout switch { Layout.Rear51 => 130, Layout.Side51 => 100, _ => 145 };
    float[] bearings = [-30, 30, 0, 0, -rear, rear, -90, 90];
    var centered = Impulse(layout, 2, 0);
    double[] balances = new double[n];
    for (int ch = 0; ch < n; ch++)
    {
        float angle = bearings[ch];
        var headOn = Impulse(layout, ch, 0);
        balances[ch] = Balance(headOn);
        if (angle == 0) Check(Math.Abs(balances[ch]) < .01, "Center and LFE must be balanced.");
        else Check(balances[ch] * -Math.Sign(angle) > 1, "Wrong ear at rest.");
        if (ch == 3)
        {
            Check(Impulse(layout, ch, 117).SequenceEqual(headOn), "Turning affected LFE.");
            continue;
        }
        Check(Difference(Impulse(layout, ch, angle), centered) < .0001, $"Could not face lane {ch} at {angle} degrees.");
        double turn = Balance(Impulse(layout, ch, 90));
        if (Math.Abs(angle) != 90)
            Check(Math.Sign(turn) == (ch < 3 ? 1 : -1), "Front/rear positions collapsed on a quarter turn.");
    }
    if (n == 8)
        Check(Difference(Impulse(layout, 4, 0), Impulse(layout, 6, 0)) > .25, "Back and side responses are identical.");
    Console.WriteLine($"{layout} left/right dB per lane {string.Join(", ", balances.Select(x => x.ToString("F2")))}");

    var test = new DiscreteRoom(layout);
    float[] straight = new float[2 * lengths.Sum()], split = new float[straight.Length];
    test.Process(pcm, straight);
    var streamed = new DiscreteRoom(layout);
    int frame = 0;
    foreach (int length in lengths)
    {
        streamed.Process(SpatialUsbOutput.Decode(Submit(frame, [length], layout), layout).Channels, split.AsSpan(frame * 2, length * 2));
        frame += length;
    }
    Check(straight.SequenceEqual(split), "Packet boundaries changed render state.");

    // Stress rapid heading changes and shared peak protection without allocating
    // on the render thread. USB packet parsing is measured separately.
    foreach (var lane in pcm) Array.Fill(lane, short.MaxValue);
    long before = GC.GetAllocatedBytesForCurrentThread();
    float peak = 0;
    for (int k = 0; k < 300; k++)
    {
        test.Face(k * 1.2f);
        test.Process(pcm, straight);
        foreach (float sample in straight) peak = MathF.Max(peak, MathF.Abs(sample));
    }
    Check(GC.GetAllocatedBytesForCurrentThread() == before, "Renderer allocated during a full turn.");
    Check(peak is > 0 and <= .99001f, "Stereo output was not peak limited.");
}

foreach (ushort badMask in new ushort[] { 0, 3, 0xff, 0x1000 })
{
    try { _ = SpatialUsbOutput.Configuration((Layout)badMask); }
    catch (InvalidDataException) { continue; }
    throw new InvalidDataException("Unsupported speaker mask was guessed.");
}
Console.WriteLine("Passed 5.1 rear, 5.1 side and 7.1 USB/IP to binaural playback with per-lane orientation, packet continuity and zero render allocations.");

// A 7.1 WAV with an odd-length metadata chunk and a rear-left impulse at
// the end of a batch. Its full tail must survive into the final short batch.
const int samples = 2048 + 384;
byte[] fixture = new byte[78 + samples * 16];
using (var file = new MemoryStream(fixture))
using (var writer = new BinaryWriter(file))
{
    writer.Write("RIFF"u8);
    writer.Write(fixture.Length - 8);
    writer.Write("WAVEJUNK"u8);
    writer.Write(1);
    writer.Write((ushort)0);
    writer.Write("fmt "u8);
    writer.Write(40);
    writer.Write((ushort)0xfffe);
    writer.Write((ushort)8);
    writer.Write(48000);
    writer.Write(48000 * 16);
    writer.Write((ushort)16);
    writer.Write((ushort)16);
    writer.Write((ushort)22);
    writer.Write((ushort)16);
    writer.Write(0x63f);
    writer.Write(new Guid("00000001-0000-0010-8000-00aa00389b71").ToByteArray());
    writer.Write("data"u8);
    writer.Write(samples * 16);
    Check(file.Position == 78, "Fixture header length.");
    file.Position += 2047 * 16 + 4 * 2;
    writer.Write((short)8192);

    file.Position = 0;
    var (layout, frames) = SurroundFile.ReadHeader(file);
    Check(layout == Layout.Surround71 && frames == samples && file.Position == 78, "WAV source mapping.");
    using var stereo = new MemoryStream();
    SurroundFile.WriteStereo(file, stereo, layout, frames, -145);
    byte[] wave = stereo.ToArray();
    Check(wave.Length == 44 + 4 * samples && Word(wave, 22) == 2, "WAV output frame or channel count.");
    var expected = Impulse(Layout.Surround71, 2, 0);
    for (int i = 0; i < expected.Length; i++)
    {
        short value = BinaryPrimitives.ReadInt16LittleEndian(wave.AsSpan(44 + 2047 * 4 + 2 * i));
        Check(Math.Abs(value - expected[i] * short.MaxValue) <= .51, "Wrong speaker role or missing tail at a WAV batch boundary.");
    }
}
foreach (int position in new[] { 4, 30, 32, 34, 38, 42, 44, 46, 48, 50, 52, 54, 74 })
{
    byte[] invalid = [.. fixture];
    invalid[position] ^= 1;
    try { SurroundFile.ReadHeader(new MemoryStream(invalid)); }
    catch (InvalidDataException) { continue; }
    throw new Exception($"Invalid WAV header was accepted at byte {position}.");
}
Console.WriteLine("Offline WAV audition passed 7.1 channel mapping, batch-boundary tail and 13 malformed-header checks.");
