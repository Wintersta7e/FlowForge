using System.Text;
using FlowForge.Core.Imaging;
using FlowForge.Core.Imaging.Clean;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using Xunit.Abstractions;
using static FlowForge.Tests.Helpers.PictureBlocks;

namespace FlowForge.Tests.Imaging;

/// <summary>What the cleaning copies and what it leaves behind, byte by byte, and the judge that reads the result.</summary>
public class PictureCleanerTests
{
    private const string Planted = "planted";

    private static readonly byte[] Mark = Text(Planted);

    private readonly ITestOutputHelper _output;

    public PictureCleanerTests(ITestOutputHelper output) => _output = output;

    public static TheoryData<string> Pictures() =>
    [
        "photo-tagged.jpg", "gain-map.jpg", "preview.jpg", "photo-422.jpg", "photo-mixed-quality.jpg", "cmyk.jpg", "cmyk-profile.jpg",
        "oriented.png", "palette.png", "half-transparent.png", "gray-16bit.png", "oriented.webp", "lossless.webp",
    ];

    [Theory]
    [MemberData(nameof(Pictures))]
    public void A_picture_keeps_its_pixels_and_cleaned_twice_it_stays_the_same(string fixture)
    {
        byte[] before = DamagedPictures.Fixture(fixture);
        byte[] after = CleanAndVerify(before);

        using var dir = new TempDirectory();
        string cleaned = Path.Combine(dir.Path, "cleaned");
        File.WriteAllBytes(cleaned, after);
        PictureReader.Pixels(cleaned).Should().BeEquivalentTo(PictureReader.Pixels(TestFileFactory.ImageFixturePath(fixture)), o => o.WithStrictOrdering());
        Clean(after).Should().Equal(after);
        _output.WriteLine($"[clean] {fixture}: {before.Length} -> {after.Length} bytes");
    }

    // Everything a JPEG can carry beside its picture, before the picture, between its parts and behind it.
    [Fact]
    public void Nothing_planted_in_a_jpeg_is_copied()
    {
        byte[] photo = DamagedPictures.Fixture("photo-422.jpg");
        var blocks = new List<byte[]>
        {
            Segment(0xE0, [.. Text("JFXX\0"), 0x13, .. Mark]),
            Segment(0xE1, [.. Text("Exif\0\0"), .. Exif(6, Planted)]),
            Segment(0xE1, [.. Text("http://ns.adobe.com/xap/1.0/\0"), .. Mark]),
            Segment(0xE2, [.. Text("MPF\0"), .. Mark]),
            Segment(0xE2, [.. Text("FPXR\0"), .. Mark]),
            Segment(0xEE, [.. Text("Adobe"), 0, 100, 0, 0, 0, 0, 1, .. Mark]),
            Segment(0xEE, [.. Text("Other"), .. Mark]),
            Segment(0xFE, Mark),
        };
        blocks.AddRange(Enumerable.Range(0xE0, 16).Select(marker => Segment((byte)marker, Mark)));

        // One with a thumbnail of one pixel and more behind it, in place of the picture's own.
        byte[] jfif = Segment(0xE0, [.. Text("JFIF\0"), 1, 1, 1, 0, 72, 0, 72, 1, 1, 9, 9, 9, .. Mark]);
        byte[] file = [0xFF, 0xD8, .. jfif, .. blocks.SelectMany(b => b), .. photo[2..^2], .. Segment(0xFE, Mark), 0xFF, 0xD9, .. photo[..2], .. Segment(0xFE, Mark), .. photo[2..], .. Mark];

        byte[] after = CleanAndVerify(file);

        Count(file).Should().Be(blocks.Count + 4, "every block was planted");
        Count(after).Should().Be(0);
        after[2..20].Should().Equal(Segment(0xE0, [.. Text("JFIF\0"), 1, 1, 1, 0, 72, 0, 72, 0, 0]), "the resolution stays, the thumbnail does not");
        Encoding.Latin1.GetString(after).Should().Contain(Encoding.Latin1.GetString(Segment(0xEE, [.. Text("Adobe"), 0, 100, 0, 0, 0, 0, 1])));
        OrientationOf(after).Should().Be(6);
    }

    [Fact]
    public void Nothing_planted_in_a_png_is_copied()
    {
        byte[] picture = DamagedPictures.Fixture("palette.png");
        string[] types = ["tEXt", "zTXt", "iTXt", "tIME", "sPLT", "hIST", "oFFs", "sTER", "caBX", "prVt", "prVT", "gIFx", "exif"];
        byte[] blocks = [.. types.SelectMany(type => Chunk(type, Mark)), .. Chunk("eXIf", Exif(8, Planted))];
        byte[] file = [.. picture[..33], .. blocks, .. picture[33..^12], .. blocks, .. picture[^12..], .. blocks, .. picture, .. Mark];

        byte[] after = CleanAndVerify(file);

        Count(file).Should().Be((3 * (types.Length + 1)) + 1, "every block was planted");
        Count(after).Should().Be(0);
        after.Should().Equal([.. picture[..33], .. Chunk("eXIf", OrientationBlock.Create(8)), .. picture[33..]]);
    }

    [Fact]
    public void Nothing_planted_in_a_webp_is_copied()
    {
        IReadOnlyList<byte[]> chunks = RiffChunks(DamagedPictures.Fixture("oriented.webp"));
        byte[] blocks = [.. RiffChunk("XMP ", Mark), .. RiffChunk("EXIF", Exif(6, Planted)), .. RiffChunk("PLNT", Mark), .. RiffChunk("exif", Mark)];
        byte[] features = [.. chunks[0]];
        features[8] = 0xCD; // Every flag but the profile's and the animation's, the reserved ones too
        features[9] = 0x70;
        byte[] file = [.. Riff(features, blocks, chunks[1], blocks), .. blocks, .. Mark];

        byte[] after = CleanAndVerify(file);

        Count(file).Should().Be(13, "every block was planted");
        Count(after).Should().Be(0);
        features[8] = 0x08;
        features[9] = 0;
        after.Should().Equal(Riff(features, chunks[1], RiffChunk("EXIF", OrientationBlock.Create(6))));
    }

    [Theory]
    [InlineData("jpg")]
    [InlineData("png")]
    [InlineData("webp")]
    public void The_orientation_stays_and_1_needs_no_word(string kind)
    {
        for (int turn = 0; turn <= 9; turn++)
        {
            foreach (bool bigEndian in new[] { false, true })
            {
                byte[] after = CleanAndVerify(WithExif(kind, Exif(turn, Planted, bigEndian)));

                OrientationOf(after).Should().Be(turn is >= 2 and <= 8 ? turn : null);
                Encoding.Latin1.GetString(after).Contains(kind switch { "jpg" => "Exif", "png" => "eXIf", _ => "EXIF" }, StringComparison.Ordinal)
                    .Should().Be(turn is >= 2 and <= 8);
            }
        }
    }

    [Fact]
    public void The_colour_profile_stays_whole()
    {
        byte[] before = DamagedPictures.Fixture("photo-tagged.jpg");
        int at = before.AsSpan().IndexOf("ICC_PROFILE\0"u8) - 4;
        byte[] profile = before[at..(at + 2 + (before[at + 2] << 8) + before[at + 3])];

        CleanAndVerify(before).AsSpan().IndexOf(profile).Should().BePositive();
    }

    // The place of a length in the file, its size in bytes, and what it says instead.
    [Theory]
    [InlineData("jpg", 0L)]
    [InlineData("jpg", 1L)]
    [InlineData("jpg", 0xFFFFL)]
    [InlineData("png", 0L)]
    [InlineData("png", 1L)]
    [InlineData("png", 100_000L)]
    [InlineData("png", 0x7FFFFFFFL)]
    [InlineData("png", 0x80000000L)]
    [InlineData("png", 0xFFFFFFF4L)]
    [InlineData("png", 0xFFFFFFFFL)]
    [InlineData("webp", 0L)]
    [InlineData("webp", 1L)]
    [InlineData("webp", 100_000L)]
    [InlineData("webp", 0x7FFFFFFFL)]
    [InlineData("webp", 0x80000000L)]
    [InlineData("webp", 0xFFFFFFFEL)]
    [InlineData("webp", 0xFFFFFFFFL)]
    public void A_length_that_lies_is_refused_by_the_cleaner_and_by_the_judge(string kind, long says)
    {
        // The first block behind the start of each file: a table, the header, the picture itself.
        (byte[] file, int at, int size) = kind switch
        {
            "jpg" => (DamagedPictures.Fixture("photo-422.jpg"), 4, 2),
            "png" => (DamagedPictures.Fixture("palette.png"), 8, 4),
            _ => (DamagedPictures.Fixture("lossless.webp"), 16, 4),
        };
        byte[] number = BitConverter.GetBytes(says)[..size];
        (kind is "webp" ? number : [.. number.Reverse()]).CopyTo(file, at);
        ImageFormat format = ImageFormats.Sniff(file)!.Value;

        FluentActions.Invoking(() => CleanCheck.WalkThrough(file, format)).Should().Throw<InvalidDataException>();

        // Too short a length can leave blocks that look right; then the judge has the last word on what was copied.
        FluentActions.Invoking(() => CleanCheck.WalkThrough(Clean(file), format)).Should().Throw<InvalidDataException>();
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(3L)]
    [InlineData(100_000L)]
    [InlineData(0x7FFFFFFFL)]
    [InlineData(0xFFFFFFFFL)]
    public void A_webp_that_lies_about_its_own_length_is_refused(long says)
    {
        byte[] file = DamagedPictures.Fixture("lossless.webp");
        BitConverter.GetBytes((uint)says).CopyTo(file, 4);

        FluentActions.Invoking(() => Clean(file)).Should().Throw<InvalidDataException>();
    }

    [Theory]
    [MemberData(nameof(Pictures))]
    public void A_file_cut_off_anywhere_is_refused(string fixture)
    {
        byte[] file = Clean(DamagedPictures.Fixture(fixture));
        for (int length = 12; length < file.Length; length++)
        {
            byte[] cut = file[..length];
            FluentActions.Invoking(() => CleanCheck.WalkThrough(cut, ImageFormats.Sniff(file)!.Value)).Should().Throw<InvalidDataException>();
            FluentActions.Invoking(() => Clean(cut)).Should().Throw<InvalidDataException>();
        }
    }

    [Fact]
    public void Blocks_nobody_should_find_in_a_picture_are_refused()
    {
        byte[] jpeg = DamagedPictures.Fixture("photo-422.jpg");
        byte[] png = DamagedPictures.Fixture("palette.png");
        IReadOnlyList<byte[]> webp = RiffChunks(DamagedPictures.Fixture("oriented.webp"));
        byte[][] doubtful =
        [
            [.. jpeg[..2], .. Segment(0xF0, 1), .. jpeg[2..]],
            [.. jpeg[..2], .. Segment(0xC8, 1), .. jpeg[2..]],
            [.. jpeg[..2], 0xFF, 0x01, .. jpeg[2..]],
            [.. jpeg[..2], 0xFF, 0xD0, .. jpeg[2..]],
            [.. jpeg[..2], 7, .. jpeg[2..]],
            [.. jpeg[..2], .. Segment(0xE0, Text("JFIF\0")), .. jpeg[2..]],
            [.. jpeg[..2], .. Segment(0xEE, Text("Adobe")), .. jpeg[2..]],
            [.. jpeg[..2], .. Segment(0xEE, [.. Text("Adobe"), 0, 100, 0, 0, 0, 0, 1]), .. Segment(0xEE, [.. Text("Adobe"), 0, 100, 0, 0, 0, 0, 0]), .. jpeg[2..]],
            [.. png[..33], .. Chunk("ABCD", 1), .. png[33..]],
            [.. png[..33], .. Chunk("eXIf", Exif(3)), .. Chunk("eXIf", Exif(6)), .. png[33..]],
            Riff(webp[0], webp[0], webp[1]),
            Riff(RiffChunk("VP8X", 0), webp[1]),
            Riff(webp[0], RiffChunk("ANIM", new byte[6]), webp[1]),
            Riff(webp[1], RiffChunk("EXIF", Exif(6))),
        ];
        for (int i = 0; i < doubtful.Length; i++)
        {
            byte[] file = doubtful[i];
            FluentActions.Invoking(() => Clean(file, ImageFormats.Sniff(file) ?? ImageFormat.Jpeg)).Should().Throw<InvalidDataException>($"number {i} is in doubt");
        }
    }

    // Each of these is a cleaned file with one thing in it that a careless cleaner could leave.
    [Fact]
    public void The_judge_finds_one_block_too_many()
    {
        byte[] jpeg = Clean(WithExif("jpg", Exif(6)));
        byte[] png = Clean(WithExif("png", Exif(6)));
        IReadOnlyList<byte[]> webp = RiffChunks(Clean(WithExif("webp", Exif(6))));
        int exif = jpeg.AsSpan().IndexOf("Exif"u8) - 4;
        byte[] rest = jpeg[(exif + 36)..];
        byte[] flagged = [.. webp[0]];
        flagged[8] |= 0x04;
        byte[] padded = [.. RiffChunk("ICCP", 1)];
        padded[^1] = 7;
        (string Leak, byte[] File)[] leaks =
        [
            ("jpg comment", [.. jpeg[..2], .. Segment(0xFE, Mark), .. jpeg[2..]]),
            ("jpg XMP", [.. jpeg[..2], .. Segment(0xE1, [.. Text("http://ns.adobe.com/xap/1.0/\0"), .. Mark]), .. jpeg[2..]]),
            ("jpg other APP2", [.. jpeg[..2], .. Segment(0xE2, [.. Text("MPF\0"), .. Mark]), .. jpeg[2..]]),
            ("jpg long Adobe", [.. jpeg[..2], .. Segment(0xEE, [.. Text("Adobe"), 0, 100, 0, 0, 0, 0, 1, 9]), .. jpeg[2..]]),
            ("jpg thumbnail", [.. jpeg[..2], .. Segment(0xE0, [.. Text("JFIF\0"), 1, 1, 0, 0, 1, 0, 1, 1, 1, 9, 9, 9]), .. rest]),
            ("jpg whole Exif", [.. jpeg[..exif], .. Segment(0xE1, [.. Text("Exif\0\0"), .. Exif(6, Planted)]), .. rest]),
            ("jpg bytes behind a table", [.. jpeg[..2], .. Segment(0xDB, [0, .. new byte[64], .. Mark]), .. jpeg[2..]]),
            ("jpg profile without its rest", [.. jpeg[..2], .. Segment(0xE2, [.. Text("ICC_PROFILE\0"), 1, 2, .. Mark]), .. jpeg[2..]]),
            ("jpg text as a profile", [.. jpeg[..2], .. Segment(0xE2, [.. Text("ICC_PROFILE\0"), 1, 1, .. new byte[40], .. Mark]), .. jpeg[2..]]),
            ("jpg after the end", [.. jpeg, 0]),
            ("png text", [.. png[..33], .. Chunk("tEXt", Mark), .. png[33..]]),
            ("png time", [.. png[..33], .. Chunk("tIME", new byte[7]), .. png[33..]]),
            ("png whole eXIf", [.. png[..33], .. Chunk("eXIf", Exif(6, Planted)), .. png[(33 + 38)..]]),
            ("png long gAMA", [.. png[..33], .. Chunk("gAMA", Mark), .. png[33..]]),
            ("png text as a profile", [.. png[..33], .. Chunk("iCCP", [.. Text("a\0\0"), .. Mark]), .. png[33..]]),
            ("png after the end", [.. png, 0]),
            ("webp XMP", Riff([.. webp, RiffChunk("XMP ", Mark)])),
            ("webp unknown", Riff([.. webp, RiffChunk("PLNT", Mark)])),
            ("webp whole EXIF", Riff(webp[0], webp[1], RiffChunk("EXIF", Exif(6, Planted)))),
            ("webp flag", Riff(flagged, webp[1], webp[2])),
            ("webp text as a profile", Riff(webp[0], RiffChunk("ICCP", [.. new byte[40], .. Mark]), webp[1], webp[2])),
            ("webp filling byte", Riff(webp[0], padded, webp[1], webp[2])),
            ("webp after the end", [.. Riff([.. webp]), 0]),
        ];
        foreach ((string leak, byte[] file) in leaks)
        {
            InvalidDataException found = FluentActions.Invoking(() => CleanCheck.WalkThrough(file, ImageFormats.Sniff(file)!.Value))
                .Should().Throw<InvalidDataException>(leak).Which;
            _output.WriteLine($"[judge] {leak}: {found.Message}");
        }
    }

    // The second reader alone, as if the judge's own walk had missed the block.
    [Fact]
    public void The_second_reader_finds_metadata_on_its_own()
    {
        byte[] jpeg = DamagedPictures.Fixture("photo-422.jpg");
        byte[] png = DamagedPictures.Fixture("palette.png");
        IReadOnlyList<byte[]> webp = RiffChunks(DamagedPictures.Fixture("oriented.webp"));
        byte[] flagged = [.. webp[0]];
        flagged[8] |= 0x04;
        byte[][] leaks =
        [
            WithExif("jpg", Exif(6, Planted)),
            [.. jpeg[..2], .. Segment(0xFE, Mark), .. jpeg[2..]],
            DamagedPictures.Fixture("photo-tagged.jpg"),
            [.. png[..33], .. Chunk("tEXt", [.. Text("Comment\0"), .. Mark]), .. png[33..]],
            [.. png[..33], .. Chunk("tIME", 7, 234, 1, 1, 1, 1, 1), .. png[33..]],
            Riff(webp[0], webp[1], RiffChunk("EXIF", Exif(6, Planted))),
        ];
        for (int i = 0; i < leaks.Length; i++)
        {
            byte[] file = leaks[i];
            FluentActions.Invoking(() => CleanCheck.AskSecondReader(file)).Should().Throw<InvalidDataException>($"leak {i}").WithMessage("*the second reader found*");
        }
    }

    // Files changed at random places: whatever they say, the answer is a clean file or a refusal, never another error.
    [Theory]
    [MemberData(nameof(Pictures))]
    public void Random_damage_ends_in_a_clean_file_or_a_refusal(string fixture)
    {
        byte[] healthy = DamagedPictures.Fixture(fixture);
        ImageFormat format = ImageFormats.Sniff(healthy)!.Value;
        var random = new Random(20261224);
        int refused = 0;
        for (int run = 0; run < 400; run++)
        {
            byte[] file = [.. healthy];
            for (int i = random.Next(1, 4); i > 0; i--)
            {
                file[random.Next(file.Length)] = (byte)random.Next(256);
            }

            try
            {
                CleanCheck.Verify(Clean(file, format), format);
            }
            catch (InvalidDataException)
            {
                refused++;
            }
        }

        _output.WriteLine($"[random] {fixture}: {refused} of 400 refused");
        refused.Should().BePositive();
    }

    private static byte[] WithExif(string kind, byte[] exif)
    {
        byte[] jpeg = DamagedPictures.Fixture("photo-422.jpg");
        byte[] png = DamagedPictures.Fixture("palette.png");
        IReadOnlyList<byte[]> webp = RiffChunks(DamagedPictures.Fixture("oriented.webp"));
        return kind switch
        {
            "jpg" => [.. jpeg[..2], .. Segment(0xE1, [.. Text("Exif\0\0"), .. exif]), .. jpeg[2..]],
            "png" => [.. png[..33], .. Chunk("eXIf", exif), .. png[33..]],
            _ => Riff(webp[0], webp[1], RiffChunk("EXIF", exif)),
        };
    }

    private static byte[] CleanAndVerify(byte[] file)
    {
        byte[] after = Clean(file);
        CleanCheck.Verify(after, ImageFormats.Sniff(file)!.Value);
        return after;
    }

    private static byte[] Clean(byte[] file, ImageFormat? format = null) =>
        [.. PictureCleaner.Clean(file, format ?? ImageFormats.Sniff(file)!.Value).SelectMany(part => part.ToArray())];

    private static int? OrientationOf(byte[] file) =>
        ImageMetadataReader.ReadMetadata(new MemoryStream(file)).OfType<ExifIfd0Directory>().SingleOrDefault() is { } exif
        && exif.TryGetInt32(ExifDirectoryBase.TagOrientation, out int turn) ? turn : null;

    private static int Count(byte[] file) => Encoding.Latin1.GetString(file).Split(Planted).Length - 1;
}
