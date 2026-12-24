using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using SkiaSharp;

namespace FlowForge.Tests.Helpers;

public static class TestFileFactory
{
    private static readonly SKColor CornflowerBlue = new(100, 149, 237);

    /// <summary>Creates a minimal valid JPEG image at the specified path.</summary>
    public static void CreateTestImage(string filePath, int width = 100, int height = 100) =>
        SavePlain(filePath, width, height, SKEncodedImageFormat.Jpeg);

    /// <summary>Creates a minimal valid PNG image at the specified path.</summary>
    public static void CreateTestPng(string filePath, int width = 100, int height = 100) =>
        SavePlain(filePath, width, height, SKEncodedImageFormat.Png);

    /// <summary>Creates a minimal valid BMP image at the specified path: 24 bits per pixel, bottom row first.</summary>
    public static void CreateTestBmp(string filePath, int width = 100, int height = 100)
    {
        const int headerLength = 54;
        int stride = ((width * 3) + 3) / 4 * 4;
        byte[] file = new byte[headerLength + (stride * height)];
        "BM"u8.CopyTo(file);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(2), file.Length);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(10), headerLength);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(18), width);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(22), height);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(26), 1);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(28), 24);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int at = headerLength + (y * stride) + (x * 3);
                (file[at], file[at + 1], file[at + 2]) = (CornflowerBlue.Blue, CornflowerBlue.Green, CornflowerBlue.Red);
            }
        }

        CreateFolderOf(filePath);
        File.WriteAllBytes(filePath, file);
    }

    /// <summary>Creates a JPEG whose EXIF block holds the given texts and nothing else.</summary>
    public static void CreateTaggedImage(
        string filePath, int width, int height, string? camera = null, string? dateTaken = null, string? latitudeRef = null)
    {
        CreateTestImage(filePath, width, height);
        byte[] picture = File.ReadAllBytes(filePath);
        byte[] exif = ExifBlock(camera, dateTaken, latitudeRef);
        byte[] marker = [0xFF, 0xE1, 0, 0, .. "Exif\0\0"u8];
        BinaryPrimitives.WriteUInt16BigEndian(marker.AsSpan(2), (ushort)(marker.Length - 2 + exif.Length));
        int afterJfif = 4 + BinaryPrimitives.ReadUInt16BigEndian(picture.AsSpan(4));
        File.WriteAllBytes(filePath, [.. picture[..afterJfif], .. marker, .. exif, .. picture[afterJfif..]]);
    }

    /// <summary>
    /// Sets the resolution of a JPEG or PNG made here. <paramref name="unit"/> is the format's own number:
    /// 1 is per inch and 2 per centimetre in a JPEG, 1 is per metre in a PNG.
    /// </summary>
    public static void SetResolution(string filePath, byte unit, ushort density)
    {
        byte[] picture = File.ReadAllBytes(filePath);
        if (picture[0] == 0xFF)
        {
            picture[13] = unit;
            BinaryPrimitives.WriteUInt16BigEndian(picture.AsSpan(14), density);
            BinaryPrimitives.WriteUInt16BigEndian(picture.AsSpan(16), density);
            File.WriteAllBytes(filePath, picture);
            return;
        }

        const int afterHeader = 33;
        byte[] chunk = [0, 0, 0, 9, .. "pHYs"u8, 0, 0, 0, 0, 0, 0, 0, 0, unit, 0, 0, 0, 0];
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(8), density);
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(12), density);
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(17), PngChecksum(chunk.AsSpan(4, 13)));
        File.WriteAllBytes(filePath, [.. picture[..afterHeader], .. chunk, .. picture[afterHeader..]]);
    }

    /// <summary>
    /// Creates a JPEG landscape: a sky that fades towards the horizon, a sun and two ranges of hills.
    /// <paramref name="seed"/>, 1 to 5, moves the sun and the hills and changes the light. With
    /// <paramref name="fullColour"/> the colours keep every pixel (4:4:4), else every second one (4:2:0).
    /// <paramref name="grain"/> is how far each pixel strays at most, as it does in a photo from a camera.
    /// </summary>
    public static void CreatePhoto(string filePath, int width, int height, int seed, int quality = 75, bool fullColour = false, int grain = 0)
    {
        var skyTop = new Vector3(60, 110 + (10 * seed), 180);
        var skyLow = new Vector3(250, 220 - (10 * seed), 150 + (10 * seed));
        var farHill = new Vector3(90, 110, 120);
        var nearHill = new Vector3(40, 70 + (5 * seed), 45);
        float horizon = height * 0.62f;
        var sun = new Vector2(width * (0.1f + (0.15f * seed)), height * 0.35f);
        float sunRadius = Math.Min(width, height) * 0.06f;

        var pixels = new SKColor[width * height];
        uint state = (uint)seed;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                float turn = (float)x / width * MathF.Tau;
                float farEdge = horizon + (height * 0.06f * MathF.Sin((turn * 1.5f) + seed));
                float nearEdge = horizon + (height * (0.16f + (0.05f * MathF.Sin(turn + (seed * 2)))));
                var colour = Vector3.Lerp(skyTop, skyLow, Math.Min(1, y / horizon));
                float glow = sunRadius / Math.Max(sunRadius, Vector2.Distance(sun, new Vector2(x, y)));
                colour = Vector3.Lerp(colour, new Vector3(255, 244, 214), glow * glow);
                if (y > nearEdge)
                {
                    colour = nearHill * (1 - (0.5f * (y - nearEdge) / height));
                }
                else if (y > farEdge)
                {
                    colour = farHill;
                }

                if (grain > 0)
                {
                    state = (state * 1_664_525) + 1_013_904_223;
                    colour = Vector3.Clamp(colour + new Vector3((((state >> 16) / 65535f * 2) - 1) * grain), Vector3.Zero, new Vector3(255));
                }

                pixels[(y * width) + x] = new SKColor((byte)colour.X, (byte)colour.Y, (byte)colour.Z);
            }
        }

        Save(filePath, width, pixels, SKEncodedImageFormat.Jpeg, quality, fullColour);
    }

    /// <summary>Creates a 64x64 JPEG or PNG, by its name, of random coloured pixels; one seed gives one picture.</summary>
    public static void CreateNoise(string filePath, int seed)
    {
        const int side = 64;
        var pixels = new SKColor[side * side];
        uint state = (uint)seed;
        for (int i = 0; i < pixels.Length; i++)
        {
            state = (state * 1_664_525) + 1_013_904_223;
            pixels[i] = new SKColor((byte)(state >> 24), (byte)(state >> 16), (byte)(state >> 8));
        }

        bool png = string.Equals(Path.GetExtension(filePath), ".png", StringComparison.OrdinalIgnoreCase);
        Save(filePath, side, pixels, png ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg);
    }

    /// <summary>Creates a PNG with sixteen bits per sample: one channel is grey, four are colour and alpha.</summary>
    public static void CreatePng16(string filePath, int width, int height, int channels, Func<int, int, int, ushort> value)
    {
        byte[] rows = new byte[height * (1 + (width * channels * 2))];
        int at = 0;
        for (int y = 0; y < height; y++)
        {
            at++; // The filter of the row: none.
            for (int i = 0; i < width * channels; i++, at += 2)
            {
                BinaryPrimitives.WriteUInt16BigEndian(rows.AsSpan(at), value(i / channels, y, i % channels));
            }
        }

        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(rows);
        }

        byte[] header = [0, 0, 0, 0, 0, 0, 0, 0, 16, (byte)(channels == 1 ? 0 : 6), 0, 0, 0];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        CreateFolderOf(filePath);
        File.WriteAllBytes(
            filePath, [0x89, .. "PNG\r\n"u8, 0x1A, 0x0A, .. PngChunk("IHDR"u8, header), .. PngChunk("IDAT"u8, packed.ToArray()), .. PngChunk("IEND"u8, [])]);
    }

    /// <summary>Creates multiple test images in a directory.</summary>
    public static void CreateTestImages(string directory, params string[] fileNames)
    {
        Directory.CreateDirectory(directory);
        foreach (string fileName in fileNames)
        {
            string ext = Path.GetExtension(fileName).ToLowerInvariant();
            string filePath = Path.Combine(directory, fileName);
            if (string.Equals(ext, ".png", StringComparison.Ordinal))
            {
                CreateTestPng(filePath);
            }
            else
            {
                CreateTestImage(filePath);
            }
        }
    }

    /// <summary>Creates a 24-byte BigTIFF header whose first IFD claims 2^63-1 entries.</summary>
    public static void CreateBigTiffHeader(string filePath, bool bigEndian = false)
    {
        string? dir = Path.GetDirectoryName(filePath);
        if (dir != null)
        {
            Directory.CreateDirectory(dir);
        }

        byte[] header = bigEndian
            ? new byte[] { 0x4D, 0x4D, 0x00, 0x2B, 0x00, 0x08, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x10, 0x7F, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF }
            : new byte[] { 0x49, 0x49, 0x2B, 0x00, 0x08, 0x00, 0x00, 0x00, 0x10, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x7F };
        File.WriteAllBytes(filePath, header);
    }

    /// <summary>
    /// Creates a one-bit, 4096x16 little-endian TIFF whose <paramref name="tiled"/> form has 16x16 tiles.
    /// The image data is all zeros, so no fax decoder gets as far as writing a row.
    /// </summary>
    public static void CreateFaxTiff(string filePath, ushort compression, bool tiled = true, bool withBitsPerSample = true)
    {
        const uint dataLength = 64;
        List<(ushort Tag, uint Value)> tags = [(256, 4096), (257, 16)];
        if (withBitsPerSample)
        {
            tags.Add((258, 1));
        }

        tags.AddRange([(259, compression), (262, 0)]);
        uint dataOffset = (uint)(8 + 2 + (12 * (tags.Count + (tiled ? 4 : 3))) + 4);
        tags.AddRange(tiled
            ? [(322, 16), (323, 16), (324, dataOffset), (325, dataLength)]
            : [(273, dataOffset), (278, 16), (279, dataLength)]);

        using FileStream stream = File.Create(filePath);
        using BinaryWriter writer = new(stream);
        writer.Write([0x49, 0x49, 0x2A, 0x00, 0x08, 0x00, 0x00, 0x00]);
        writer.Write((ushort)tags.Count);
        foreach ((ushort tag, uint value) in tags)
        {
            bool isShort = tag is 258 or 259 or 262;
            writer.Write(tag);
            writer.Write((ushort)(isShort ? 3 : 4));
            writer.Write(1u);
            writer.Write(value);
        }

        writer.Write(0u);
        writer.Write(new byte[dataLength]);
    }

    /// <summary>Returns the path of a committed image fixture copied to the test output; throws when it is absent.</summary>
    public static string ImageFixturePath(string fileName)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "fixtures", "images", fileName);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Image fixture not found: {path}", path);
        }

        return path;
    }

    private static void SavePlain(string filePath, int width, int height, SKEncodedImageFormat format)
    {
        var pixels = new SKColor[width * height];
        Array.Fill(pixels, CornflowerBlue);
        Save(filePath, width, pixels, format);
    }

    private static void Save(string filePath, int width, SKColor[] pixels, SKEncodedImageFormat format, int quality = 75, bool fullColour = false)
    {
        CreateFolderOf(filePath);
        using SKBitmap bitmap = new(new SKImageInfo(width, pixels.Length / width, SKColorType.Rgba8888, SKAlphaType.Opaque)) { Pixels = pixels };
        using SKPixmap pixmap = bitmap.PeekPixels();
        SKJpegEncoderDownsample colours = fullColour ? SKJpegEncoderDownsample.Downsample444 : SKJpegEncoderDownsample.Downsample420;
        using SKData data = format == SKEncodedImageFormat.Jpeg
            ? pixmap.Encode(new SKJpegEncoderOptions(quality, colours, SKJpegEncoderAlphaOption.Ignore))
            : pixmap.Encode(format, quality);
        File.WriteAllBytes(filePath, data.ToArray());
    }

    private static void CreateFolderOf(string filePath)
    {
        string? dir = Path.GetDirectoryName(filePath);
        if (dir != null)
        {
            Directory.CreateDirectory(dir);
        }
    }

    // A little-endian TIFF block: the main directory, then the one of the exposure, then the one of the position.
    private static byte[] ExifBlock(string? camera, string? dateTaken, string? latitudeRef)
    {
        const uint mainStart = 8;
        uint exposureStart = mainStart + (uint)Main(0, 0).Length;
        byte[] exposure = ExifDirectory(exposureStart, (0x9003, dateTaken, null));
        uint positionStart = exposureStart + (uint)exposure.Length;
        byte[] position = ExifDirectory(positionStart, (0x0001, latitudeRef, null));
        return [0x49, 0x49, 0x2A, 0, 8, 0, 0, 0, .. Main(exposureStart, positionStart), .. exposure, .. position];

        byte[] Main(uint toExposure, uint toPosition) =>
            ExifDirectory(mainStart, (0x0110, camera, null), (0x8769, null, toExposure), (0x8825, null, toPosition));
    }

    /// <summary>One directory of an EXIF block: an entry is a text or a pointer; one with neither is left out.</summary>
    private static byte[] ExifDirectory(uint start, params (ushort Tag, string? Text, uint? Pointer)[] entries)
    {
        var present = entries.Where(entry => entry.Text is not null || entry.Pointer is not null).ToList();
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        using var texts = new MemoryStream();
        uint textStart = start + 2 + (12 * (uint)present.Count) + 4;
        writer.Write((ushort)present.Count);
        foreach ((ushort tag, string? text, uint? pointer) in present)
        {
            byte[] value = text is null ? BitConverter.GetBytes(pointer!.Value) : Encoding.ASCII.GetBytes(text + '\0');
            writer.Write(tag);
            writer.Write((ushort)(text is null ? 4 : 2));
            writer.Write(text is null ? 1u : (uint)value.Length);
            if (value.Length <= 4)
            {
                writer.Write([.. value, .. new byte[4 - value.Length]]);
            }
            else
            {
                writer.Write(textStart + (uint)texts.Length);
                texts.Write(value);
            }
        }

        writer.Write(0u);
        writer.Write(texts.ToArray());
        return stream.ToArray();
    }

    private static byte[] PngChunk(ReadOnlySpan<byte> type, byte[] data)
    {
        byte[] chunk = [0, 0, 0, 0, .. type, .. data, 0, 0, 0, 0];
        BinaryPrimitives.WriteInt32BigEndian(chunk, data.Length);
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(chunk.Length - 4), PngChecksum(chunk.AsSpan(4, 4 + data.Length)));
        return chunk;
    }

    /// <summary>The checksum a PNG chunk ends with, over its type and its data.</summary>
    public static uint PngChecksum(ReadOnlySpan<byte> typeAndData)
    {
        uint sum = uint.MaxValue;
        foreach (byte value in typeAndData)
        {
            sum ^= value;
            for (int bit = 0; bit < 8; bit++)
            {
                sum = (sum & 1) == 0 ? sum >> 1 : (sum >> 1) ^ 0xEDB88320;
            }
        }

        return ~sum;
    }
}
