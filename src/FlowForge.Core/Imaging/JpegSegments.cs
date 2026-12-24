using System.Buffers.Binary;

namespace FlowForge.Core.Imaging;

/// <summary>What the segments before a JPEG's pixels say about how it was written.</summary>
/// <param name="BrightnessTable">The 64 divisors of table 0; null when there is none.</param>
/// <param name="HalvedColours">True when the colours have at most half the width and half the height of the brightness.</param>
internal sealed record JpegSegments(int[]? BrightnessTable, bool HalvedColours)
{
    internal static JpegSegments Read(ReadOnlySpan<byte> file)
    {
        int[]? table = null;
        bool halved = false;
        int at = 2;
        while (at + 4 <= file.Length)
        {
            // Any number of 0xFF may stand before a marker.
            if (file[at] != 0xFF || file[at + 1] == 0xFF)
            {
                at++;
                continue;
            }

            byte marker = file[at + 1];
            int length = BinaryPrimitives.ReadUInt16BigEndian(file[(at + 2)..]);
            if (marker == 0xDA || length < 2 || at + 2 + length > file.Length)
            {
                break;
            }

            ReadOnlySpan<byte> body = file.Slice(at + 4, length - 2);
            if (marker == 0xDB)
            {
                table = BrightnessTableIn(body) ?? table;
            }
            else if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
            {
                halved = HasHalvedColours(body);
            }

            at += 2 + length;
        }

        return new JpegSegments(table, halved);
    }

    // Each table: one byte with its size and number, then 64 values of one or two bytes.
    private static int[]? BrightnessTableIn(ReadOnlySpan<byte> body)
    {
        while (body.Length > 0)
        {
            int size = body[0] >> 4 == 0 ? 1 : 2;
            int id = body[0] & 0x0F;
            if (body.Length < 1 + (64 * size))
            {
                return null;
            }

            if (id == 0)
            {
                int[] table = new int[64];
                for (int i = 0; i < table.Length; i++)
                {
                    table[i] = size == 1 ? body[1 + i] : BinaryPrimitives.ReadUInt16BigEndian(body[(1 + (2 * i))..]);
                }

                return table;
            }

            body = body[(1 + (64 * size))..];
        }

        return null;
    }

    // Depth, height, width and the number of parts, then three bytes a part; the second holds its two factors.
    private static bool HasHalvedColours(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 12 || frame[5] < 3)
        {
            return false;
        }

        (int across, int down) = (frame[7] >> 4, frame[7] & 0x0F);
        (int colourAcross, int colourDown) = (frame[10] >> 4, frame[10] & 0x0F);
        return across >= 2 * colourAcross && down >= 2 * colourDown;
    }
}
