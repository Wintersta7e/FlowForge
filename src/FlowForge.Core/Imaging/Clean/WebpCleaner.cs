using System.Buffers.Binary;
using System.Text;

namespace FlowForge.Core.Imaging.Clean;

/// <summary>Copies the chunks of a WebP that its one picture needs, up to the length the file gives itself.</summary>
internal static class WebpCleaner
{
    private const int FileHeader = 12;
    private const int ChunkHeader = 8;
    private const int FeaturesLength = 10;
    private const byte Profile = 0x20;
    private const byte Transparency = 0x10;
    private const byte Exif = 0x08;

    internal static IReadOnlyList<ReadOnlyMemory<byte>> Clean(ReadOnlyMemory<byte> file)
    {
        ReadOnlySpan<byte> bytes = file.Span;
        uint size = bytes.Length >= FileHeader ? BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]) : 0;
        if (size < FileHeader - ChunkHeader || size > bytes.Length - ChunkHeader)
        {
            throw new InvalidDataException($"a file of {bytes.Length} bytes that says {size}");
        }

        int fileEnd = ChunkHeader + (int)size;
        var parts = new List<ReadOnlyMemory<byte>>();
        byte[]? features = null;
        int? turn = null;
        for (int at = FileHeader; at < fileEnd;)
        {
            uint length = fileEnd - at >= ChunkHeader ? BinaryPrimitives.ReadUInt32LittleEndian(bytes[(at + 4)..]) : uint.MaxValue;
            if ((long)length + (length % 2) > fileEnd - at - ChunkHeader)
            {
                throw new InvalidDataException($"no whole chunk at {at}");
            }

            int end = at + ChunkHeader + (int)length;
            ReadOnlySpan<byte> data = bytes[(at + ChunkHeader)..end];
            switch (Encoding.Latin1.GetString(bytes.Slice(at, 4)))
            {
                case "VP8X" when features is null && data.Length == FeaturesLength:
                    // Only the flags of what may stay, and the size of the picture.
                    features = Chunk("VP8X"u8, [(byte)(data[0] & (Profile | Transparency)), 0, 0, 0, .. data[4..]]);
                    parts.Add(features);
                    break;
                case "VP8X" or "ANIM" or "ANMF":
                    throw new InvalidDataException($"no single picture at {at}");
                case "VP8 " or "VP8L" or "ALPH" or "ICCP":
                    parts.Add(file[at..end]);
                    if (length % 2 == 1)
                    {
                        parts.Add(new byte[1]);
                    }

                    break;
                case "EXIF":
                    turn = OrientationBlock.Merge(turn, data);
                    break;
            }

            at = end + (int)(length % 2);
        }

        if (turn is { } orientation)
        {
            if (features is null)
            {
                throw new InvalidDataException("an orientation in a file that has no place for one");
            }

            features[ChunkHeader] |= Exif;
            parts.Add(Chunk("EXIF"u8, OrientationBlock.Create(orientation)));
        }

        byte[] header = [.. "RIFF"u8, 0, 0, 0, 0, .. "WEBP"u8];
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), 4 + parts.Sum(part => part.Length));
        return [header, .. parts];
    }

    // For data of an even length, which needs no filling byte.
    private static byte[] Chunk(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        byte[] chunk = [.. type, 0, 0, 0, 0, .. data];
        BinaryPrimitives.WriteInt32LittleEndian(chunk.AsSpan(4), data.Length);
        return chunk;
    }
}
