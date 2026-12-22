using System.Buffers.Binary;

namespace WPods;

// The status pipe returns only the latest result for the requested, still-connected
// pair. No endpoint names, packets, audio or address are included in the reply.
internal enum StereoStage : byte
{
    None, Pending, Accepted, Media, NoMedia, Refused, TimedOut, Interrupted, Skipped, InvalidReply
}

internal readonly record struct StereoRecovery(StereoStage Stage, int AgeMs, int ElapsedMs)
{
    public const byte Request = 0x29, Reply = 0x2a;
    public const int LifetimeMs = 10 * 60 * 1000;

    public static byte[] Query(int sequence, ulong address)
    {
        var packet = new byte[13];
        packet[0] = Request;
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(1), sequence);
        BinaryPrimitives.WriteUInt64LittleEndian(packet.AsSpan(5), address);
        return packet;
    }

    public static bool ReadQuery(ReadOnlySpan<byte> packet, out int sequence, out ulong address)
    {
        sequence = 0;
        address = 0;
        if (packet.Length != 13 || packet[0] != Request) return false;
        sequence = BinaryPrimitives.ReadInt32LittleEndian(packet[1..]);
        address = BinaryPrimitives.ReadUInt64LittleEndian(packet[5..]);
        return address is > 0 and <= 0xffffffffffff;
    }

    public byte[] Response(int sequence)
    {
        var packet = new byte[14];
        packet[0] = Reply;
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(1), sequence);
        packet[5] = (byte)Stage;
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(6), AgeMs);
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(10), ElapsedMs);
        return packet;
    }

    public static bool ReadResponse(ReadOnlySpan<byte> packet, out int sequence, out StereoRecovery result)
    {
        sequence = 0;
        result = default;
        if (packet.Length != 14 || packet[0] != Reply) return false;
        sequence = BinaryPrimitives.ReadInt32LittleEndian(packet[1..]);
        result = new((StereoStage)packet[5], BinaryPrimitives.ReadInt32LittleEndian(packet[6..]),
            BinaryPrimitives.ReadInt32LittleEndian(packet[10..]));
        return Enum.IsDefined(result.Stage) && result.AgeMs is >= 0 and <= LifetimeMs &&
            result.ElapsedMs >= 0 && result.ElapsedMs <= result.AgeMs;
    }
}
