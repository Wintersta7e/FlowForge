using System.Buffers.Binary;
using System.Text;

namespace FlowForge.Core.Imaging.Clean;

/// <summary>Copies the chunks of a PNG that its pixels and their colours need, up to the closing one.</summary>
internal static class PngCleaner
{
    private const int SignatureLength = 8;

    // Length, type and checksum of a chunk.
    private const int Frame = 12;

    internal static IReadOnlyList<ReadOnlyMemory<byte>> Clean(ReadOnlyMemory<byte> file)
    {
        ReadOnlySpan<byte> bytes = file.Span;
        var parts = new List<ReadOnlyMemory<byte>> { file[..Math.Min(SignatureLength, file.Length)] };
        int? turn = null;
        string type = string.Empty;
        for (int at = SignatureLength; !string.Equals(type, "IEND", StringComparison.Ordinal);)
        {
            uint length = bytes.Length - at >= Frame ? BinaryPrimitives.ReadUInt32BigEndian(bytes[at..]) : uint.MaxValue;
            if (length > bytes.Length - at - Frame)
            {
                throw new InvalidDataException($"no whole chunk at {at}");
            }

            int end = at + Frame + (int)length;
            type = Encoding.Latin1.GetString(bytes.Slice(at + 4, 4));
            switch (type)
            {
                case "IHDR" or "PLTE" or "IDAT" or "IEND" or "tRNS" or "cHRM" or "gAMA" or "iCCP" or "sBIT" or "sRGB"
                    or "cICP" or "mDCV" or "mDCv" or "cLLI" or "cLLi" or "bKGD" or "pHYs":
                    parts.Add(file[at..end]);
                    break;
                case "eXIf":
                    turn = OrientationBlock.Merge(turn, bytes[(at + 8)..(end - 4)]);
                    break;
                case [>= 'a' and <= 'z', ..]:
                    // The small first letter says that a picture is whole without this chunk.
                    break;
                default:
                    throw new InvalidDataException($"chunk '{type}'");
            }

            at = end;
        }

        if (turn is { } orientation)
        {
            // Behind the signature and the header.
            parts.Insert(2, Chunk("eXIf"u8, OrientationBlock.Create(orientation)));
        }

        return parts;
    }

    private static byte[] Chunk(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        byte[] chunk = [0, 0, 0, 0, .. type, .. data, 0, 0, 0, 0];
        BinaryPrimitives.WriteInt32BigEndian(chunk, data.Length);
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(chunk.Length - 4), PngChecksum.Of(chunk.AsSpan(4, 4 + data.Length)));
        return chunk;
    }
}
