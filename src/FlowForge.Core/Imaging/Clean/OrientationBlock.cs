using System.Buffers.Binary;

namespace FlowForge.Core.Imaging.Clean;

/// <summary>The one thing a cleaned picture keeps of its EXIF block: which way up it is shown.</summary>
internal static class OrientationBlock
{
    private const int OrientationTag = 0x0112;
    private const int EntrySize = 12;

    /// <summary>What a JPEG puts before the block; some programs put it into a WebP too.</summary>
    internal static ReadOnlySpan<byte> JpegName => "Exif\0\0"u8;

    /// <summary>The turn all EXIF blocks of a file agree on.</summary>
    /// <param name="known">The turn found in the blocks before this one; null when they gave none.</param>
    /// <param name="block">The block, with or without <see cref="JpegName"/> before it.</param>
    /// <returns>2 to 8; null for a picture that is shown as it is stored.</returns>
    /// <exception cref="InvalidDataException">The file says two different things, or one nobody can read.</exception>
    internal static int? Merge(int? known, ReadOnlySpan<byte> block)
    {
        int? turn = known;
        foreach (int found in Read(block.StartsWith(JpegName) ? block[JpegName.Length..] : block))
        {
            if (turn is { } other && other != found)
            {
                throw new InvalidDataException($"two orientations, {other} and {found}");
            }

            turn = found;
        }

        return turn;
    }

    /// <summary>A whole EXIF block that holds the orientation and nothing else.</summary>
    internal static byte[] Create(int orientation) =>
    [
        0x49, 0x49, 0x2A, 0, 8, 0, 0, 0, 1, 0, // Little-endian, the first directory at 8, one entry
        0x12, 0x01, 3, 0, 1, 0, 0, 0, (byte)orientation, 0, 0, 0, // The orientation, one short number
        0, 0, 0, 0, // No further directory
    ];

    // Every turn the first directory names. Where the block is broken off, what stands before the break counts.
    private static List<int> Read(ReadOnlySpan<byte> block)
    {
        var turns = new List<int>();
        bool littleEndian = block.StartsWith("II"u8);
        if (block.Length < 8 || (!littleEndian && !block.StartsWith("MM"u8)))
        {
            return turns;
        }

        uint directory = Number(block[4..], 4, littleEndian);
        if (directory > block.Length - 2)
        {
            return turns;
        }

        uint entries = Number(block[(int)directory..], 2, littleEndian);
        ReadOnlySpan<byte> rest = block[((int)directory + 2)..];
        for (; entries > 0 && rest.Length >= EntrySize; entries--, rest = rest[EntrySize..])
        {
            if (Number(rest, 2, littleEndian) != OrientationTag)
            {
                continue;
            }

            // 0 is what some cameras write when they do not know.
            uint turn = Number(rest[2..], 2, littleEndian) switch
            {
                3 => Number(rest[8..], 2, littleEndian),
                4 => Number(rest[8..], 4, littleEndian),
                uint type => throw new InvalidDataException($"an orientation of type {type}"),
            };
            if (turn is >= 2 and <= 8)
            {
                turns.Add((int)turn);
            }
        }

        return turns;
    }

    private static uint Number(ReadOnlySpan<byte> at, int bytes, bool littleEndian) => (bytes, littleEndian) switch
    {
        (2, true) => BinaryPrimitives.ReadUInt16LittleEndian(at),
        (2, false) => BinaryPrimitives.ReadUInt16BigEndian(at),
        (_, true) => BinaryPrimitives.ReadUInt32LittleEndian(at),
        _ => BinaryPrimitives.ReadUInt32BigEndian(at),
    };
}
