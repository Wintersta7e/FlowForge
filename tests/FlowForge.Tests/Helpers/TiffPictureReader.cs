using System.Buffers.Binary;

namespace FlowForge.Tests.Helpers;

/// <summary>
/// Reads the pixels of the first picture of a TIFF: strips, uncompressed or LZW, 8 or 16 bits per sample, grey or
/// red-green-blue, with or without the predictor. Anything else is refused, never guessed.
/// </summary>
public static class TiffPictureReader
{
    private const int ImageWidth = 256;
    private const int ImageLength = 257;
    private const int BitsPerSample = 258;
    private const int Compression = 259;
    private const int PhotometricInterpretation = 262;
    private const int StripOffsets = 273;
    private const int SamplesPerPixel = 277;
    private const int StripByteCounts = 279;
    private const int PlanarConfiguration = 284;
    private const int Predictor = 317;
    private const int ExtraSamples = 338;

    public static PictureSamples Read(string path)
    {
        byte[] file = File.ReadAllBytes(path);
        bool little = file[0] == 'I';
        Require(U16(file, 2, little) == 42, "only classic TIFF");
        Dictionary<int, uint[]> tags = ReadTags(file, little);
        int width = (int)tags[ImageWidth][0];
        int height = (int)tags[ImageLength][0];
        int channels = (int)First(tags, SamplesPerPixel, 1);
        int bits = (int)First(tags, BitsPerSample, 1);
        uint compression = First(tags, Compression, 1);
        uint predictor = First(tags, Predictor, 1);
        uint photometric = First(tags, PhotometricInterpretation, 1);
        Require(bits is 8 or 16, $"{bits} bits per sample");
        Require(compression is 1 or 5, $"compression {compression}");
        Require(predictor is 1 or 2, $"predictor {predictor}");
        Require(channels <= 1 || First(tags, PlanarConfiguration, 1) == 1, "separate planes");
        Require((photometric <= 1 && channels <= 2) || (photometric == 2 && channels is 3 or 4), $"photometric interpretation {photometric} with {channels} samples");
        Require(First(tags, ExtraSamples, 2) != 1, "colours already multiplied by the alpha");

        int rowLength = width * channels * bits / 8;
        byte[] raw = Strips(file, tags, compression == 5, rowLength * height);
        ushort[] values = new ushort[width * height * channels];
        for (int i = 0; i < values.Length; i++)
        {
            int value = bits == 8 ? raw[i] : U16(raw, i * 2, little);
            if (predictor == 2 && i % (width * channels) >= channels)
            {
                value += values[i - channels];
            }

            values[i] = (ushort)(bits == 8 ? value & 0xFF : value & 0xFFFF);
        }

        if (photometric == 0)
        {
            for (int i = 0; i < values.Length; i += channels)
            {
                values[i] = (ushort)((1 << bits) - 1 - values[i]);
            }
        }

        return new PictureSamples(width, height, channels, bits, values);
    }

    private static byte[] Strips(byte[] file, Dictionary<int, uint[]> tags, bool lzw, int expected)
    {
        var raw = new List<byte>(expected);
        foreach ((uint offset, uint count) in tags[StripOffsets].Zip(tags[StripByteCounts]))
        {
            ReadOnlySpan<byte> strip = file.AsSpan((int)offset, (int)count);
            raw.AddRange(lzw ? Unpack(strip) : strip.ToArray());
        }

        Require(raw.Count == expected, $"{raw.Count} bytes of pixels where {expected} are needed");
        return [.. raw];
    }

    // Codes grow from 9 to 12 bits, one code early; 256 empties the table and 257 ends the strip.
    private static byte[] Unpack(ReadOnlySpan<byte> strip)
    {
        var output = new List<byte>();
        var table = new List<byte[]>();
        byte[]? previous = null;
        int codeLength = 9;
        int position = 0;
        while (position + codeLength <= strip.Length * 8)
        {
            int code = 0;
            for (int i = 0; i < codeLength; i++, position++)
            {
                code = (code << 1) | ((strip[position / 8] >> (7 - (position % 8))) & 1);
            }

            if (code == 257)
            {
                break;
            }

            if (code == 256)
            {
                table.Clear();
                previous = null;
                codeLength = 9;
                continue;
            }

            Require(code < 256 || code - 258 < table.Count || (code - 258 == table.Count && previous is not null), $"LZW code {code}");
            byte[] entry = code < 256 ? [(byte)code]
                : code - 258 < table.Count ? table[code - 258]
                : [.. previous!, previous![0]];
            output.AddRange(entry);
            if (previous is not null)
            {
                table.Add([.. previous, entry[0]]);
            }

            previous = entry;
            codeLength = (258 + table.Count + 1) switch { >= 2048 => 12, >= 1024 => 11, >= 512 => 10, _ => 9 };
        }

        return [.. output];
    }

    private static Dictionary<int, uint[]> ReadTags(byte[] file, bool little)
    {
        var tags = new Dictionary<int, uint[]>();
        int directory = (int)U32(file, 4, little);
        for (int i = 0; i < U16(file, directory, little); i++)
        {
            int entry = directory + 2 + (i * 12);
            int type = U16(file, entry + 2, little);
            int count = (int)U32(file, entry + 4, little);
            if (type is not (3 or 4))
            {
                continue;
            }

            int size = type == 3 ? 2 : 4;
            int start = count * size <= 4 ? entry + 8 : (int)U32(file, entry + 8, little);
            tags[U16(file, entry, little)] = [.. Enumerable.Range(0, count)
                .Select(n => type == 3 ? U16(file, start + (n * size), little) : U32(file, start + (n * size), little))];
        }

        return tags;
    }

    private static uint First(Dictionary<int, uint[]> tags, int tag, uint otherwise) =>
        tags.TryGetValue(tag, out uint[]? values) ? values[0] : otherwise;

    private static ushort U16(byte[] data, int at, bool little) =>
        little ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at)) : BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at));

    private static uint U32(byte[] data, int at, bool little) =>
        little ? BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at)) : BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at));

    private static void Require(bool condition, string what)
    {
        if (!condition)
        {
            throw new NotSupportedException($"This TIFF reader does not read this file: {what}.");
        }
    }
}
