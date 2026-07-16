using System.Buffers.Binary;
using System.IO;

namespace FlipnotePlayer.Core;

public static class WavWriter
{
    public static void WriteMono16(string path, ReadOnlySpan<short> samples, int sampleRate)
    {
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        Span<byte> header = stackalloc byte[44];
        "RIFF"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], checked((uint)(36 + samples.Length * 2)));
        "WAVE"u8.CopyTo(header[8..]);
        "fmt "u8.CopyTo(header[12..]);
        BinaryPrimitives.WriteUInt32LittleEndian(header[16..], 16);
        BinaryPrimitives.WriteUInt16LittleEndian(header[20..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(header[22..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(header[24..], (uint)sampleRate);
        BinaryPrimitives.WriteUInt32LittleEndian(header[28..], checked((uint)(sampleRate * 2)));
        BinaryPrimitives.WriteUInt16LittleEndian(header[32..], 2);
        BinaryPrimitives.WriteUInt16LittleEndian(header[34..], 16);
        "data"u8.CopyTo(header[36..]);
        BinaryPrimitives.WriteUInt32LittleEndian(header[40..], checked((uint)(samples.Length * 2)));
        stream.Write(header);

        byte[] buffer = new byte[16 * 1024];
        int source = 0;
        while (source < samples.Length)
        {
            int count = Math.Min(buffer.Length / 2, samples.Length - source);
            Span<byte> destination = buffer.AsSpan(0, count * 2);
            for (int i = 0; i < count; i++)
                BinaryPrimitives.WriteInt16LittleEndian(destination[(i * 2)..], samples[source + i]);
            stream.Write(destination);
            source += count;
        }
    }
}
