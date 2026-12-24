using System.Buffers.Binary;
using System.Text;
using FlowForge.Core.Imaging;
using FlowForge.Tests.Helpers;
using FlowForge.Tests.Nodes;
using FluentAssertions;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.Icc;
using MetadataExtractor.Formats.Photoshop;
using MetadataExtractor.Formats.Xmp;

namespace FlowForge.Tests.Imaging;

/// <summary>What the engine keeps beside the pixels, what it drops, and what becomes of printing inks.</summary>
public class ImageEngineTagTests
{
    [Theory]
    [InlineData(nameof(ImageFormat.Jpeg))]
    [InlineData(nameof(ImageFormat.Png))]
    [InlineData(nameof(ImageFormat.WebP))]
    [InlineData(nameof(ImageFormat.Tiff))]
    public async Task Tags_of_a_photo_are_kept(string target)
    {
        using var dir = new TempDirectory();
        ImageFormat format = Enum.Parse<ImageFormat>(target);

        string written = await WriteFixtureAsync("photo-tagged.jpg", new ImageOutput(format), dir);

        // A TIFF loses camera, date and position; its orientation is looked at below.
        Dictionary<string, string?> tags = ImageStepOutputTests.Tags(written);
        tags.Should().Contain("title", "A drawn hill").And.Contain("profile", "1 enUS(sRGB built-in)");
        if (format is not ImageFormat.Tiff)
        {
            tags.Should().Contain("orientation", "6").And.Contain("maker", "Fixture Cameras").And.Contain("camera", "Fixture One")
                .And.Contain("taken", "2024:05:06 07:08:09").And.Contain("position", "10.5, -130.25");
        }

        Resolution(written).Should().Be((300, 300));
    }

    // The tag is kept and the pixels stay as they lie, so a viewer turns the picture once, as before.
    [Theory]
    [InlineData("oriented.png")]
    [InlineData("oriented.webp")]
    [InlineData("photo-tagged.jpg")]
    [InlineData("photo-tagged.tiff")]
    public async Task The_orientation_is_kept_and_not_applied(string fixture)
    {
        using var dir = new TempDirectory();
        foreach (ImageFormat format in new[] { ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.WebP, ImageFormat.Tiff })
        {
            string written = await WriteFixtureAsync(fixture, new ImageOutput(format), dir);

            ImageMetadataReader.ReadMetadata(written).OfType<ExifIfd0Directory>().First(d => d.ContainsTag(ExifDirectoryBase.TagOrientation))
                .GetInt32(ExifDirectoryBase.TagOrientation).Should().Be(6, $"{fixture} to {format}");
            PictureReader.Size(written).Should().Be((160, 120));
            PictureReader.Pixels(written).DifferenceFrom(PictureReader.Pixels(TestFileFactory.ImageFixturePath(fixture))).Should().BeLessThan(3);
        }
    }

    [Theory]
    [InlineData(nameof(ImageFormat.Jpeg))]
    [InlineData(nameof(ImageFormat.Png))]
    [InlineData(nameof(ImageFormat.WebP))]
    [InlineData(nameof(ImageFormat.Tiff))]
    public async Task Previews_are_dropped_and_what_lies_beside_them_stays(string target)
    {
        using var dir = new TempDirectory();
        Previews(TestFileFactory.ImageFixturePath("preview.jpg")).Should().Be((true, true, true), "the source has all three");

        string written = await WriteFixtureAsync("preview.jpg", new ImageOutput(Enum.Parse<ImageFormat>(target)), dir);

        Previews(written).Should().Be((false, false, false));
        Text(written).Should().NotContain("what was cut off");
        IReadOnlyList<MetadataExtractor.Directory> tags = ImageMetadataReader.ReadMetadata(written);
        tags.OfType<XmpDirectory>().Single().XmpMeta!.GetPropertyString("http://ns.adobe.com/xap/1.0/", "Label").Should().Be("Kept");
        if (target is nameof(ImageFormat.Jpeg))
        {
            tags.OfType<PhotoshopDirectory>().Single().ContainsTag(PhotoshopDirectory.TagResolutionInfo).Should().BeTrue();
        }
    }

    // A phone's HDR photo is a JPEG with a second one behind it, which says how bright each part may shine. Only the
    // first is written, so nothing may go on promising the second.
    [Theory]
    [InlineData(nameof(ImageFormat.Jpeg))]
    [InlineData(nameof(ImageFormat.Png))]
    [InlineData(nameof(ImageFormat.WebP))]
    [InlineData(nameof(ImageFormat.Tiff))]
    public async Task A_photo_with_a_brightness_map_becomes_one_plain_picture(string target)
    {
        using var dir = new TempDirectory();
        string source = TestFileFactory.ImageFixturePath("gain-map.jpg");
        Text(source).Should().Contain("MPF\0").And.Contain("hdrgm:Version").And.Contain("Item:Semantic=\"GainMap\"");
        Text(source).Split("\u00FF\u00D8\u00FF").Should().HaveCount(3, "there are two pictures in the file");

        ImageHeader header = await EngineRun.OpenAsync(source);
        string written = await EngineRun.WriteAsync(source, new ImageOutput(Enum.Parse<ImageFormat>(target)), dir.Path);

        (header.Width, header.Height).Should().Be((160, 120));
        PictureReader.Pixels(written).DifferenceFrom(PictureReader.Pixels(TestFileFactory.ImageFixturePath("lossless.webp"))).Should().BeLessThan(3);
        foreach (string mark in new[] { "MPF\0", "urn:iso:std:iso:ts:21496", "hdr-gain-map", "hdrgm", "GainMap", "photos/1.0/container", "Item:" })
        {
            Text(written).Should().NotContain(mark);
        }

        Text(written).Split("\u00FF\u00D8\u00FF").Should().HaveCount(target is nameof(ImageFormat.Jpeg) ? 2 : 1);
        ImageMetadataReader.ReadMetadata(written).OfType<XmpDirectory>().Single().XmpMeta!.Properties
            .Where(property => !string.IsNullOrEmpty(property.Path)).Select(property => $"{property.Path}={property.Value}")
            .Should().Equal(["xmp:Label=Kept"], "the rest of the text is about this picture");
    }

    // The film lies behind the picture and is not written. What else the phone notes there is about the picture.
    [Fact]
    public async Task A_motion_photo_stops_promising_its_film()
    {
        using var dir = new TempDirectory();
        byte[] xmp = Encoding.UTF8.GetBytes("""
            http://ns.adobe.com/xap/1.0/|<x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description rdf:about="" xmlns:GCamera="http://ns.google.com/photos/1.0/camera/" GCamera:MotionPhoto="1" GCamera:MotionPhotoVersion="1"
            GCamera:MicroVideo="1" GCamera:MicroVideoOffset="4711" GCamera:PortraitVersion="2">
            <GCamera:MotionPhotoPresentationTimestampUs>5</GCamera:MotionPhotoPresentationTimestampUs></rdf:Description></rdf:RDF></x:xmpmeta>
            """.Replace('|', '\0'));
        byte[] photo = DamagedPictures.Fixture("photo-422.jpg");
        byte[] segment = [0xFF, 0xE1, (byte)((xmp.Length + 2) >> 8), (byte)(xmp.Length + 2), .. xmp];
        string source = Path.Combine(dir.Path, "motion.jpg");
        await File.WriteAllBytesAsync(source, [.. photo[..2], .. segment, .. photo[2..]]);

        string written = await EngineRun.WriteAsync(source, new ImageOutput(ImageFormat.Jpeg), dir.Path);

        ImageMetadataReader.ReadMetadata(written).OfType<XmpDirectory>().Single().XmpMeta!.Properties
            .Where(property => !string.IsNullOrEmpty(property.Path)).Select(property => $"{property.Path}={property.Value}")
            .Should().Equal("GCamera:PortraitVersion=2");
    }

    [Theory]
    [InlineData("photo.gif")]
    [InlineData("lossless.webp")]
    [InlineData("half-transparent.png")]
    [InlineData("cmyk.jpg")]
    public async Task A_picture_without_a_resolution_gets_96_dots_per_inch(string fixture)
    {
        using var dir = new TempDirectory();
        foreach (ImageFormat format in new[] { ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Tiff })
        {
            Resolution(await WriteFixtureAsync(fixture, new ImageOutput(format), dir)).Should().Be((96, 96), $"{fixture} to {format}");
        }
    }

    [Theory]
    [InlineData("photo-tagged.jpg")]
    [InlineData("photo.gif")]
    [InlineData("oriented.webp")]
    public async Task A_given_resolution_replaces_the_one_of_the_source(string fixture)
    {
        using var dir = new TempDirectory();
        foreach (ImageFormat format in new[] { ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Tiff })
        {
            Resolution(await WriteFixtureAsync(fixture, new ImageOutput(format) { Dpi = 150 }, dir)).Should().Be((150, 150), $"{fixture} to {format}");
        }
    }

    // Per inch, per centimetre, and a number no printer has.
    [Theory]
    [InlineData(300, 2, 300)]
    [InlineData(100, 3, 254)]
    [InlineData(0, 2, 96)]
    public async Task The_resolution_of_a_webp_comes_from_its_exif_block(int number, int unit, int expected)
    {
        using var dir = new TempDirectory();
        string source = Path.Combine(dir.Path, "source.webp");
        await File.WriteAllBytesAsync(source, WithExifResolution("oriented.webp", (uint)number, (ushort)unit));

        ImageHeader header = await EngineRun.OpenAsync(source);

        header.HorizontalDpi.Should().BeApproximately(expected, 0.01);
        header.VerticalDpi.Should().BeApproximately(expected, 0.01);
        Resolution(await EngineRun.WriteAsync(source, new ImageOutput(ImageFormat.Png), dir.Path)).Should().Be((expected, expected));
    }

    // The expected colours are worked out by hand from the numbers in the profile, not taken from the library.
    [Theory]
    [InlineData(nameof(ImageFormat.Png), 3)]
    [InlineData(nameof(ImageFormat.WebP), 6)]
    public async Task Inks_become_the_colours_their_profile_says(string target, int most)
    {
        using var dir = new TempDirectory();
        string source = Path.Combine(dir.Path, "inks.jpg");
        await File.WriteAllBytesAsync(source, WithTagsOfThePhoto("cmyk-profile.jpg"));

        string written = await EngineRun.WriteAsync(source, new ImageOutput(Enum.Parse<ImageFormat>(target)), dir.Path);

        PictureSamples picture = PictureReader.Pixels(written);
        int[][] expected = [[0, 164, 196], [219, 78, 143], [246, 227, 82], [27, 27, 27]];
        for (int ink = 0; ink < 4; ink++)
        {
            for (int channel = 0; channel < 3; channel++)
            {
                ((int)picture.At(16 + (32 * ink), 32, channel)).Should().BeCloseTo(expected[ink][channel], (uint)most, $"ink {ink}, channel {channel}");
            }
        }

        ProfileColours(written).Should().Be("RGB ", "the profile of the inks fits no other colours");
        ImageStepOutputTests.Tags(written).Should().Contain("title", "A drawn hill").And.Contain("camera", "Fixture One").And.Contain("orientation", "6");
    }

    // The upper row goes from no ink to full C in steps far smaller than eight bits have; the lower one is the four
    // full inks. Eight bits on the way would leave at most 256 shades.
    [Fact]
    public async Task Sixteen_bit_inks_become_sixteen_bit_colours()
    {
        using var dir = new TempDirectory();
        string source = Path.Combine(dir.Path, "inks.tiff");
        await File.WriteAllBytesAsync(source, InksInSixteenBits((x, y, ink) => y == 0 ? (ink == 0 ? x * 64 : 0) : (ink == x / 256 ? 65535 : 0)));
        (await EngineRun.OpenAsync(source)).Should().Match<ImageHeader>(header => header.Cmyk && header.SixteenBits);

        string written = await EngineRun.WriteAsync(source, new ImageOutput(ImageFormat.Png), dir.Path);

        PictureReader.PngKind(written).Should().Be((16, 2));
        PictureSamples picture = PictureReader.Png16(written);
        int[][] expected = [[0, 164, 196], [219, 78, 143], [246, 227, 82], [27, 27, 27]];
        for (int ink = 0; ink < 4; ink++)
        {
            for (int channel = 0; channel < 3; channel++)
            {
                (picture.At(128 + (256 * ink), 1, channel) / 257).Should().BeCloseTo(expected[ink][channel], 3, $"ink {ink}, channel {channel}");
            }
        }

        Enumerable.Range(0, 1024).Select(x => picture.At(x, 0, 0)).Distinct().Should().HaveCountGreaterThan(600);
        ProfileColours(written).Should().Be("RGB ");
    }

    // cmyk.jpg is the drawing with a little black over it. How a printer without a name mixes its inks is anyone's
    // guess, so the colours only have to be near.
    [Theory]
    [InlineData(nameof(ImageFormat.Png))]
    [InlineData(nameof(ImageFormat.WebP))]
    public async Task Inks_without_a_profile_become_colours_as_well(string target)
    {
        using var dir = new TempDirectory();

        string written = await WriteFixtureAsync("cmyk.jpg", new ImageOutput(Enum.Parse<ImageFormat>(target)), dir);

        PictureReader.Pixels(written).DifferenceFrom(PictureReader.Pixels(TestFileFactory.ImageFixturePath("lossless.webp"))).Should().BeInRange(1, 40);
        ProfileColours(written).Should().Be("RGB ");
    }

    [Theory]
    [InlineData("cmyk.jpg", null)]
    [InlineData("cmyk-profile.jpg", "CMYK")]
    public async Task Inks_stay_inks_in_jpeg_and_tiff(string fixture, string? profile)
    {
        using var dir = new TempDirectory();

        string jpeg = await WriteFixtureAsync(fixture, new ImageOutput(ImageFormat.Jpeg), dir);
        string tiff = await WriteFixtureAsync(fixture, new ImageOutput(ImageFormat.Tiff), dir);

        PictureReader.JpegSampling(jpeg).Split(' ').Should().HaveCount(4);
        PictureReader.Pixels(jpeg).DifferenceFrom(PictureReader.Pixels(TestFileFactory.ImageFixturePath(fixture))).Should().BeLessThan(2.5);
        ExifIfd0Directory tags = ImageMetadataReader.ReadMetadata(tiff).OfType<ExifIfd0Directory>().First();
        (tags.GetInt32(ExifDirectoryBase.TagPhotometricInterpretation), tags.GetInt32(ExifDirectoryBase.TagSamplesPerPixel)).Should().Be((5, 4));
        ProfileColours(jpeg).Should().Be(profile);
        ProfileColours(tiff).Should().Be(profile);
    }

    // 1024x2, not packed, with the profile of cmyk-profile.jpg.
    private static byte[] InksInSixteenBits(Func<int, int, int, int> value)
    {
        const int width = 1024;
        const int pixels = width * 2 * 4 * 2;
        byte[] photo = DamagedPictures.Fixture("cmyk-profile.jpg");
        int name = photo.AsSpan().IndexOf("ICC_PROFILE\0"u8);
        byte[] profile = photo[(name + 14)..(name - 2 + BinaryPrimitives.ReadUInt16BigEndian(photo.AsSpan(name - 2)))];
        (ushort Tag, ushort Type, int Count, int Value)[] tags =
        [
            (256, 4, 1, width), (257, 4, 1, 2), (258, 3, 4, 8), (259, 3, 1, 1), (262, 3, 1, 5), (273, 4, 1, 16), (277, 3, 1, 4),
            (278, 4, 1, 2), (279, 4, 1, pixels), (34675, 7, profile.Length, 16 + pixels),
        ];
        using var file = new MemoryStream();
        using var writer = new BinaryWriter(file);
        writer.Write([(byte)'I', (byte)'I', 42, 0]);
        writer.Write(16 + pixels + profile.Length);
        writer.Write([16, 0, 16, 0, 16, 0, 16, 0]);
        for (int sample = 0; sample < pixels / 2; sample++)
        {
            writer.Write((ushort)value((sample / 4) % width, sample / (4 * width), sample % 4));
        }

        writer.Write(profile);
        writer.Write((ushort)tags.Length);
        foreach ((ushort tag, ushort type, int count, int number) in tags)
        {
            writer.Write(tag);
            writer.Write(type);
            writer.Write(count);
            writer.Write(number);
        }

        writer.Write(0);
        return file.ToArray();
    }

    private static Task<string> WriteFixtureAsync(string fixture, ImageOutput output, TempDirectory dir) =>
        EngineRun.WriteAsync(TestFileFactory.ImageFixturePath(fixture), output, dir.Path);

    private static string? ProfileColours(string path) =>
        ImageMetadataReader.ReadMetadata(path).OfType<IccDirectory>().FirstOrDefault()?.GetString(IccDirectory.TagColorSpace);

    private static string Text(string path) => Encoding.Latin1.GetString(File.ReadAllBytes(path));

    private static (bool Exif, bool Photoshop, bool Xmp) Previews(string path)
    {
        IReadOnlyList<MetadataExtractor.Directory> tags = ImageMetadataReader.ReadMetadata(path);
        return (
            tags.OfType<ExifThumbnailDirectory>().Any(d => d.ContainsTag(ExifThumbnailDirectory.TagThumbnailOffset)),
            tags.OfType<PhotoshopDirectory>().Any(d => d.ContainsTag(PhotoshopDirectory.TagThumbnail)),
            Text(path).Contains("xmp:Thumbnails", StringComparison.Ordinal));
    }

    // A WebP states it only in its EXIF block; the other formats have a place of their own.
    private static (int Horizontal, int Vertical) Resolution(string path)
    {
        if (!string.Equals(PictureReader.Format(path), "WebP", StringComparison.Ordinal))
        {
            return PictureReader.DotsPerInch(path);
        }

        ExifIfd0Directory tags = ImageMetadataReader.ReadMetadata(path).OfType<ExifIfd0Directory>().First();
        tags.GetInt32(ExifDirectoryBase.TagResolutionUnit).Should().Be(2);
        return ((int)Math.Round(tags.GetDouble(ExifDirectoryBase.TagXResolution)), (int)Math.Round(tags.GetDouble(ExifDirectoryBase.TagYResolution)));
    }

    // The four-colour picture with the EXIF and XMP segments of the tagged photo after its first two bytes.
    private static byte[] WithTagsOfThePhoto(string fixture)
    {
        byte[] photo = DamagedPictures.Fixture("photo-tagged.jpg");
        var tags = new List<byte>();
        for (int at = 2; photo[at + 1] != 0xDA;)
        {
            int next = at + 2 + BinaryPrimitives.ReadUInt16BigEndian(photo.AsSpan(at + 2));
            if (photo[at + 1] == 0xE1)
            {
                tags.AddRange(photo[at..next]);
            }

            at = next;
        }

        tags.Should().NotBeEmpty();
        byte[] file = DamagedPictures.Fixture(fixture);
        return [.. file[..2], .. tags, .. file[2..]];
    }

    // Both resolutions of the block point at the fraction 300/1.
    private static byte[] WithExifResolution(string fixture, uint number, ushort unit)
    {
        byte[] file = DamagedPictures.Fixture(fixture);
        int block = file.AsSpan().LastIndexOf("EXIF"u8) + 8;
        block += file.AsSpan(block).StartsWith("Exif\0\0"u8) ? 6 : 0;
        bool little = file[block] == 'I';
        int directory = block + 8;
        int entries = little ? BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(directory)) : BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(directory));
        for (int at = directory + 2; at < directory + 2 + (12 * entries); at += 12)
        {
            int tag = little ? BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(at)) : BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(at));
            if (tag == ExifDirectoryBase.TagResolutionUnit)
            {
                Write16(at + 8, unit);
            }
            else if (tag is ExifDirectoryBase.TagXResolution or ExifDirectoryBase.TagYResolution)
            {
                Write32(block + (int)Read32(at + 8), number);
            }
        }

        return file;

        uint Read32(int at) => little ? BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(at)) : BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at));

        void Write16(int at, ushort value) => (little ? BitConverter.GetBytes(value) : [(byte)(value >> 8), (byte)value]).CopyTo(file, at);

        void Write32(int at, uint value)
        {
            if (little)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at), value);
            }
            else
            {
                BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(at), value);
            }
        }
    }
}
