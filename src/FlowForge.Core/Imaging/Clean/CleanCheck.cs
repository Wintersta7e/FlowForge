using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using MetadataExtractor;
using MetadataExtractor.Formats.Adobe;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.FileType;
using MetadataExtractor.Formats.Icc;
using MetadataExtractor.Formats.Jfif;
using MetadataExtractor.Formats.Jpeg;
using MetadataExtractor.Formats.Png;
using MetadataExtractor.Formats.WebP;

namespace FlowForge.Core.Imaging.Clean;

/// <summary>
/// Judges a cleaned file by its bytes alone: every one of them must belong to a part that may be there, at a length
/// that leaves no room for anything else. It has its own lists and its own way through the file, so a mistake of the
/// cleaner is not made twice. A second reader then says what it finds.
/// </summary>
internal static class CleanCheck
{
    // The most a JPEG can hold, with room to spare; no profile in use comes near it.
    private const uint LargestProfile = 1 << 24;
    private const int ProfileHeader = 40;

    /// <summary>The length each chunk of a PNG may have beside the pixels.</summary>
    private static readonly Dictionary<string, Func<int, bool>> PngLengths = new(StringComparer.Ordinal)
    {
        ["IHDR"] = length => length == 13,
        ["PLTE"] = length => length is > 0 and <= 768 && length % 3 == 0,
        ["tRNS"] = length => length is > 0 and <= 256,
        ["cHRM"] = length => length == 32,
        ["gAMA"] = length => length == 4,
        ["iCCP"] = length => length > 0,
        ["sBIT"] = length => length is > 0 and <= 4,
        ["sRGB"] = length => length == 1,
        ["cICP"] = length => length == 4,
        ["mDCV"] = length => length == 24,
        ["mDCv"] = length => length == 24,
        ["cLLI"] = length => length == 8,
        ["cLLi"] = length => length == 8,
        ["bKGD"] = length => length is 1 or 2 or 6,
        ["pHYs"] = length => length == 9,
        ["eXIf"] = length => length > 0,
        ["IEND"] = length => length == 0,
    };

    /// <summary>Passes only a file in which nothing is left that the cleaning promises to take out.</summary>
    /// <exception cref="InvalidDataException">Something does not belong; the message names it, for the log.</exception>
    internal static void Verify(byte[] file, ImageFormat format)
    {
        WalkThrough(file, format);
        AskSecondReader(file);
    }

    /// <summary>The first opinion: this class's own walk.</summary>
    internal static void WalkThrough(ReadOnlySpan<byte> file, ImageFormat format)
    {
        switch (format)
        {
            case ImageFormat.Jpeg:
                WalkJpeg(file);
                break;
            case ImageFormat.Png:
                WalkPng(file);
                break;
            case ImageFormat.WebP:
                WalkWebp(file);
                break;
            default:
                throw Objection($"{format} cannot be judged");
        }
    }

    /// <summary>The second opinion: a reader that looks for metadata finds none but the orientation.</summary>
    internal static void AskSecondReader(byte[] file)
    {
        try
        {
            foreach (MetadataExtractor.Directory directory in ImageMetadataReader.ReadMetadata(new MemoryStream(file)))
            {
                bool belongs = directory switch
                {
                    PngDirectory png => png.Name is "PNG-IHDR" or "PNG-PLTE" or "PNG-tRNS" or "PNG-cHRM" or "PNG-sRGB" or "PNG-gAMA" or "PNG-iCCP" or "PNG-bKGD" or "PNG-pHYs" or "PNG-sBIT",
                    ExifIfd0Directory exif => exif.Tags.All(tag => tag.Type == ExifDirectoryBase.TagOrientation),
                    _ => directory is FileTypeDirectory or JpegDirectory or JfifDirectory or AdobeJpegDirectory or HuffmanTablesDirectory
                        or IccDirectory or PngChromaticitiesDirectory or WebPDirectory,
                };
                Require(belongs, $"the second reader found '{directory.Name}'");
            }
        }
        catch (Exception ex) when (ex is not InvalidDataException)
        {
            // The reader has many ways to give up; a file it cannot read is a file nobody vouched for.
            throw new InvalidDataException("the second reader cannot read the file", ex);
        }
    }

    private static void WalkJpeg(ReadOnlySpan<byte> rest)
    {
        Require(Next(ref rest, 2) is [0xFF, 0xD8], "no start");
        var once = new HashSet<byte>();
        var profile = new ProfileParts();
        while (true)
        {
            ReadOnlySpan<byte> mark = Next(ref rest, 2);
            Require(mark[0] == 0xFF, "bytes between two blocks");
            byte code = mark[1];
            if (code == 0xD9)
            {
                Require(rest.IsEmpty, $"{rest.Length} bytes after the end");
                Require(once.Contains(0xC0), "no picture");
                profile.RequireWhole();
                return;
            }

            int length = BinaryPrimitives.ReadUInt16BigEndian(Next(ref rest, 2));
            Require(length >= 2, "a block without its length");
            ReadOnlySpan<byte> body = Next(ref rest, length - 2);
            bool right = code switch
            {
                0xE0 => once.Add(code) && body is [(byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, _, _, _, _, _, _, _, 0, 0],
                0xE1 => once.Add(code) && body.StartsWith("Exif\0\0"u8) && IsOrientationAlone(body[6..]),
                0xE2 => profile.Add(body),
                0xEE => once.Add(code) && body.Length == 12 && body.StartsWith("Adobe"u8),
                0xDB => AreQuantisationTables(body),
                0xC4 => AreHuffmanTables(body),
                0xCC => body.Length is > 0 and <= 64 && body.Length % 2 == 0,
                0xDD or 0xDC => body.Length == 2,
                0xC0 or 0xC1 or 0xC2 or 0xC3 or 0xC5 or 0xC6 or 0xC7 or 0xC9 or 0xCA or 0xCB or 0xCD or 0xCE or 0xCF
                    => once.Add(0xC0) && body.Length > 6 && body.Length == 6 + (3 * body[5]),
                0xDA => body.Length > 4 && body.Length == 4 + (2 * body[0]),
                _ => false,
            };
            Require(right, $"block {code:X2} of {body.Length} bytes");
            if (code == 0xDA)
            {
                PassPixels(ref rest);
            }
        }
    }

    // Up to the next 0xFF that is neither a pixel's (a zero follows) nor a restart mark's.
    private static void PassPixels(ref ReadOnlySpan<byte> rest)
    {
        int i = 0;
        while (i + 1 < rest.Length)
        {
            if (rest[i] != 0xFF)
            {
                int next = rest[i..].IndexOf((byte)0xFF);
                i = next < 0 ? rest.Length : i + next;
            }
            else if (rest[i + 1] == 0xFF)
            {
                i++;
            }
            else if (rest[i + 1] is 0 or (>= 0xD0 and <= 0xD7))
            {
                i += 2;
            }
            else
            {
                rest = rest[i..];
                return;
            }
        }

        throw Objection("no end behind the pixels");
    }

    private static bool AreQuantisationTables(ReadOnlySpan<byte> body)
    {
        while (!body.IsEmpty)
        {
            byte kind = Next(ref body, 1)[0];
            if ((kind & 0x0F) > 3 || kind >> 4 > 1)
            {
                return false;
            }

            Next(ref body, 64 * ((kind >> 4) + 1));
        }

        return true;
    }

    private static bool AreHuffmanTables(ReadOnlySpan<byte> body)
    {
        while (!body.IsEmpty)
        {
            int codes = 0;
            foreach (byte ofOneLength in Next(ref body, 17)[1..])
            {
                codes += ofOneLength;
            }

            if (codes > 256)
            {
                return false;
            }

            Next(ref body, codes);
        }

        return true;
    }

    private static void WalkPng(ReadOnlySpan<byte> rest)
    {
        Require(Next(ref rest, 8) is [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], "no start");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string name = string.Empty;
        while (!string.Equals(name, "IEND", StringComparison.Ordinal))
        {
            uint length = BinaryPrimitives.ReadUInt32BigEndian(Next(ref rest, 4));
            Require(length <= int.MaxValue - 4, "a chunk longer than a file");
            ReadOnlySpan<byte> summed = Next(ref rest, 4 + (int)length);
            uint sum = BinaryPrimitives.ReadUInt32BigEndian(Next(ref rest, 4));
            name = Encoding.Latin1.GetString(summed[..4]);
            Require(sum == PngChecksum.Of(summed), $"a wrong checksum behind '{name}'");
            Require(seen.Count > 0 || string.Equals(name, "IHDR", StringComparison.Ordinal), "no header");
            bool first = seen.Add(name);
            Require(
                string.Equals(name, "IDAT", StringComparison.Ordinal) || (first && PngLengths.TryGetValue(name, out Func<int, bool>? fits) && fits((int)length)),
                $"chunk '{name}' of {length} bytes");
            if (string.Equals(name, "eXIf", StringComparison.Ordinal))
            {
                Require(IsOrientationAlone(summed[4..]), "more than the orientation");
            }
            else if (string.Equals(name, "iCCP", StringComparison.Ordinal))
            {
                RequirePackedProfile(summed[4..]);
            }
        }

        Require(rest.IsEmpty, $"{rest.Length} bytes after the end");
        Require(seen.Contains("IDAT"), "no picture");
    }

    private static void WalkWebp(ReadOnlySpan<byte> rest)
    {
        Require(Next(ref rest, 4).SequenceEqual("RIFF"u8), "no start");
        Require(BinaryPrimitives.ReadUInt32LittleEndian(Next(ref rest, 4)) == rest.Length, "another length than the file has");
        Require(Next(ref rest, 4).SequenceEqual("WEBP"u8), "no WebP");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        byte flags = 0;
        while (!rest.IsEmpty)
        {
            string name = Encoding.Latin1.GetString(Next(ref rest, 4));
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(Next(ref rest, 4));
            Require(length <= int.MaxValue, "a chunk longer than a file");
            ReadOnlySpan<byte> data = Next(ref rest, (int)length);
            Require(length % 2 == 0 || Next(ref rest, 1)[0] == 0, "a filling byte that is not empty");
            bool extended = seen.Contains("VP8X");
            bool right = seen.Add(name) && name switch
            {
                "VP8X" => seen.Count == 1 && data is [_, 0, 0, 0, _, _, _, _, _, _] && (data[0] & ~0x38) == 0,
                "VP8 " or "VP8L" => true,
                "ALPH" => extended,
                "ICCP" => extended && IsProfile(data, data.Length),
                "EXIF" => extended && IsOrientationAlone(data),
                _ => false,
            };
            Require(right, $"chunk '{name}' of {length} bytes");
            if (string.Equals(name, "VP8X", StringComparison.Ordinal))
            {
                flags = data[0];
            }
        }

        Require(seen.Contains("VP8 ") != seen.Contains("VP8L"), "not one picture");
        Require((flags & 0x08) != 0 == seen.Contains("EXIF"), "a flag that does not fit");
    }

    // One little-endian directory with one entry of one short number, 2 to 8, and nothing behind it.
    private static bool IsOrientationAlone(ReadOnlySpan<byte> block) =>
        block is [(byte)'I', (byte)'I', 0x2A, 0, 8, 0, 0, 0, 1, 0, 0x12, 1, 3, 0, 1, 0, 0, 0, >= 2 and <= 8, 0, 0, 0, 0, 0, 0, 0];

    // A profile states its length at its start; behind it there is room for a text. Up to three bytes fill it up.
    private static bool IsProfile(ReadOnlySpan<byte> start, long length) =>
        start.Length >= ProfileHeader && start[36..].StartsWith("acsp"u8) && length - BinaryPrimitives.ReadUInt32BigEndian(start) is >= 0 and <= 3;

    // A name, the way of packing and the packed profile, whose own checksum stands at the very end when nothing follows it.
    private static void RequirePackedProfile(ReadOnlySpan<byte> data)
    {
        int name = data.IndexOf((byte)0);
        Require(name is > 0 and < 80 && data.Length > name + 6 && data[name + 1] == 0, "a profile without its name");
        using var unpacked = new ZLibStream(new MemoryStream(data[(name + 2)..].ToArray()), CompressionMode.Decompress);
        byte[] buffer = new byte[4096];
        int got = unpacked.ReadAtLeast(buffer, ProfileHeader, throwOnEndOfStream: false);
        byte[] start = buffer[..ProfileHeader];
        long length = 0;
        (uint low, uint high) = (1, 0);
        for (; got > 0; got = unpacked.Read(buffer))
        {
            length += got;
            Require(length <= LargestProfile, "a profile that grows too large");
            foreach (byte value in buffer.AsSpan(0, got))
            {
                low = (low + value) % 65_521;
                high = (high + low) % 65_521;
            }
        }

        Require(IsProfile(start, length), "a profile of another length than it says");
        Require(BinaryPrimitives.ReadUInt32BigEndian(data[^4..]) == ((high << 16) | low), "bytes behind the profile");
    }

    private static ReadOnlySpan<byte> Next(ref ReadOnlySpan<byte> rest, int count)
    {
        Require(count <= rest.Length, "the file ends too early");
        ReadOnlySpan<byte> taken = rest[..count];
        rest = rest[count..];
        return taken;
    }

    private static void Require(bool holds, string otherwise)
    {
        if (!holds)
        {
            throw Objection(otherwise);
        }
    }

    private static InvalidDataException Objection(string what) => new($"after cleaning: {what}");

    /// <summary>The colour profile of a JPEG, cut into numbered blocks.</summary>
    private sealed class ProfileParts
    {
        private const int NameLength = 12;

        private readonly HashSet<int> _numbers = [];
        private int _count;
        private long _length;
        private byte[] _start = [];

        // The name, the number of the block from 1 on, how many there are, and the bytes.
        internal bool Add(ReadOnlySpan<byte> body)
        {
            if (body.Length <= NameLength + 2 || !body.StartsWith("ICC_PROFILE\0"u8))
            {
                return false;
            }

            (int number, int count) = (body[NameLength], body[NameLength + 1]);
            if (number == 0 || number > count || (_numbers.Count > 0 && count != _count) || !_numbers.Add(number))
            {
                return false;
            }

            _count = count;
            _length += body.Length - NameLength - 2;
            if (number == 1)
            {
                _start = body[(NameLength + 2)..].ToArray();
            }

            return true;
        }

        internal void RequireWhole() =>
            Require(_numbers.Count == 0 || (_numbers.Count == _count && IsProfile(_start, _length)), "a profile that is not whole");
    }
}
