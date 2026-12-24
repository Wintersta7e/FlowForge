using System.Buffers.Binary;

namespace FlowForge.Core.Imaging;

/// <summary>
/// Counts the pixels the data of a GIF really holds. The picture library stops where the data stops, and when that
/// is at a clean end it leaves the rest of the picture empty without a word.
/// </summary>
internal static class GifPixels
{
    private const int MostCodes = 4096;

    /// <summary>True when the first picture of the file has data for every one of its pixels.</summary>
    internal static bool AreAllThere(ReadOnlySpan<byte> file)
    {
        int at = 13 + ColourTableLength(file[10]);
        while (at < file.Length)
        {
            if (file[at] == 0x21)
            {
                at = EndOfBlocks(file, at + 2);
            }
            else if (file[at] == 0x2C && at + 10 < file.Length)
            {
                long wanted = (long)BinaryPrimitives.ReadUInt16LittleEndian(file[(at + 5)..]) * BinaryPrimitives.ReadUInt16LittleEndian(file[(at + 7)..]);
                int data = at + 10 + ColourTableLength(file[at + 9]);
                return data < file.Length && CountPixels(file[(data + 1)..], file[data], wanted) >= wanted;
            }
            else
            {
                return false;
            }
        }

        return false;
    }

    private static int ColourTableLength(byte flags) => (flags & 0x80) == 0 ? 0 : 3 << ((flags & 0x07) + 1);

    // Blocks of at most 255 bytes, each with its length before it; an empty one ends the row.
    private static int EndOfBlocks(ReadOnlySpan<byte> file, int at)
    {
        while (at < file.Length && file[at] != 0)
        {
            at += 1 + file[at];
        }

        return at + 1;
    }

    // The codes are read as a decoder reads them, but only how many pixels each stands for is kept.
    private static long CountPixels(ReadOnlySpan<byte> blocks, int bitsPerPixel, long wanted)
    {
        if (bitsPerPixel is < 1 or > 11)
        {
            return 0;
        }

        int clear = 1 << bitsPerPixel;
        int[] pixelsOf = new int[MostCodes];
        Array.Fill(pixelsOf, 1, 0, clear);
        int next = clear + 2;
        int codeLength = bitsPerPixel + 1;
        int previous = -1;
        long pixels = 0;
        uint bits = 0;
        int held = 0;
        for (int block = 0; block < blocks.Length && blocks[block] != 0; block += 1 + blocks[block])
        {
            foreach (byte value in blocks.Slice(block + 1, Math.Min(blocks[block], blocks.Length - block - 1)))
            {
                bits |= (uint)value << held;
                held += 8;
                while (held >= codeLength)
                {
                    int code = (int)(bits & ((1u << codeLength) - 1));
                    bits >>= codeLength;
                    held -= codeLength;
                    if (code == clear)
                    {
                        (next, codeLength, previous) = (clear + 2, bitsPerPixel + 1, -1);
                        continue;
                    }

                    if (code == clear + 1 || code > next || (code == next && previous < 0))
                    {
                        return pixels;
                    }

                    if (previous >= 0 && next < MostCodes)
                    {
                        pixelsOf[next++] = pixelsOf[previous] + 1;
                        codeLength += next == 1 << codeLength && codeLength < 12 ? 1 : 0;
                    }

                    pixels += pixelsOf[code];
                    if (pixels >= wanted)
                    {
                        return pixels;
                    }

                    previous = code;
                }
            }
        }

        return pixels;
    }
}
