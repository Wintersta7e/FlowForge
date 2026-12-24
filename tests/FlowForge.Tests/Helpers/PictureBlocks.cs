using System.Buffers.Binary;
using System.Text;

namespace FlowForge.Tests.Helpers;

/// <summary>Builds JPEG, PNG and WebP files block by block, for tests of what may be in them.</summary>
public static class PictureBlocks
{
    /// <summary>A JPEG segment: 0xFF, the marker, the length and the body.</summary>
    public static byte[] Segment(byte marker, params byte[] body) =>
        [0xFF, marker, (byte)((body.Length + 2) >> 8), (byte)(body.Length + 2), .. body];

    /// <summary>A PNG chunk with its checksum.</summary>
    public static byte[] Chunk(string type, params byte[] data)
    {
        byte[] chunk = [0, 0, 0, 0, .. Text(type), .. data, 0, 0, 0, 0];
        BinaryPrimitives.WriteInt32BigEndian(chunk, data.Length);
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(chunk.Length - 4), TestFileFactory.PngChecksum(chunk.AsSpan(4, 4 + data.Length)));
        return chunk;
    }

    /// <summary>
    /// A PNG that says it plays <paramref name="frames"/> pictures. The still one is the first of them, or it stands apart
    /// and a frame of its own follows.
    /// </summary>
    public static byte[] AnimatedPng(byte[] still, uint frames, bool stillIsFrame)
    {
        IReadOnlyList<(string Type, byte[] Data)> parts = PictureReader.PngChunks(still);
        byte[] size = parts[0].Data[..8];
        byte[] pixels = [.. parts.Where(part => part.Type is "IDAT").SelectMany(part => part.Data)];
        byte[] count = new byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(count, frames);

        // Its number, its size, no offset, a tenth of a second, and nothing special about how it is drawn.
        byte[] frame = Chunk("fcTL", [0, 0, 0, 0, .. size, .. new byte[8], 0, 1, 0, 10, 0, 0]);
        byte[] picture = Chunk("IDAT", pixels);
        return
        [
            .. still[..8],
            .. parts.TakeWhile(part => part.Type is not "IDAT").SelectMany(part => Chunk(part.Type, part.Data)),
            .. Chunk("acTL", count),
            .. stillIsFrame ? [.. frame, .. picture] : (byte[])[.. picture, .. frame, .. Chunk("fdAT", [0, 0, 0, 1, .. pixels])],
            .. Chunk("IEND"),
        ];
    }

    /// <summary>A WebP chunk, filled up to an even length.</summary>
    public static byte[] RiffChunk(string type, params byte[] data) =>
        [.. Text(type), .. BitConverter.GetBytes(data.Length), .. data, .. new byte[data.Length % 2]];

    /// <summary>A WebP file of these chunks.</summary>
    public static byte[] Riff(params byte[][] chunks)
    {
        byte[] body = [.. "WEBP"u8, .. chunks.SelectMany(chunk => chunk)];
        return [.. "RIFF"u8, .. BitConverter.GetBytes(body.Length), .. body];
    }

    /// <summary>The chunks of a WebP file, each with its header and filling byte.</summary>
    public static IReadOnlyList<byte[]> RiffChunks(byte[] file)
    {
        var chunks = new List<byte[]>();
        for (int at = 12; at < file.Length;)
        {
            int length = BitConverter.ToInt32(file, at + 4);
            int end = at + 8 + length + (length % 2);
            chunks.Add(file[at..end]);
            at = end;
        }

        return chunks;
    }

    /// <summary>An EXIF block, without the name a JPEG puts before it: the orientation, and a description if there is one.</summary>
    public static byte[] Exif(int orientation, string? description = null, bool bigEndian = false)
    {
        byte[] text = description is null ? [] : [.. Text(description), 0];
        int entries = description is null ? 1 : 2;
        var block = new List<byte>(bigEndian ? "MM"u8.ToArray() : "II"u8.ToArray());
        Add(42, 2);
        Add(8, 4);
        Add(entries, 2);
        if (description is not null)
        {
            Add(0x010E, 2);
            Add(2, 2);
            Add(text.Length, 4);
            Add(8 + 2 + (12 * entries) + 4, 4);
        }

        Add(0x0112, 2);
        Add(3, 2);
        Add(1, 4);
        Add(orientation, 2);
        Add(0, 2);
        Add(0, 4);
        return [.. block, .. text];

        void Add(int value, int bytes)
        {
            byte[] number = BitConverter.GetBytes(value)[..bytes];
            block.AddRange(bigEndian ? number.Reverse() : number);
        }
    }

    public static byte[] Text(string text) => Encoding.Latin1.GetBytes(text);
}
