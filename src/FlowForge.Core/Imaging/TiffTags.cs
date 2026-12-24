using System.Buffers.Binary;

namespace FlowForge.Core.Imaging;

/// <summary>How the first picture of a TIFF or BigTIFF is packed, as far as it decides how strictly it is read.</summary>
/// <param name="Compression">The number the TIFF standard gives the packing; 1, uncompressed, when the tag is missing.</param>
/// <param name="Tiled">True when the pixels lie in tiles rather than strips.</param>
internal sealed record TiffTags(int Compression, bool Tiled)
{
    private const int CompressionTag = 259;
    private const int TileWidthTag = 322;

    internal static TiffTags Read(ReadOnlySpan<byte> file)
    {
        var found = new TiffTags(Compression: 1, Tiled: false);
        if (file.Length < 8)
        {
            return found;
        }

        bool littleEndian = file[0] == (byte)'I';
        bool big = Number(file, 2, 2, littleEndian) == 43;
        (int countSize, uint entrySize, uint valueAt) = big ? (8, 20u, 12u) : (2, 12u, 8u);
        ulong directory = (big ? Number(file, 8, 8, littleEndian) : Number(file, 4, 4, littleEndian)) ?? 0;
        ulong entries = Number(file, directory, countSize, littleEndian) ?? 0;
        ulong at = directory + (ulong)countSize;
        for (ulong i = 0; i < Math.Min(entries, ushort.MaxValue) && Number(file, at, 2, littleEndian) is { } tag; i++, at += entrySize)
        {
            if (tag == CompressionTag)
            {
                found = found with { Compression = (int)(Number(file, at + valueAt, 2, littleEndian) ?? 0) };
            }
            else if (tag == TileWidthTag)
            {
                found = found with { Tiled = true };
            }
        }

        return found;
    }

    private static ulong? Number(ReadOnlySpan<byte> file, ulong at, int bytes, bool littleEndian)
    {
        if (at > (ulong)file.Length || (ulong)file.Length - at < (ulong)bytes)
        {
            return null;
        }

        ReadOnlySpan<byte> value = file.Slice((int)at, bytes);
        return (bytes, littleEndian) switch
        {
            (2, true) => BinaryPrimitives.ReadUInt16LittleEndian(value),
            (2, false) => BinaryPrimitives.ReadUInt16BigEndian(value),
            (4, true) => BinaryPrimitives.ReadUInt32LittleEndian(value),
            (4, false) => BinaryPrimitives.ReadUInt32BigEndian(value),
            (_, true) => BinaryPrimitives.ReadUInt64LittleEndian(value),
            (_, false) => BinaryPrimitives.ReadUInt64BigEndian(value),
        };
    }
}
