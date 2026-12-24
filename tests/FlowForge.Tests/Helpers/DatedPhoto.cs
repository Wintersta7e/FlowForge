using System.Buffers.Binary;
using System.Text;

namespace FlowForge.Tests.Helpers;

/// <summary>Files of every kind a photo comes in, with the dates a test asks for in their EXIF block.</summary>
internal static class DatedPhoto
{
    /// <summary>A little-endian EXIF block. Each date goes where cameras put it; that of the small preview has a directory of its own.</summary>
    public static byte[] Exif(string? original = null, string? digitized = null, string? changed = null, string? preview = null, string? xmp = null)
    {
        byte[] main = Directory(8, 0, 0, (0x0132, changed), (0x02BC, xmp), (0x8769, null));
        uint exposureAt = 8 + (uint)main.Length;
        byte[] exposure = Directory(exposureAt, 0, 0, (0x9003, original), (0x9004, digitized));
        uint previewAt = exposureAt + (uint)exposure.Length;
        main = Directory(8, exposureAt, preview is null ? 0 : previewAt, (0x0132, changed), (0x02BC, xmp), (0x8769, null));
        return [.. "II*\0"u8, 8, 0, 0, 0, .. main, .. exposure, .. preview is null ? [] : Directory(previewAt, 0, 0, (0x0132, preview), (0x9003, preview))];
    }

    public static void Jpeg(string path, string? original = null, string? digitized = null, string? changed = null, string? preview = null, int size = 8)
    {
        TestFileFactory.CreateTestImage(path, size, size);
        byte[] picture = File.ReadAllBytes(path);
        byte[] exif = [.. "Exif\0\0"u8, .. Exif(original, digitized, changed, preview)];
        byte[] marker = [0xFF, 0xE1, 0, 0];
        BinaryPrimitives.WriteUInt16BigEndian(marker.AsSpan(2), (ushort)(exif.Length + 2));
        File.WriteAllBytes(path, [.. picture[..2], .. marker, .. exif, .. picture[2..]]);
    }

    public static void Png(string path, byte[] exif, int size = 8)
    {
        TestFileFactory.CreateTestPng(path, size, size);
        byte[] picture = File.ReadAllBytes(path);
        byte[] chunk = [0, 0, 0, 0, .. "eXIf"u8, .. exif, 0, 0, 0, 0];
        BinaryPrimitives.WriteInt32BigEndian(chunk, exif.Length);
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(chunk.Length - 4), TestFileFactory.PngChecksum(chunk.AsSpan(4, 4 + exif.Length)));
        File.WriteAllBytes(path, [.. picture[..33], .. chunk, .. picture[33..]]);
    }

    /// <summary>A WebP of the given chunks. Its picture is no picture, which nothing that reads a date looks at.</summary>
    public static byte[] Webp(params (string Type, byte[] Data)[] chunks)
    {
        using var file = new MemoryStream();
        file.Write("RIFF\0\0\0\0WEBP"u8);
        byte[] length = new byte[4];
        foreach ((string type, byte[] data) in chunks)
        {
            file.Write(Encoding.ASCII.GetBytes(type));
            BinaryPrimitives.WriteInt32LittleEndian(length, data.Length);
            file.Write(length);
            file.Write(data);
            file.Write(new byte[data.Length % 2]);
        }

        byte[] webp = file.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(webp.AsSpan(4), webp.Length - 8);
        return webp;
    }

    /// <summary>The boxes of a HEIC file with its EXIF block behind as many bytes as the picture is to have.</summary>
    public static byte[] Heic(byte[] exif, int picture = 0)
    {
        byte[] block = [0, 0, 0, 6, .. "Exif\0\0"u8, .. exif];
        byte[] start = Box("ftyp", [.. "heic\0\0\0\0mif1heic"u8]);
        byte[] meta = Meta(0);
        return [.. start, .. Meta((uint)(start.Length + meta.Length + 8 + picture)), .. Box("mdat", [.. new byte[picture], .. block])];

        byte[] Meta(uint at)
        {
            byte[] place = [0, 0, 0, 0, 0x44, 0, 0, 1, 0, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0];
            BinaryPrimitives.WriteUInt32BigEndian(place.AsSpan(14), at);
            BinaryPrimitives.WriteUInt32BigEndian(place.AsSpan(18), (uint)block.Length);
            return Box("meta",
            [
                0, 0, 0, 0,
                .. Box("hdlr", [0, 0, 0, 0, 0, 0, 0, 0, .. "pict"u8, .. new byte[13]]),
                .. Box("pitm", [0, 0, 0, 0, 0, 2]),
                .. Box("iinf", [0, 0, 0, 0, 0, 1, .. Box("infe", [2, 0, 0, 0, 0, 1, 0, 0, .. "Exif\0"u8])]),
                .. Box("iref", [0, 0, 0, 0, .. Box("cdsc", [0, 1, 0, 1, 0, 2])]),
                .. Box("iloc", place),
            ]);
        }
    }

    private static byte[] Box(string type, byte[] data)
    {
        byte[] box = [0, 0, 0, 0, .. Encoding.ASCII.GetBytes(type), .. data];
        BinaryPrimitives.WriteInt32BigEndian(box, box.Length);
        return box;
    }

    /// <summary>One directory: each entry is a text, left out when it is null, or for 0x8769 the way to the next directory.</summary>
    private static byte[] Directory(uint start, uint exposureAt, uint nextAt, params (ushort Tag, string? Text)[] entries)
    {
        (ushort Tag, string? Text)[] present = [.. entries.Where(entry => entry.Text is not null || entry.Tag == 0x8769)];
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        using var texts = new MemoryStream();
        uint textAt = start + 2 + (12 * (uint)present.Length) + 4;
        writer.Write((ushort)present.Length);
        foreach ((ushort tag, string? text) in present)
        {
            byte[] value = Encoding.Latin1.GetBytes(text + '\0');
            writer.Write(tag);
            writer.Write((ushort)(text is null ? 4 : 2));
            writer.Write(text is null ? 1u : (uint)value.Length);
            if (text is null)
            {
                writer.Write(exposureAt);
            }
            else if (value.Length <= 4)
            {
                writer.Write([.. value, .. new byte[4 - value.Length]]);
            }
            else
            {
                writer.Write(textAt + (uint)texts.Length);
                texts.Write(value);
            }
        }

        writer.Write(nextAt);
        writer.Write(texts.ToArray());
        return stream.ToArray();
    }
}
