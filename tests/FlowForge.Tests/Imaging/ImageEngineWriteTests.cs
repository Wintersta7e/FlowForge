using FlowForge.Core.Imaging;
using FlowForge.Tests.Helpers;
using FlowForge.Tests.Nodes;
using FluentAssertions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Imaging;

/// <summary>What the engine writes: pixels and the settings of each format, read with other tools than its library.</summary>
public class ImageEngineWriteTests
{
    private const string Halved = "2x2 1x1 1x1";
    private const string Full = "1x1 1x1 1x1";

    private readonly ITestOutputHelper _output;

    public ImageEngineWriteTests(ITestOutputHelper output) => _output = output;

    // The same pictures and bounds the image steps are held to.
    [Theory]
    [MemberData(nameof(ImageStepOutputTests.Conversions), MemberType = typeof(ImageStepOutputTests))]
    public async Task Size_and_pixels_are_kept(string fixture, string target, double most)
    {
        using var dir = new TempDirectory();
        ImageFormat format = ImageFormats.ConvertTarget(target)!.Value;

        string written = await WriteFixtureAsync(fixture, new ImageOutput(format), dir);

        PictureReader.Format(written).Should().Be(format is ImageFormat.Jpeg ? "JPEG" : ImageFormats.NameOf(format));
        ShouldLookLike(written, PictureReader.Pixels(TestFileFactory.ImageFixturePath(fixture)), most, $"{fixture} to {target}");
    }

    [Fact]
    public async Task A_gif_is_written_as_one_picture()
    {
        using var dir = new TempDirectory();

        string written = await WriteFixtureAsync("photo.gif", new ImageOutput(ImageFormat.Gif), dir);

        PictureReader.Format(written).Should().Be("GIF");
        PictureReader.FrameCount(written).Should().Be(1);
        ShouldLookLike(written, PictureReader.Pixels(TestFileFactory.ImageFixturePath("photo.gif")), most: 2, "photo.gif to gif");
    }

    // A fax decoder that gives up paints the rest white, so the healthy ones are compared dot by dot.
    [Theory]
    [InlineData("ccitt-g3.tiff")]
    [InlineData("ccitt-g4.tiff")]
    public async Task Every_dot_of_a_fax_is_kept(string fixture)
    {
        using var dir = new TempDirectory();

        PictureSamples written = PictureReader.Pixels(await WriteFixtureAsync(fixture, new ImageOutput(ImageFormat.Png), dir));

        (written.Width, written.Height).Should().Be((64, 48));
        Dots(written).Where(dot => dot.Value != (((dot.X + dot.Y) / 8) % 2 == 0 ? 0 : 255)).Should().BeEmpty();
    }

    [Theory]
    [InlineData(60)]
    [InlineData(75)]
    [InlineData(90)]
    [InlineData(95)]
    public async Task A_jpeg_keeps_the_quality_of_its_source_unless_another_is_given(int quality)
    {
        using var dir = new TempDirectory();
        string source = Photo(dir, quality);

        string kept = await EngineRun.WriteAsync(source, new ImageOutput(ImageFormat.Jpeg), dir.Path);
        string given = await EngineRun.WriteAsync(source, new ImageOutput(ImageFormat.Jpeg) { Quality = 40 }, dir.Path);

        PictureReader.JpegTable(kept, 0).Should().Equal(PictureReader.JpegTable(source, 0));
        PictureReader.JpegTable(kept, 1).Should().Equal(PictureReader.JpegTable(source, 1));
        PictureReader.JpegTable(given, 0).Should().Equal(PictureReader.JpegTable(Photo(dir, 40), 0));
    }

    [Fact]
    public async Task The_colours_of_a_jpeg_follow_the_quality_of_its_brightness()
    {
        using var dir = new TempDirectory();
        string source = TestFileFactory.ImageFixturePath("photo-mixed-quality.jpg");
        string even = Photo(dir, 90);

        string written = await EngineRun.WriteAsync(source, new ImageOutput(ImageFormat.Jpeg), dir.Path);

        PictureReader.JpegTable(written, 0).Should().Equal(PictureReader.JpegTable(source, 0));
        PictureReader.JpegTable(written, 1).Should().Equal(PictureReader.JpegTable(even, 1)).And.NotEqual(PictureReader.JpegTable(source, 1));
    }

    [Fact]
    public async Task A_jpeg_from_another_format_gets_quality_75_and_halved_colours()
    {
        using var dir = new TempDirectory();

        string written = await WriteFixtureAsync("palette.png", new ImageOutput(ImageFormat.Jpeg), dir);

        PictureReader.JpegTable(written, 0).Should().Equal(PictureReader.JpegTable(Photo(dir, 75), 0));
        PictureReader.JpegSampling(written).Should().Be(Halved);
        PictureReader.JpegSampling(await WriteFixtureAsync("palette.png", new ImageOutput(ImageFormat.Jpeg) { Quality = 95 }, dir))
            .Should().Be(Halved, "a high quality alone does not ask for the larger file");
    }

    // The library writes colours halved or whole, so what lies between goes up, never down.
    [Theory]
    [InlineData(null)]
    [InlineData(60)]
    [InlineData(95)]
    public async Task A_jpeg_never_loses_colour_detail_its_source_had(int? quality)
    {
        using var dir = new TempDirectory();
        var output = new ImageOutput(ImageFormat.Jpeg) { Quality = quality };
        PictureReader.JpegSampling(TestFileFactory.ImageFixturePath("photo-422.jpg")).Should().Be("2x1 1x1 1x1");

        PictureReader.JpegSampling(await WriteFixtureAsync("photo-422.jpg", output, dir)).Should().Be(Full);
        PictureReader.JpegSampling(await EngineRun.WriteAsync(Photo(dir, 95, fullColour: true), output, dir.Path)).Should().Be(Full);
        PictureReader.JpegSampling(await EngineRun.WriteAsync(Photo(dir, 95), output, dir.Path)).Should().Be(Halved);
    }

    // Opaque red up to 18 from the middle, half of it up to 25, and beyond that nothing, over a hidden green.
    [Fact]
    public async Task Transparent_parts_become_white_in_a_jpeg()
    {
        using var dir = new TempDirectory();

        PictureSamples written = PictureReader.Pixels(await WriteFixtureAsync("half-transparent.png", new ImageOutput(ImageFormat.Jpeg) { Quality = 100 }, dir));

        ShouldBe(written, x: 2, y: 2, [255, 255, 255], most: 2);
        ShouldBe(written, x: 31, y: 31, [200, 40, 40], most: 4);
        ShouldBe(written, x: 31, y: 10, [227, 147, 147], most: 12);
    }

    [Fact]
    public async Task Sixteen_bit_transparency_becomes_white_too()
    {
        using var dir = new TempDirectory();
        string source = Path.Combine(dir.Path, "deep.png");
        TestFileFactory.CreatePng16(source, 32, 32, channels: 4, (x, _, channel) => channel == 3 ? (ushort)(x < 16 ? 0 : 65535) : (ushort)20_000);

        PictureSamples written = PictureReader.Pixels(await EngineRun.WriteAsync(source, new ImageOutput(ImageFormat.Jpeg) { Quality = 100 }, dir.Path));

        ShouldBe(written, x: 4, y: 4, [255, 255, 255], most: 1);
        ShouldBe(written, x: 28, y: 28, [78, 78, 78], most: 1);
    }

    [Theory]
    [InlineData(nameof(ImageFormat.Png))]
    [InlineData(nameof(ImageFormat.WebP))]
    public async Task Transparency_is_kept_where_the_format_has_it(string target)
    {
        using var dir = new TempDirectory();

        string written = await WriteFixtureAsync("half-transparent.png", new ImageOutput(Enum.Parse<ImageFormat>(target)), dir);

        ShouldLookLike(written, PictureReader.Pixels(TestFileFactory.ImageFixturePath("half-transparent.png")), most: 0, $"half-transparent.png to {target}");
    }

    [Fact]
    public async Task Sixteen_bits_stay_sixteen_bits_in_png_and_tiff()
    {
        using var dir = new TempDirectory();
        PictureSamples grey = PictureReader.Png16(TestFileFactory.ImageFixturePath("gray-16bit.png"));
        string colour = Path.Combine(dir.Path, "colour.png");
        TestFileFactory.CreatePng16(colour, 24, 16, channels: 4, (x, y, channel) => (ushort)(1000 + (2501 * x) + (301 * y) + (77 * channel)));

        PictureReader.Png16(await WriteFixtureAsync("gray-16bit.png", new ImageOutput(ImageFormat.Png), dir)).Values.Should().Equal(grey.Values);
        PictureReader.Pixels(await WriteFixtureAsync("gray-16bit.png", new ImageOutput(ImageFormat.Tiff), dir)).Values.Should().Equal(grey.Values);
        PictureReader.Png16(await EngineRun.WriteAsync(colour, new ImageOutput(ImageFormat.Png), dir.Path)).Values.Should().Equal(PictureReader.Png16(colour).Values);
    }

    [Theory]
    [InlineData(nameof(ImageFormat.Jpeg), 1.5)]
    [InlineData(nameof(ImageFormat.WebP), 0.6)]
    public async Task Sixteen_bits_are_rounded_to_eight_where_the_format_has_no_more(string target, double most)
    {
        using var dir = new TempDirectory();

        string written = await WriteFixtureAsync("gray-16bit.png", new ImageOutput(Enum.Parse<ImageFormat>(target)), dir);

        ShouldLookLike(written, PictureReader.Png16(TestFileFactory.ImageFixturePath("gray-16bit.png")), most, $"gray-16bit.png to {target}");
    }

    [Fact]
    public async Task A_png_with_a_palette_keeps_its_colours_and_is_not_filtered()
    {
        using var dir = new TempDirectory();

        string palette = await WriteFixtureAsync("palette.png", new ImageOutput(ImageFormat.Png), dir);
        string photo = await EngineRun.WriteAsync(Photo(dir, 95), new ImageOutput(ImageFormat.Png), dir.Path);

        PictureReader.PngKind(palette).BitsPerSample.Should().Be(8);
        PictureReader.Pixels(palette).Values.Should().Equal(PictureReader.Pixels(TestFileFactory.ImageFixturePath("palette.png")).Values);
        PictureReader.PngFilters(palette).Should().Equal(0);
        PictureReader.PngFilters(photo).Length.Should().BeGreaterThan(1, "a photo is much larger without");
    }

    // What the steps wrote with the picture library before this one, for the same two pictures. A drawing without any
    // grain is another matter: it may come out a sixth larger.
    [Theory]
    [InlineData(400, 300, 150_596)]
    [InlineData(800, 600, 550_908)]
    public async Task A_photo_as_png_is_at_most_a_twentieth_larger_than_before(int width, int height, long before)
    {
        using var dir = new TempDirectory();
        string source = Path.Combine(dir.Path, "photo.jpg");
        TestFileFactory.CreatePhoto(source, width, height, seed: 2, quality: 90, grain: 8);

        long now = new FileInfo(await EngineRun.WriteAsync(source, new ImageOutput(ImageFormat.Png), dir.Path)).Length;

        _output.WriteLine($"[size] photo {width}x{height} as PNG: {now} bytes, before {before}, {(double)now / before:P1}");
        now.Should().BeLessThanOrEqualTo(before * 105 / 100);
    }

    [Fact]
    public async Task The_png_level_decides_how_hard_it_is_packed()
    {
        using var dir = new TempDirectory();
        string source = Photo(dir, 90);
        var sizes = new List<long>();
        foreach (int level in new[] { 0, 1, 9 })
        {
            sizes.Add(new FileInfo(await EngineRun.WriteAsync(source, new ImageOutput(ImageFormat.Png) { PngLevel = level }, dir.Path)).Length);
        }

        sizes.Should().BeInDescendingOrder().And.OnlyHaveUniqueItems();
    }

    [Theory]
    [InlineData("lossless.webp", true)]
    [InlineData("palette.png", true)]
    [InlineData("photo.gif", true)]
    [InlineData("photo-tagged.jpg", false)]
    [InlineData("photo-tagged.tiff", false)]
    public async Task A_webp_is_lossless_only_for_a_source_that_was_and_without_a_quality(string fixture, bool lossless)
    {
        using var dir = new TempDirectory();

        PictureReader.WebpIsLossless(await WriteFixtureAsync(fixture, new ImageOutput(ImageFormat.WebP), dir)).Should().Be(lossless);
        PictureReader.WebpIsLossless(await WriteFixtureAsync(fixture, new ImageOutput(ImageFormat.WebP) { Quality = 80 }, dir)).Should().BeFalse();
    }

    [Fact]
    public async Task The_quality_of_a_webp_decides_its_size()
    {
        using var dir = new TempDirectory();
        string source = Photo(dir, 95);
        string lossy = await EngineRun.WriteAsync(source, new ImageOutput(ImageFormat.WebP) { Quality = 30 }, dir.Path);

        long unset = new FileInfo(await EngineRun.WriteAsync(source, new ImageOutput(ImageFormat.WebP), dir.Path)).Length;
        long at75 = new FileInfo(await EngineRun.WriteAsync(source, new ImageOutput(ImageFormat.WebP) { Quality = 75 }, dir.Path)).Length;

        unset.Should().Be(at75).And.BeGreaterThan(new FileInfo(lossy).Length);
        PictureReader.WebpIsLossless(await EngineRun.WriteAsync(lossy, new ImageOutput(ImageFormat.WebP), dir.Path)).Should().BeFalse("its source was not");
    }

    [Theory]
    [InlineData("photo-tagged.jpg")]
    [InlineData("ccitt-g3.tiff")]
    [InlineData("cmyk.jpg")]
    public async Task A_tiff_is_always_packed_with_lzw(string fixture)
    {
        using var dir = new TempDirectory();

        TiffTagReader.ReadCompression(await WriteFixtureAsync(fixture, new ImageOutput(ImageFormat.Tiff), dir)).Should().Be(5);
    }

    [Theory]
    [InlineData(nameof(ImageFormat.WebP), 16_383, "WebP allows at most 16383 pixels on a side; this picture would be 16384x1.")]
    [InlineData(nameof(ImageFormat.Jpeg), 65_500, "JPG allows at most 65500 pixels on a side; this picture would be 65501x1.")]
    public async Task Sides_a_format_does_not_have_are_refused(string target, int most, string sentence)
    {
        using var dir = new TempDirectory();
        var output = new ImageOutput(Enum.Parse<ImageFormat>(target));
        string fits = Path.Combine(dir.Path, "fits.png");
        string tooLong = Path.Combine(dir.Path, "too-long.png");
        TestFileFactory.CreateTestPng(fits, most, 1);
        TestFileFactory.CreateTestPng(tooLong, most + 1, 1);

        PictureReader.Size(await EngineRun.WriteAsync(fits, output, dir.Path)).Should().Be((most, 1));
        await FluentActions.Awaiting(() => EngineRun.WriteAsync(tooLong, output, dir.Path)).Should().ThrowAsync<ImageRefusedException>().WithMessage(sentence);
        PictureReader.Size(await EngineRun.WriteAsync(tooLong, new ImageOutput(ImageFormat.Png), dir.Path)).Should().Be((most + 1, 1));
    }

    private static Task<string> WriteFixtureAsync(string fixture, ImageOutput output, TempDirectory dir) =>
        EngineRun.WriteAsync(TestFileFactory.ImageFixturePath(fixture), output, dir.Path);

    private static string Photo(TempDirectory dir, int quality, bool fullColour = false)
    {
        string path = Path.Combine(dir.Path, $"photo-{quality}-{fullColour}.jpg");
        TestFileFactory.CreatePhoto(path, 160, 120, seed: 2, quality, fullColour);
        return path;
    }

    private static IEnumerable<(int X, int Y, int Value)> Dots(PictureSamples picture) =>
        from y in Enumerable.Range(0, picture.Height)
        from x in Enumerable.Range(0, picture.Width)
        select (x, y, (int)picture.At(x, y, 0));

    private static void ShouldBe(PictureSamples picture, int x, int y, int[] colour, int most)
    {
        for (int channel = 0; channel < 3; channel++)
        {
            ((int)picture.At(x, y, channel)).Should().BeCloseTo(colour[channel], (uint)most, $"channel {channel} at {x}, {y}");
        }
    }

    private void ShouldLookLike(string written, PictureSamples expected, double most, string what)
    {
        double difference = PictureReader.Pixels(written).DifferenceFrom(expected);
        _output.WriteLine($"[pixels] {what}: mean difference {difference:F4} of 255, allowed {most}");
        difference.Should().BeLessThanOrEqualTo(most, what);
    }
}
