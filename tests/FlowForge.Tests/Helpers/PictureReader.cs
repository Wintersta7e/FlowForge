using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.Jfif;
using MetadataExtractor.Formats.Png;
using SkiaSharp;

namespace FlowForge.Tests.Helpers;

/// <summary>
/// Reads pictures without the image library of the app, so no test asks that library whether it did well.
/// </summary>
public static class PictureReader
{
    /// <summary>The format the first bytes say, whatever the file is called: JPEG, PNG, WebP, GIF, BMP or TIFF.</summary>
    public static string Format(string path)
    {
        ReadOnlySpan<byte> file = File.ReadAllBytes(path);
        return file switch
        {
            [0xFF, 0xD8, 0xFF, ..] => "JPEG",
            [0x89, (byte)'P', (byte)'N', (byte)'G', ..] => "PNG",
            [(byte)'R', (byte)'I', (byte)'F', (byte)'F', _, _, _, _, (byte)'W', (byte)'E', (byte)'B', (byte)'P', ..] => "WebP",
            [(byte)'G', (byte)'I', (byte)'F', (byte)'8', ..] => "GIF",
            [(byte)'B', (byte)'M', ..] => "BMP",
            [(byte)'I', (byte)'I', 42 or 43, 0, ..] or [(byte)'M', (byte)'M', 0, 42 or 43, ..] => "TIFF",
            _ => throw new InvalidDataException($"No picture: {path} starts with {Convert.ToHexString(file[..Math.Min(12, file.Length)])}"),
        };
    }

    /// <summary>Width and height as stored; an orientation tag turns nothing.</summary>
    public static (int Width, int Height) Size(string path)
    {
        if (string.Equals(Format(path), "TIFF", StringComparison.Ordinal))
        {
            ExifIfd0Directory tags = ImageMetadataReader.ReadMetadata(path).OfType<ExifIfd0Directory>().First();
            return (tags.GetInt32(ExifDirectoryBase.TagImageWidth), tags.GetInt32(ExifDirectoryBase.TagImageHeight));
        }

        using SKCodec codec = Open(path);
        return (codec.Info.Width, codec.Info.Height);
    }

    /// <summary>
    /// The pixels as stored, colour profile and orientation not applied. Formats other than TIFF come as eight bits
    /// of red, green, blue and alpha; <see cref="Png16"/> reads all sixteen bits of a PNG.
    /// </summary>
    public static PictureSamples Pixels(string path)
    {
        if (string.Equals(Format(path), "TIFF", StringComparison.Ordinal))
        {
            return TiffPictureReader.Read(path);
        }

        using SKCodec codec = Open(path);
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        SKCodecResult result = codec.GetPixels(info, out byte[] pixels);
        return result == SKCodecResult.Success
            ? new PictureSamples(info.Width, info.Height, 4, 8, Array.ConvertAll(pixels, value => (ushort)value))
            : throw new InvalidDataException($"{path}: {result}");
    }

    /// <summary>How many pictures a GIF or WebP plays; 1 for one that stands still.</summary>
    public static int FrameCount(string path)
    {
        using SKCodec codec = Open(path);
        return Math.Max(1, codec.FrameCount);
    }

    /// <summary>
    /// The 64 divisors of a JPEG's table <paramref name="id"/>: 0 for the brightness, 1 for the colours. The standard
    /// brightness table adds up to 1858 at quality 75, 736 at 90 and 369 at 95.
    /// </summary>
    public static int[] JpegTable(string path, int id)
    {
        foreach (byte[] body in JpegSegments(path).Where(segment => segment.Marker == 0xDB).Select(segment => segment.Body))
        {
            for (int at = 0; at < body.Length;)
            {
                int size = body[at] >> 4 == 0 ? 1 : 2;
                if ((body[at] & 0x0F) == id)
                {
                    byte[] table = body[(at + 1)..(at + 1 + (64 * size))];
                    return [.. table.Chunk(size).Select(value => size == 1 ? value[0] : (value[0] << 8) | value[1])];
                }

                at += 1 + (64 * size);
            }
        }

        throw new InvalidDataException($"{path} has no quantisation table {id}");
    }

    /// <summary>The horizontal and vertical factors of each part of a JPEG: "2x2 1x1 1x1" is 4:2:0, "1x1 1x1 1x1" is 4:4:4.</summary>
    public static string JpegSampling(string path)
    {
        byte[] frame = JpegSegments(path).First(segment => segment.Marker is 0xC0 or 0xC1 or 0xC2).Body;
        return string.Join(' ', frame.Skip(6).Chunk(3).Select(part => $"{part[1] >> 4}x{part[1] & 0x0F}"));
    }

    public static bool WebpIsLossless(string path)
    {
        byte[] file = File.ReadAllBytes(path);
        for (int at = 12; at + 8 <= file.Length;)
        {
            string chunk = Encoding.ASCII.GetString(file, at, 4);
            if (chunk is "VP8L" or "VP8 ")
            {
                return string.Equals(chunk, "VP8L", StringComparison.Ordinal);
            }

            int length = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(at + 4));
            at += 8 + length + (length % 2);
        }

        throw new InvalidDataException($"{path} holds no still WebP picture");
    }

    /// <summary>Bits per sample and colour type: 0 grey, 2 colour, 3 palette, 4 grey with alpha, 6 colour with alpha.</summary>
    public static (int BitsPerSample, int ColourType) PngKind(string path)
    {
        byte[] header = PngChunks(File.ReadAllBytes(path)).First(chunk => string.Equals(chunk.Type, "IHDR", StringComparison.Ordinal)).Data;
        return (header[8], header[9]);
    }

    /// <summary>The filters a PNG's rows were written with, each once: 0 for none, 1 to 4 for the ways to predict a pixel.</summary>
    public static int[] PngFilters(string path)
    {
        (int bits, int colourType) = PngKind(path);
        int channels = colourType switch { 0 or 3 => 1, 2 => 3, 4 => 2, _ => 4 };
        (int width, int height) = Size(path);
        byte[] row = new byte[((width * channels * bits) + 7) / 8];
        using ZLibStream zlib = Unpacked(PngChunks(File.ReadAllBytes(path)));
        var filters = new SortedSet<int>();
        for (int y = 0; y < height; y++)
        {
            filters.Add(zlib.ReadByte());
            zlib.ReadExactly(row);
        }

        return [.. filters];
    }

    /// <summary>The pixels of a PNG with sixteen bits per sample, which the other tools here cut down to eight.</summary>
    public static PictureSamples Png16(string path)
    {
        (int bits, int colourType) = PngKind(path);
        IReadOnlyList<(string Type, byte[] Data)> chunks = PngChunks(File.ReadAllBytes(path));
        byte[] header = chunks[0].Data;
        if (bits != 16 || header[12] != 0)
        {
            throw new NotSupportedException($"{path}: {bits} bits per sample, interlacing {header[12]}");
        }

        (int width, int height) = (BinaryPrimitives.ReadInt32BigEndian(header), BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(4)));
        int channels = colourType switch { 0 => 1, 2 => 3, 4 => 2, _ => 4 };
        int step = channels * 2;
        using ZLibStream zlib = Unpacked(chunks);
        byte[] above = new byte[width * step];
        ushort[] values = new ushort[width * height * channels];
        for (int y = 0; y < height; y++)
        {
            int filter = zlib.ReadByte();
            byte[] row = new byte[above.Length];
            zlib.ReadExactly(row);
            for (int i = 0; i < row.Length; i++)
            {
                (int left, int up, int corner) = (i < step ? 0 : row[i - step], above[i], i < step ? 0 : above[i - step]);
                row[i] += (byte)(filter switch
                {
                    0 => 0,
                    1 => left,
                    2 => up,
                    3 => (left + up) / 2,
                    4 => Nearest(left, up, corner),
                    _ => throw new InvalidDataException($"{path}: filter {filter} in row {y}"),
                });
            }

            for (int i = 0; i < width * channels; i++)
            {
                values[(y * width * channels) + i] = BinaryPrimitives.ReadUInt16BigEndian(row.AsSpan(i * 2));
            }

            above = row;
        }

        return new PictureSamples(width, height, channels, 16, values);
    }

    /// <summary>The resolution a JPEG, PNG or TIFF states, in dots per inch whatever unit the format counts in.</summary>
    public static (int Horizontal, int Vertical) DotsPerInch(string path)
    {
        IReadOnlyList<MetadataExtractor.Directory> directories = ImageMetadataReader.ReadMetadata(path);
        switch (Format(path))
        {
            // A JPEG without the JFIF header states it in its EXIF block, where a TIFF does.
            case "JPEG" when directories.OfType<JfifDirectory>().FirstOrDefault() is { } jfif:
                return PerInch(jfif, JfifDirectory.TagResX, JfifDirectory.TagResY, jfif.GetInt32(JfifDirectory.TagUnits) switch { 1 => 1, 2 => 2.54, _ => 0 });
            case "PNG":
                PngDirectory png = directories.OfType<PngDirectory>().First(d => d.ContainsTag(PngDirectory.TagPixelsPerUnitX));
                return PerInch(png, PngDirectory.TagPixelsPerUnitX, PngDirectory.TagPixelsPerUnitY, png.GetInt32(PngDirectory.TagUnitSpecifier) == 1 ? 0.0254 : 0);
            case "JPEG" or "TIFF":
                ExifIfd0Directory tiff = directories.OfType<ExifIfd0Directory>().First();
                return PerInch(tiff, ExifDirectoryBase.TagXResolution, ExifDirectoryBase.TagYResolution, tiff.GetInt32(ExifDirectoryBase.TagResolutionUnit) switch { 2 => 1, 3 => 2.54, _ => 0 });
            default:
                throw new NotSupportedException($"{path} states no resolution of its own");
        }
    }

    private static (int Horizontal, int Vertical) PerInch(MetadataExtractor.Directory directory, int tagX, int tagY, double factor) =>
        factor == 0
            ? throw new InvalidDataException("The file gives a ratio, no resolution")
            : ((int)Math.Round(directory.GetDouble(tagX) * factor), (int)Math.Round(directory.GetDouble(tagY) * factor));

    // From memory: a codec that reads the path itself keeps the file open.
    private static SKCodec Open(string path)
    {
        using var data = SKData.CreateCopy(File.ReadAllBytes(path));
        return SKCodec.Create(data) ?? throw new InvalidDataException($"No picture this reader opens: {path}");
    }

    // Everything before the compressed pixels, which start at the marker 0xDA.
    private static List<(byte Marker, byte[] Body)> JpegSegments(string path)
    {
        byte[] file = File.ReadAllBytes(path);
        var segments = new List<(byte Marker, byte[] Body)>();
        int at = 2;
        while (file[at + 1] != 0xDA)
        {
            int length = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(at + 2));
            segments.Add((file[at + 1], file[(at + 4)..(at + 2 + length)]));
            at += 2 + length;
        }

        return segments;
    }

    /// <summary>The parts of a PNG file, in its order.</summary>
    public static IReadOnlyList<(string Type, byte[] Data)> PngChunks(byte[] file)
    {
        var chunks = new List<(string Type, byte[] Data)>();
        for (int at = 8; at < file.Length;)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(at));
            chunks.Add((Encoding.ASCII.GetString(file, at + 4, 4), file[(at + 8)..(at + 8 + length)]));
            at += 12 + length;
        }

        return chunks;
    }

    private static ZLibStream Unpacked(IReadOnlyList<(string Type, byte[] Data)> chunks)
    {
        byte[] packed = [.. chunks.Where(chunk => string.Equals(chunk.Type, "IDAT", StringComparison.Ordinal)).SelectMany(chunk => chunk.Data)];
        return new ZLibStream(new MemoryStream(packed), CompressionMode.Decompress);
    }

    // PNG's fourth filter: whichever of the three neighbours is nearest to left + up - corner.
    private static int Nearest(int left, int up, int corner)
    {
        int guess = left + up - corner;
        (int toLeft, int toUp, int toCorner) = (Math.Abs(guess - left), Math.Abs(guess - up), Math.Abs(guess - corner));
        return toLeft <= toUp && toLeft <= toCorner ? left : toUp <= toCorner ? up : corner;
    }
}
