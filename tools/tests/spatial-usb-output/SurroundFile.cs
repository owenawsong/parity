using System.Buffers.Binary;
using System.Globalization;
using System.Text;

// Optional developer audition. Reject ambiguous layouts rather than guessing
// channel roles from a count. Only 48 kHz, little-endian signed 16-bit PCM.
internal static class SurroundFile
{
    private static readonly Guid Pcm = new("00000001-0000-0010-8000-00aa00389b71");
    private const int Batch = 2048;

    public static void Run(string[] args)
    {
        float yaw = 0;
        if (args.Length is not (3 or 4) || args[0] != "--render" ||
            (args.Length == 4 && (!float.TryParse(args[3], NumberStyles.Float, CultureInfo.InvariantCulture, out yaw)
                || !float.IsFinite(yaw))))
            throw new ArgumentException("Usage: --render input.wav new-output.wav [yaw-in-degrees]");
        using var input = File.OpenRead(args[1]);
        var (layout, frames) = ReadHeader(input);
        using var output = new FileStream(args[2], FileMode.CreateNew, FileAccess.Write);
        WriteStereo(input, output, layout, frames, yaw);
        Console.WriteLine($"Rendered {frames:N0} {layout} frames at {yaw} degrees to a stereo WAV file.");
    }

    internal static (Layout Layout, int Frames) ReadHeader(Stream source)
    {
        using var reader = new BinaryReader(source, Encoding.UTF8, leaveOpen: true);
        if (reader.ReadUInt32() != 0x46464952 || reader.ReadUInt32() + 8L != source.Length || reader.ReadUInt32() != 0x45564157)
            throw new InvalidDataException("Expected a complete RIFF WAVE file.");
        Layout? layout = null;
        while (source.Length - source.Position >= 8)
        {
            uint id = reader.ReadUInt32(), length = reader.ReadUInt32();
            long next = source.Position + length + (length & 1);
            if (next > source.Length) throw new InvalidDataException("Truncated WAV chunk.");
            if (id == 0x20746D66) // fmt
            {
                if (layout != null || length < 40 || reader.ReadUInt16() != 0xfffe)
                    throw new InvalidDataException("A single WAVEFORMATEXTENSIBLE format with a speaker mask is required.");
                ushort count = reader.ReadUInt16();
                uint rate = reader.ReadUInt32(), byteRate = reader.ReadUInt32();
                ushort align = reader.ReadUInt16(), bits = reader.ReadUInt16(), extra = reader.ReadUInt16(), validBits = reader.ReadUInt16();
                uint mask = reader.ReadUInt32();
                if (mask > ushort.MaxValue || extra < 22 || extra + 18 > length || bits != 16 || validBits != 16 ||
                    rate != 48000 || align != count * 2 || byteRate != rate * align ||
                    new Guid(reader.ReadBytes(16)) != Pcm || ((Layout)mask).Channels() != count)
                    throw new InvalidDataException("Expected 48 kHz 16-bit PCM with a matching 5.1 or 7.1 channel mask.");
                layout = (Layout)mask;
            }
            else if (id == 0x61746164) // data
            {
                if (layout is not Layout format || length == 0 || length % format.FrameBytes() != 0)
                    throw new InvalidDataException("Missing speaker format or invalid PCM data length.");
                return (format, (int)(length / format.FrameBytes()));
            }
            source.Position = next;
        }
        throw new InvalidDataException("Missing PCM data.");
    }

    internal static void WriteStereo(Stream input, Stream output, Layout layout, int frames, float yaw)
    {
        using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        int bytes = checked(frames * 4);
        writer.Write("RIFF"u8);
        writer.Write(checked(bytes + 36));
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((ushort)1);
        writer.Write((ushort)2);
        writer.Write(48000);
        writer.Write(48000 * 4);
        writer.Write((ushort)4);
        writer.Write((ushort)16);
        writer.Write("data"u8);
        writer.Write(bytes);

        var room = new DiscreteRoom(layout, yaw);
        var pcm = new byte[Batch * layout.FrameBytes()];
        var audio = new float[Batch * 2];
        var lanes = new short[layout.Channels()][];
        while (frames > 0)
        {
            int count = Math.Min(frames, Batch);
            if (lanes[0]?.Length != count)
                for (int ch = 0; ch < lanes.Length; ch++) lanes[ch] = new short[count];
            input.ReadExactly(pcm.AsSpan(0, count * layout.FrameBytes()));
            for (int frame = 0, offset = 0; frame < count; frame++)
                for (int ch = 0; ch < lanes.Length; ch++, offset += 2)
                    lanes[ch][frame] = BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(offset));
            var stereo = audio.AsSpan(0, count * 2);
            room.Process(lanes, stereo);
            foreach (float sample in stereo) writer.Write((short)MathF.Round(sample * short.MaxValue));
            frames -= count;
        }
    }
}
