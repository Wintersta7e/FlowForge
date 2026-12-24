using System.Text;
using FlowForge.Core.Execution;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;

namespace FlowForge.Tests.Nodes;

/// <summary>What Image Resize does with transparency, bars, sixteen bits and tags, read with other tools than its library.</summary>
public sealed class ImageResizeOutputTests : IDisposable
{
    private const string Transparent = "half-transparent.png";

    private readonly TempDirectory _dir = new();
    private readonly RunContext _context;

    public ImageResizeOutputTests() => _context = TestRunContext.Live(_dir.StagingRoot);

    public void Dispose()
    {
        _context.Dispose();
        _dir.Dispose();
    }

    // Red in the middle, half of it further out, and beyond that nothing, over a hidden green.
    [Theory]
    [InlineData("max", 24, 24, "png")]
    [InlineData("max", 24, 24, "webp")]
    [InlineData("max", 24, 24, "tiff")]
    [InlineData("crop", 90, 40, "png")]
    [InlineData("pad", 100, 40, "png")]
    [InlineData("stretch", 150, 31, "png")]
    public async Task The_hidden_colour_never_shows_at_a_transparent_edge(string mode, int width, int height, string ending)
    {
        PictureSamples written = PictureReader.Pixels(await ResizeAsync(TestFileFactory.ImageFixturePath(Transparent), new { width, height, mode }, ending));

        written.Channels.Should().Be(4);
        (int X, int Y)[] visible = [.. Places(written).Where(at => written.At(at.X, at.Y, 3) >= 16)];
        visible.Should().NotBeEmpty();
        visible.Where(at => written.At(at.X, at.Y, 1) > 60 || written.At(at.X, at.Y, 0) < 180).Should().BeEmpty();
        Places(written).Count(at => written.At(at.X, at.Y, 3) == 0).Should().BeGreaterThan(0, "the rest stays transparent");
    }

    // An earlier step changed the ending, so the step writes a format without transparency.
    [Theory]
    [InlineData("max")]
    [InlineData("pad")]
    public async Task Transparent_parts_and_their_bars_become_white_in_a_jpg(string mode)
    {
        PictureSamples written = PictureReader.Pixels(await ResizeAsync(TestFileFactory.ImageFixturePath(Transparent), new { width = 64, height = 32, mode }, "jpg"));

        ShouldBe(written, 0, 0, [255, 255, 255], most: 9);
        ShouldBe(written, written.Width - 1, written.Height - 1, [255, 255, 255], most: 9);
        ShouldBe(written, written.Width / 2, written.Height / 2, [200, 40, 40], most: 12);
    }

    [Fact]
    public async Task Bars_beside_a_picture_with_transparency_are_transparent()
    {
        PictureSamples written = PictureReader.Pixels(await ResizeAsync(TestFileFactory.ImageFixturePath(Transparent), new { width = 100, height = 64, mode = "pad" }));

        (written.Width, written.Height).Should().Be((100, 64));
        written.At(0, 32, 3).Should().Be(0);
        written.At(50, 32, 3).Should().Be(255);
        written.At(99, 32, 3).Should().Be(0);
    }

    [Theory]
    [InlineData("photo-tagged.jpg")]
    [InlineData("photo-tagged.tiff")]
    [InlineData("lossless.webp")]
    [InlineData("photo.gif")]
    [InlineData("cmyk.jpg")]
    [InlineData("ccitt-g4.tiff")]
    public async Task Bars_beside_a_picture_without_transparency_are_black(string fixture)
    {
        PictureSamples written = PictureReader.Pixels(await ResizeAsync(TestFileFactory.ImageFixturePath(fixture), new { width = 64, height = 96, mode = "pad" }));

        (written.Width, written.Height).Should().Be((64, 96));
        ShouldBe(written, 32, 0, [0, 0, 0], most: 6);
        ShouldBe(written, 32, 95, [0, 0, 0], most: 6);
    }

    // The value of each pixel tells its place, and nothing is scaled here.
    [Theory]
    [InlineData(48, 48, 8, 0)]
    [InlineData(64, 21, 0, 14)]
    public async Task A_crop_takes_the_middle(int width, int height, int left, int top)
    {
        PictureSamples written = PictureReader.Png16(await ResizeAsync(TestFileFactory.ImageFixturePath("gray-16bit.png"), new { width, height, mode = "crop" }));

        Places(written).Where(at => written.At(at.X, at.Y, 0) != 300 + (821 * (at.X + left)) + (173 * (at.Y + top))).Should().BeEmpty();
    }

    // One colour that eight bits cannot hold, under transparency that changes from column to column.
    [Theory]
    [InlineData("png", "max")]
    [InlineData("tiff", "max")]
    [InlineData("png", "pad")]
    [InlineData("png", "stretch")]
    public async Task Sixteen_bits_survive_with_transparency(string ending, string mode)
    {
        string source = Path.Combine(_dir.Path, "deep.png");
        TestFileFactory.CreatePng16(source, 64, 32, channels: 4, (x, _, channel) => channel switch { 0 => 12_345, 1 => 54_321, 2 => 777, _ => (ushort)(20_011 + (601 * x)) });

        string file = await ResizeAsync(source, new { width = 32, height = 40, mode }, ending);

        PictureSamples written = ending is "png" ? PictureReader.Png16(file) : PictureReader.Pixels(file);
        (written.BitsPerSample, written.Channels).Should().Be((16, 4));
        for (int x = 0; x < 32; x++)
        {
            int[] pixel = [.. Enumerable.Range(0, 4).Select(channel => (int)written.At(x, written.Height / 2, channel))];
            pixel[0].Should().BeCloseTo(12_345, 2);
            pixel[1].Should().BeCloseTo(54_321, 2);
            pixel[2].Should().BeCloseTo(777, 2);
            if (x is > 3 and < 28)
            {
                pixel[3].Should().BeCloseTo(20_011 + (1_202 * x) + 300, 3, $"column {x}");
            }
        }
    }

    [Fact]
    public async Task Sixteen_bit_transparency_becomes_white_in_a_jpg()
    {
        string source = Path.Combine(_dir.Path, "deep.png");
        TestFileFactory.CreatePng16(source, 64, 64, channels: 4, (x, _, channel) => channel == 3 ? (ushort)(x < 32 ? 0 : 65_535) : (ushort)20_000);

        PictureSamples written = PictureReader.Pixels(await ResizeAsync(source, new { width = 32 }, "jpg"));

        ShouldBe(written, 4, 4, [255, 255, 255], most: 2);
        ShouldBe(written, 28, 28, [78, 78, 78], most: 2);
    }

    [Theory]
    [InlineData("oriented.png")]
    [InlineData("oriented.webp")]
    [InlineData("photo-tagged.jpg")]
    [InlineData("photo-tagged.tiff")]
    public async Task The_orientation_is_kept_and_the_pixels_are_not_turned(string fixture)
    {
        string source = TestFileFactory.ImageFixturePath(fixture);

        string written = await ResizeAsync(source, new { width = 80 });

        ImageMetadataReader.ReadMetadata(written).OfType<ExifIfd0Directory>().First(d => d.ContainsTag(ExifDirectoryBase.TagOrientation))
            .GetInt32(ExifDirectoryBase.TagOrientation).Should().Be(6);
        PictureReader.Pixels(written).DifferenceFrom(PictureReader.Pixels(source).Halved()).Should().BeLessThan(3);
    }

    [Theory]
    [InlineData("photo-tagged.jpg", "jpg")]
    [InlineData("photo-tagged.jpg", "png")]
    [InlineData("oriented.webp", "tiff")]
    [InlineData("photo.gif", "jpg")]
    public async Task The_given_resolution_is_written(string fixture, string ending)
    {
        string source = TestFileFactory.ImageFixturePath(fixture);

        PictureReader.DotsPerInch(await ResizeAsync(source, new { width = 80, dpi = 150 }, ending)).Should().Be((150, 150));
    }

    [Theory]
    [InlineData("crop")]
    [InlineData("max")]
    public async Task What_was_cut_off_does_not_live_on_in_a_preview(string mode)
    {
        string source = TestFileFactory.ImageFixturePath("preview.jpg");
        Text(source).Should().Contain("what was cut off");

        Text(await ResizeAsync(source, new { width = 60, height = 60, mode })).Should().NotContain("what was cut off").And.Contain("Kept");
    }

    // The map says how bright each part of the whole picture may shine, so it fits neither a smaller nor a cropped one.
    [Theory]
    [InlineData("crop")]
    [InlineData("max")]
    public async Task A_photo_with_a_brightness_map_becomes_one_plain_picture(string mode)
    {
        string text = Text(await ResizeAsync(TestFileFactory.ImageFixturePath("gain-map.jpg"), new { width = 60, height = 60, mode }));

        foreach (string mark in new[] { "MPF\0", "urn:iso:std:iso:ts:21496", "hdrgm", "GainMap", "photos/1.0/container" })
        {
            text.Should().NotContain(mark);
        }

        text.Split("\u00FF\u00D8\u00FF").Should().HaveCount(2);
    }

    // The value of each pixel tells its place in the source, so a picture that moved by half a pixel is found out.
    [Theory]
    [InlineData(128, 96)]
    [InlineData(640, 480)]
    [InlineData(64, 96)]
    [InlineData(32, 96)]
    [InlineData(100, 20)]
    [InlineData(45, 33)]
    public async Task Scaling_moves_nothing(int width, int height)
    {
        PictureSamples written = PictureReader.Png16(await ResizeAsync(TestFileFactory.ImageFixturePath("gray-16bit.png"), new { width, height, mode = "stretch" }));

        // Near the borders there is less to calculate with.
        foreach ((int x, int y) in Places(written).Where(at => at.X > width / 4 && at.X < width * 3 / 4 && at.Y > height / 4 && at.Y < height * 3 / 4))
        {
            double expected = 300 + (821 * (((x + 0.5) * 64 / width) - 0.5)) + (173 * (((y + 0.5) * 48 / height) - 0.5));
            ((double)written.At(x, y, 0)).Should().BeApproximately(expected, 60, $"{x}, {y}");
        }
    }

    [Theory]
    [InlineData(12_345)]
    [InlineData(52_367)]
    public async Task One_shade_in_sixteen_bits_stays_one_shade(int shade)
    {
        string source = Path.Combine(_dir.Path, "flat.png");
        TestFileFactory.CreatePng16(source, 640, 48, channels: 1, (_, _, _) => (ushort)shade);

        PictureSamples written = PictureReader.Png16(await ResizeAsync(source, new { width = 401 }));

        Places(written).Where(at => written.At(at.X, at.Y, 0) != shade).Should().BeEmpty();
    }

    [Fact]
    public async Task A_valid_bigtiff_is_resized()
    {
        string source = TestFileFactory.ImageFixturePath("bigtiff.tiff");
        string whole = await ImageStepOutputTests.RunAsync(_context, "ImageConvert", new { format = "png" }, source);

        string written = await ResizeAsync(source, new { width = 16 }, "png");

        PictureReader.Pixels(written).DifferenceFrom(PictureReader.Pixels(whole).Halved()).Should().BeLessThan(10);
    }

    private Task<string> ResizeAsync(string source, object config, string? ending = null) =>
        ImageStepOutputTests.RunAsync(_context, "ImageResize", config, source, ending);

    private static string Text(string path) => Encoding.Latin1.GetString(File.ReadAllBytes(path));

    private static IEnumerable<(int X, int Y)> Places(PictureSamples picture) =>
        from y in Enumerable.Range(0, picture.Height)
        from x in Enumerable.Range(0, picture.Width)
        select (x, y);

    // A grey picture has one channel for all three colours.
    private static void ShouldBe(PictureSamples picture, int x, int y, int[] colour, int most)
    {
        for (int channel = 0; channel < 3; channel++)
        {
            ((int)picture.At(x, y, picture.Channels < 3 ? 0 : channel)).Should().BeCloseTo(colour[channel], (uint)most, $"channel {channel} at {x}, {y}");
        }
    }
}
