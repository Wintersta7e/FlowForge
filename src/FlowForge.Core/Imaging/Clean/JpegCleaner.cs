using System.Buffers.Binary;

namespace FlowForge.Core.Imaging.Clean;

/// <summary>Copies a JPEG without what its pixels do not need. What follows its end, such as a phone's second picture, stays behind.</summary>
internal static class JpegCleaner
{
    private const int JfifLength = 14;
    private const int AdobeLength = 12;

    internal static IReadOnlyList<ReadOnlyMemory<byte>> Clean(ReadOnlyMemory<byte> file)
    {
        ReadOnlySpan<byte> bytes = file.Span;
        if (bytes is not [0xFF, 0xD8, ..])
        {
            throw new InvalidDataException("no start of a JPEG");
        }

        var kept = new List<ReadOnlyMemory<byte>>();
        byte[]? jfif = null;
        byte[]? adobe = null;
        int? turn = null;
        int at = 2;
        while (true)
        {
            at = MarkerAt(bytes, at);
            byte marker = bytes[at + 1];
            if (marker == 0xD9)
            {
                break;
            }

            int end = SegmentEnd(bytes, at);
            ReadOnlySpan<byte> body = bytes[(at + 4)..end];
            switch (marker)
            {
                case 0xE0 when body.StartsWith("JFIF\0"u8):
                    jfif ??= WithoutThumbnail(body);
                    break;
                case 0xE1 when body.StartsWith(OrientationBlock.JpegName):
                    turn = OrientationBlock.Merge(turn, body);
                    break;
                case 0xEE when body.StartsWith("Adobe"u8):
                    byte[] cut = Segment(marker, Start(body, AdobeLength));
                    if (adobe is null)
                    {
                        adobe = cut;
                        kept.Add(cut);
                    }
                    else if (!adobe.AsSpan().SequenceEqual(cut))
                    {
                        throw new InvalidDataException("two Adobe blocks that differ");
                    }

                    break;
                case 0xE2 when body.StartsWith("ICC_PROFILE\0"u8):
                case 0xDB or 0xC4 or 0xCC or 0xDD or 0xDC: // Tables, restart interval, number of lines
                case >= 0xC0 and <= 0xCF and not 0xC8: // The frame
                    kept.Add(file[at..end]);
                    break;
                case 0xDA:
                    end = ScanEnd(bytes, end);
                    kept.Add(file[at..end]);
                    break;
                case >= 0xE0 and <= 0xEF or 0xFE: // Any other block of a program, and comments
                    break;
                default:
                    throw new InvalidDataException($"marker {marker:X2}");
            }

            at = end;
        }

        return [.. Head(jfif, turn), .. kept, new byte[] { 0xFF, 0xD9 }];
    }

    private static List<ReadOnlyMemory<byte>> Head(byte[]? jfif, int? turn)
    {
        var parts = new List<ReadOnlyMemory<byte>> { new byte[] { 0xFF, 0xD8 } };
        if (jfif is not null)
        {
            parts.Add(jfif);
        }

        if (turn is { } orientation)
        {
            parts.Add(Segment(0xE1, [.. OrientationBlock.JpegName, .. OrientationBlock.Create(orientation)]));
        }

        return parts;
    }

    // The marker's own 0xFF: any number of others may stand before it.
    private static int MarkerAt(ReadOnlySpan<byte> bytes, int at)
    {
        int code = at;
        while (code < bytes.Length && bytes[code] == 0xFF)
        {
            code++;
        }

        return code > at && code < bytes.Length ? code - 1 : throw new InvalidDataException($"no marker at {at}");
    }

    private static int SegmentEnd(ReadOnlySpan<byte> bytes, int at)
    {
        int length = at + 4 <= bytes.Length ? BinaryPrimitives.ReadUInt16BigEndian(bytes[(at + 2)..]) : 0;
        return length >= 2 && length <= bytes.Length - at - 2
            ? at + 2 + length
            : throw new InvalidDataException($"a segment of {length} bytes at {at}");
    }

    // Among the pixels, 0xFF is followed by zero, or by a restart mark. Any other marker ends them.
    private static int ScanEnd(ReadOnlySpan<byte> bytes, int at)
    {
        while (bytes[at..].IndexOf((byte)0xFF) is >= 0 and int next)
        {
            int marker = MarkerAt(bytes, at + next);
            if (bytes[marker + 1] is not (0 or (>= 0xD0 and <= 0xD7)))
            {
                return at + next;
            }

            at = marker + 2;
        }

        throw new InvalidDataException("no end behind the pixels");
    }

    // Name, version, unit and resolution stay; the last two bytes give the size of the thumbnail.
    private static byte[] WithoutThumbnail(ReadOnlySpan<byte> body) => Segment(0xE0, [.. Start(body, JfifLength)[..^2], 0, 0]);

    private static ReadOnlySpan<byte> Start(ReadOnlySpan<byte> body, int length) =>
        body.Length >= length ? body[..length] : throw new InvalidDataException($"a block of {body.Length} bytes instead of {length}");

    private static byte[] Segment(byte marker, ReadOnlySpan<byte> body)
    {
        byte[] segment = [0xFF, marker, 0, 0, .. body];
        BinaryPrimitives.WriteUInt16BigEndian(segment.AsSpan(2), (ushort)(body.Length + 2));
        return segment;
    }
}
