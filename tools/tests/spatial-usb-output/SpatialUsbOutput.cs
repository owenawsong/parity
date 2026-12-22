using System.Buffers.Binary;
using WPods.Service;

// Explicit speaker masks. Never infer side versus rear from the channel count.
internal enum Layout : ushort
{
    Rear51 = 0x003f,
    Side51 = 0x060f,
    Surround71 = 0x063f,
}

internal static class SpatialUsbOutput
{
    public static int Channels(this Layout layout) => layout switch
    {
        Layout.Rear51 or Layout.Side51 => 6,
        Layout.Surround71 => 8,
        _ => throw new InvalidDataException($"Unknown speaker mask 0x{(ushort)layout:x4}."),
    };

    public static int FrameBytes(this Layout layout) => layout.Channels() * sizeof(short);
    public static int PacketBytes(this Layout layout) => 48 * layout.FrameBytes();
    private const int MaxPackets = 255; // Full-speed Windows isochronous transfer limit.

    // Shared pid.codes test ID, as on the service microphone. Separate lab product and serial strings.
    public static byte[] Device => [18, 1, 0x10, 1, 0, 0, 0, 64, 0x09, 0x12, 1, 0, 0, 1, 0, 1, 2, 1];
    public static byte[]? String(int index, Layout layout = Layout.Rear51) => index switch
    {
        0 => UsbIp.EnglishLanguages,
        1 => UsbIp.StringDescriptor($"Parity {layout.Channels() - 1}.1 lab output"),
        2 => UsbIp.StringDescriptor($"ParitySpatialLab{(ushort)layout:x4}"),
        _ => null,
    };

    public static byte[] Configuration(Layout layout = Layout.Rear51)
    {
        byte channels = (byte)layout.Channels();
        ushort mask = (ushort)layout;
        int packet = layout.PacketBytes();
        byte[] configuration = [
            9, 2, 0, 0, 2, 1, 0, 0x80, 50,                 // configuration
            9, 4, 0, 0, 0, 1, 1, 0, 0,                    // AudioControl interface
            9, 0x24, 1, 0, 1, 30, 0, 1, 1,                // AC header, 30 bytes, interface 1
            12, 0x24, 2, 1, 1, 1, 0, channels, (byte)(mask & 255), (byte)(mask >> 8), 0, 0, // USB streaming input
            9, 0x24, 3, 2, 1, 3, 0, 1, 0,                 // OT 2, speaker, source IT 1
            9, 4, 1, 0, 0, 1, 2, 0, 0,                    // AudioStreaming, idle
            9, 4, 1, 1, 1, 1, 2, 0, 0,                    // AudioStreaming, one endpoint
            7, 0x24, 1, 1, 1, 1, 0,                       // AS terminal link 1, PCM
            11, 0x24, 2, 1, channels, 2, 16, 1, 0x80, 0xbb, 0, // Type I, s16le, 48 kHz
            9, 5, 1, 0x0d, (byte)(packet & 255), (byte)(packet >> 8), 1, 0, 0, // synchronous ISO OUT
            7, 0x25, 1, 0, 0, 0, 0,                       // fixed sample rate, no controls
        ];
        BinaryPrimitives.WriteUInt16LittleEndian(configuration.AsSpan(2), (ushort)configuration.Length);
        return configuration;
    }

    // One complete USB/IP CMD_SUBMIT PDU. OUT data precedes the per-packet descriptors. Sample values
    // are signed little-endian; USB/IP headers, offsets and lengths are big-endian.
    public static (short[][] Channels, byte[] Completion) Decode(ReadOnlySpan<byte> submit, Layout layout = Layout.Rear51)
    {
        int channelCount = layout.Channels(), frameBytes = layout.FrameBytes(), packetBytes = layout.PacketBytes();
        if (submit.Length < 48 || UsbIp.U32(submit, 0) != UsbIp.CmdSubmit
            || UsbIp.U32(submit, 12) != 0 || UsbIp.U32(submit, 16) != 1)
            throw new InvalidDataException("Expected isochronous OUT on endpoint 1.");
        uint bytes = UsbIp.U32(submit, 24), count = UsbIp.U32(submit, 32);
        if (count is 0 or > MaxPackets || submit.Length != 48L + bytes + count * 16)
            throw new InvalidDataException("Invalid full-speed transfer size or packet count.");
        var data = submit.Slice(48, (int)bytes);
        var descriptors = submit[(48 + (int)bytes)..].ToArray();
        int[] offsets = new int[count], lengths = new int[count];
        int totalFrames = 0;
        uint previousEnd = 0;
        for (int i = 0; i < lengths.Length; i++)
        {
            uint offset = UsbIp.U32(descriptors, i * 16), length = UsbIp.U32(descriptors, i * 16 + 4);
            if (offset < previousEnd || offset > bytes || length > bytes - offset || length > packetBytes || length % frameBytes != 0)
                throw new InvalidDataException($"Invalid audio packet {i}.");
            previousEnd = offset + length;
            offsets[i] = (int)offset;
            lengths[i] = (int)length;
            totalFrames += (int)length / frameBytes;
        }

        var channels = new short[channelCount][];
        for (int ch = 0; ch < channelCount; ch++) channels[ch] = new short[totalFrames];
        int frame = 0;
        for (int i = 0; i < lengths.Length; i++)
        {
            var packet = data.Slice(offsets[i], lengths[i]);
            while (!packet.IsEmpty)
            {
                for (int ch = 0; ch < channelCount; ch++)
                    channels[ch][frame] = BinaryPrimitives.ReadInt16LittleEndian(packet[(ch * sizeof(short))..]);
                frame++;
                packet = packet[frameBytes..];
            }
        }
        var transfer = new IsoResult([], offsets, lengths, new int[count]);
        byte[] reply = UsbIp.RetIso(UsbIp.U32(submit, 4), 0, UsbIp.U32(submit, 28), descriptors, (int)count, isIn: false, transfer);
        return (channels, reply);
    }
}
