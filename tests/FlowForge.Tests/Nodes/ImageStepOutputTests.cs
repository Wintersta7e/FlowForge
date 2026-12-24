using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Base;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.Icc;
using MetadataExtractor.Formats.Xmp;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Nodes;

/// <summary>
/// What a user gets from the image steps, whichever library does the work: sizes, pixels, JPEG quality and tags,
/// read with other tools than that library.
/// </summary>
public class ImageStepOutputTests
{
    private readonly ITestOutputHelper _output;

    public ImageStepOutputTests(ITestOutputHelper output) => _output = output;

    [Theory]
    [MemberData(nameof(Conversions))]
    public async Task Convert_keeps_size_and_pixels(string fixture, string format, double most)
    {
        using var dir = new TempDirectory();
        using RunContext ctx = TestRunContext.Live(dir.StagingRoot);
        PictureSamples source = PictureReader.Pixels(TestFileFactory.ImageFixturePath(fixture));

        string written = await RunAsync(ctx, "ImageConvert", new { format }, TestFileFactory.ImageFixturePath(fixture));

        PictureReader.Format(written).Should().BeEquivalentTo(string.Equals(format, "jpg", StringComparison.Ordinal) ? "JPEG" : format);
        ShouldLookLike(PictureReader.Pixels(written), source, most, $"{fixture} to {format}");
    }

    // Pixels that do not repeat fill the table of the compression again and again.
    [Fact]
    public async Task Convert_keeps_every_pixel_of_noise_in_a_tiff()
    {
        using var dir = new TempDirectory();
        using RunContext ctx = TestRunContext.Live(dir.StagingRoot);
        string source = Path.Combine(dir.Path, "noise.png");
        TestFileFactory.CreateNoise(source, seed: 4);

        string written = await RunAsync(ctx, "ImageConvert", new { format = "tiff" }, source);

        TiffTagReader.ReadCompression(written).Should().Be(5);
        ShouldLookLike(PictureReader.Pixels(written), PictureReader.Pixels(source), most: 0, "noise to tiff");
    }

    [Theory]
    [InlineData("png")]
    [InlineData("webp")]
    public async Task Convert_keeps_transparency(string format)
    {
        using var dir = new TempDirectory();
        using RunContext ctx = TestRunContext.Live(dir.StagingRoot);
        string source = TestFileFactory.ImageFixturePath("half-transparent.png");

        string written = await RunAsync(ctx, "ImageConvert", new { format }, source);

        ShouldLookLike(PictureReader.Pixels(written), PictureReader.Pixels(source), most: 0, $"half-transparent.png to {format}");
    }

    // Opaque red up to 18 from the middle, half of it up to 25, and beyond that nothing, over a hidden green. Colours
    // kept at half the size put the red up to 9 off, with other JPEG writers too.
    [Theory]
    [InlineData("ImageConvert")]
    [InlineData("ImageCompress")]
    public async Task Transparent_parts_become_white_in_a_jpg(string typeKey)
    {
        using var dir = new TempDirectory();
        using RunContext ctx = TestRunContext.Live(dir.StagingRoot);
        object config = string.Equals(typeKey, "ImageConvert", StringComparison.Ordinal) ? new { format = "jpg" } : new { quality = 95, format = "jpg" };

        PictureSamples written = PictureReader.Pixels(await RunAsync(ctx, typeKey, config, TestFileFactory.ImageFixturePath("half-transparent.png")));

        for (int channel = 0; channel < 3; channel++)
        {
            ((int)written.At(2, 2, channel)).Should().BeGreaterThan(250, $"channel {channel}");
            ((int)written.At(31, 31, channel)).Should().BeCloseTo(channel == 0 ? 200 : 40, 12, $"channel {channel}");
        }
    }

    [Fact]
    public async Task Convert_keeps_transparency_in_a_tiff()
    {
        using var dir = new TempDirectory();
        using RunContext ctx = TestRunContext.Live(dir.StagingRoot);
        string source = TestFileFactory.ImageFixturePath("half-transparent.png");

        PictureSamples written = PictureReader.Pixels(await RunAsync(ctx, "ImageConvert", new { format = "tiff" }, source));

        written.Channels.Should().Be(4);
        ShouldLookLike(written, PictureReader.Pixels(source), most: 0, "half-transparent.png to tiff");
    }

    // The number decides, whatever the source was.
    [Theory]
    [InlineData("palette.png")]
    [InlineData("lossless.webp")]
    public async Task Compress_to_webp_obeys_the_quality(string fixture)
    {
        using var dir = new TempDirectory();
        using RunContext ctx = TestRunContext.Live(dir.StagingRoot);
        string source = Path.Combine(dir.Path, "photo.jpg");
        TestFileFactory.CreatePhoto(source, 320, 240, seed: 2, quality: 95);
        string png = Path.Combine(dir.Path, "photo.png");
        File.Copy(await RunAsync(ctx, "ImageConvert", new { format = "png" }, source), png);

        long low = new FileInfo(await RunAsync(ctx, "ImageCompress", new { quality = 30, format = "webp" }, png)).Length;
        long high = new FileInfo(await RunAsync(ctx, "ImageCompress", new { quality = 90, format = "webp" }, png)).Length;
        _output.WriteLine($"[webp] quality 30: {low} bytes, 90: {high} bytes");

        low.Should().BeLessThan(high);
        PictureReader.WebpIsLossless(await RunAsync(ctx, "ImageCompress", new { quality = 90, format = "webp" }, TestFileFactory.ImageFixturePath(fixture))).Should().BeFalse();
    }

    [Theory]
    [InlineData("lossless.webp", true)]
    [InlineData("palette.png", true)]
    [InlineData("photo.gif", true)]
    [InlineData("photo-tagged.jpg", false)]
    [InlineData("photo-tagged.tiff", false)]
    public async Task Convert_to_webp_loses_nothing_of_a_source_that_lost_nothing(string fixture, bool lossless)
    {
        using var dir = new TempDirectory();
        using RunContext ctx = TestRunContext.Live(dir.StagingRoot);

        string written = await RunAsync(ctx, "ImageConvert", new { format = "webp" }, TestFileFactory.ImageFixturePath(fixture));

        PictureReader.WebpIsLossless(written).Should().Be(lossless, "a TIFF is written small rather than exact");
    }

    // A picture shrunk to half its size shows in every pixel the average of four. A shift, a turn, swapped colours
    // or an applied orientation tag would all leave more than the small difference between two ways of shrinking.
    [Theory]
    [InlineData("photo-tagged.jpg", 2.5)]
    [InlineData("lossless.webp", 1)]
    [InlineData("palette.png", 2)]
    [InlineData("photo-tagged.tiff", 1)]
    [InlineData("photo.gif", 2)]
    public async Task Resize_keeps_the_picture_and_its_format(string fixture, double most)
    {
        using var dir = new TempDirectory();
        using RunContext ctx = TestRunContext.Live(dir.StagingRoot);
        string source = TestFileFactory.ImageFixturePath(fixture);

        string written = await RunAsync(ctx, "ImageResize", new { width = 80 }, source);

        PictureReader.Format(written).Should().Be(PictureReader.Format(source));
        ShouldLookLike(PictureReader.Pixels(written), PictureReader.Pixels(source).Halved(), most, $"{fixture} at half its size");
    }

    // Eight bits would leave a difference of about a quarter of a step.
    [Fact]
    public async Task Resize_keeps_sixteen_bits_of_a_png()
    {
        using var dir = new TempDirectory();
        using RunContext ctx = TestRunContext.Live(dir.StagingRoot);
        string source = TestFileFactory.ImageFixturePath("gray-16bit.png");

        string written = await RunAsync(ctx, "ImageResize", new { width = 32 }, source);

        PictureReader.PngKind(written).BitsPerSample.Should().Be(16);
        ShouldLookLike(PictureReader.Png16(written), PictureReader.Png16(source).Halved(), most: 0.05, "gray-16bit.png at half its size");
    }

    [Fact]
    public async Task Convert_keeps_sixteen_bits_in_a_tiff()
    {
        using var dir = new TempDirectory();
        using RunContext ctx = TestRunContext.Live(dir.StagingRoot);
        string source = TestFileFactory.ImageFixturePath("gray-16bit.png");

        PictureSamples written = PictureReader.Pixels(await RunAsync(ctx, "ImageConvert", new { format = "tiff" }, source));

        written.BitsPerSample.Should().Be(16);
        ShouldLookLike(written, PictureReader.Png16(source), most: 0, "gray-16bit.png to tiff");
    }

    // Four inks stay four inks, so a picture made for print is not turned into one for screens.
    [Fact]
    public async Task Cmyk_jpeg_stays_cmyk()
    {
        using var dir = new TempDirectory();
        using RunContext ctx = TestRunContext.Live(dir.StagingRoot);
        string source = TestFileFactory.ImageFixturePath("cmyk.jpg");

        string written = await RunAsync(ctx, "ImageCompress", new { quality = 90 }, source);

        PictureReader.JpegSampling(written).Split(' ').Should().HaveCount(4);
        ShouldLookLike(PictureReader.Pixels(written), PictureReader.Pixels(source), most: 2.5, "cmyk.jpg compressed");
    }

    [Theory]
    [InlineData(60)]
    [InlineData(75)]
    [InlineData(90)]
    [InlineData(95)]
    public async Task Resized_jpeg_keeps_the_quality_of_its_source(int quality)
    {
        using var dir = new TempDirectory();
        using RunContext ctx = TestRunContext.Live(dir.StagingRoot);
        string source = Path.Combine(dir.Path, "photo.jpg");
        TestFileFactory.CreatePhoto(source, 160, 120, seed: 2, quality);

        string written = await RunAsync(ctx, "ImageResize", new { width = 80 }, source);

        _output.WriteLine($"quality {quality}: table sums {PictureReader.JpegTable(source, 0).Sum()} -> {PictureReader.JpegTable(written, 0).Sum()}");
        PictureReader.JpegTable(written, 0).Should().Equal(PictureReader.JpegTable(source, 0));
        PictureReader.JpegTable(written, 1).Should().Equal(PictureReader.JpegTable(source, 1));
    }

    [Fact]
    public async Task Quality_follows_the_brightness_table_when_the_colours_have_another()
    {
        using var dir = new TempDirectory();
        using RunContext ctx = TestRunContext.Live(dir.StagingRoot);
        string source = TestFileFactory.ImageFixturePath("photo-mixed-quality.jpg");

        string written = await RunAsync(ctx, "ImageResize", new { width = 80 }, source);

        _output.WriteLine($"brightness {PictureReader.JpegTable(source, 0).Sum()} -> {PictureReader.JpegTable(written, 0).Sum()}, colours {PictureReader.JpegTable(source, 1).Sum()} -> {PictureReader.JpegTable(written, 1).Sum()}");
        PictureReader.JpegTable(written, 0).Should().Equal(PictureReader.JpegTable(source, 0));
    }

    [Theory]
    [InlineData(false, 75, "2x2 1x1 1x1")]
    [InlineData(false, 95, "2x2 1x1 1x1")]
    [InlineData(true, 75, "1x1 1x1 1x1")]
    [InlineData(true, 95, "1x1 1x1 1x1")]
    public async Task Jpeg_keeps_the_colour_sampling_of_its_source(bool fullColour, int quality, string sampling)
    {
        using var dir = new TempDirectory();
        using RunContext ctx = TestRunContext.Live(dir.StagingRoot);
        string source = Path.Combine(dir.Path, "photo.jpg");
        TestFileFactory.CreatePhoto(source, 160, 120, seed: 2, quality, fullColour);
        PictureReader.JpegSampling(source).Should().Be(sampling);

        PictureReader.JpegSampling(await RunAsync(ctx, "ImageResize", new { width = 80 }, source)).Should().Be(sampling);
        PictureReader.JpegSampling(await RunAsync(ctx, "ImageCompress", new { quality = 60 }, source)).Should().Be(sampling);
    }

    [Theory]
    [InlineData("ImageResize", "jpg")]
    [InlineData("ImageCompress", "jpg")]
    [InlineData("ImageConvert", "png")]
    [InlineData("ImageConvert", "webp")]
    [InlineData("ImageConvert", "tiff")]
    public async Task Tags_of_a_photo_survive(string typeKey, string format)
    {
        using var dir = new TempDirectory();
        using RunContext ctx = TestRunContext.Live(dir.StagingRoot);
        string source = TestFileFactory.ImageFixturePath("photo-tagged.jpg");
        object config = typeKey switch
        {
            "ImageResize" => new { width = 80 },
            "ImageCompress" => new { quality = 80 },
            _ => new { format },
        };

        string written = await RunAsync(ctx, typeKey, config, source);

        Dictionary<string, string?> tags = Tags(written);
        _output.WriteLine($"{typeKey} {format}: {string.Join(" | ", tags.Select(tag => $"{tag.Key}={tag.Value}"))}");
        tags.Should().Contain("orientation", "6").And.Contain("title", "A drawn hill").And.Contain("profile", "1 enUS(sRGB built-in)");

        // Not promised for TIFF, and WebP has no place of its own for the resolution.
        if (format is not "tiff")
        {
            tags.Should().Contain("maker", "Fixture Cameras").And.Contain("camera", "Fixture One")
                .And.Contain("taken", "2024:05:06 07:08:09").And.Contain("position", "10.5, -130.25");
        }

        if (format is not "webp")
        {
            PictureReader.DotsPerInch(written).Should().Be((300, 300));
        }
    }

    // A side of the box that is not set limits nothing, and the shape is kept.
    [Theory]
    [InlineData("max", 1000, 750, 333, null, 333, 250)]
    [InlineData("max", 1000, 750, null, 333, 444, 333)]
    [InlineData("max", 640, 480, 401, 401, 401, 301)]
    [InlineData("max", 3, 1000, 1, null, 1, 333)]
    [InlineData("max", 642, 300, null, 75, 160, 75)]
    [InlineData("min", 640, 480, 401, 401, 535, 401)]
    [InlineData("min", 300, 200, 1000, 1000, 300, 200)]
    [InlineData("min", 300, 200, 400, 100, 300, 200)]
    [InlineData("min", 1000, 750, 333, null, 333, 250)]
    [InlineData("min", 1000, 750, null, 333, 444, 333)]
    [InlineData("min", 300, 200, 1000, null, 300, 200)]
    [InlineData("min", 262, 69, 235, 50, 235, 62)]
    [InlineData("crop", 300, 200, 1000, 1000, 1000, 1000)]
    [InlineData("crop", 1000, 750, 333, null, 333, 250)]
    [InlineData("crop", 1000, 750, null, 333, 444, 333)]
    [InlineData("crop", 300, 200, 600, null, 600, 400)]
    [InlineData("pad", 640, 480, 401, 400, 401, 400)]
    [InlineData("pad", 300, 200, 1000, 1000, 1000, 1000)]
    [InlineData("pad", 1000, 750, 333, null, 333, 250)]
    [InlineData("pad", 1000, 750, null, 333, 444, 333)]
    [InlineData("pad", 300, 200, null, 400, 600, 400)]
    [InlineData("stretch", 1000, 750, 333, null, 333, 250)]
    [InlineData("stretch", 1000, 750, null, 333, 444, 333)]
    [InlineData("stretch", 300, 200, 600, null, 600, 400)]
    [InlineData("stretch", 1000, 750, 200, 400, 200, 400)]
    public async Task Resize_gives_the_size_of_its_mode(string mode, int width, int height, int? boxWidth, int? boxHeight, int newWidth, int newHeight)
    {
        using var dir = new TempDirectory();
        using RunContext ctx = TestRunContext.Live(dir.StagingRoot);
        string source = Path.Combine(dir.Path, "plain.png");
        TestFileFactory.CreateTestPng(source, width, height);

        string written = await RunAsync(ctx, "ImageResize", new { width = boxWidth, height = boxHeight, mode }, source);

        PictureReader.Size(written).Should().Be((newWidth, newHeight));
    }

    // The bars of a picture without transparency are black, and equally wide on both sides.
    [Theory]
    [InlineData(640, 480, 401, 400, 50, 350)]
    [InlineData(300, 200, 1000, 1000, 167, 833)]
    public async Task Pad_puts_the_picture_in_the_middle(int width, int height, int boxWidth, int boxHeight, int firstRow, int lastRow)
    {
        using var dir = new TempDirectory();
        using RunContext ctx = TestRunContext.Live(dir.StagingRoot);
        string source = Path.Combine(dir.Path, "plain.png");
        TestFileFactory.CreateTestPng(source, width, height);

        string written = await RunAsync(ctx, "ImageResize", new { width = boxWidth, height = boxHeight, mode = "pad" }, source);

        PictureSamples picture = PictureReader.Pixels(written);
        int[] rows = [.. Enumerable.Range(0, boxHeight).Where(y => picture.At(boxWidth / 2, y, 2) > 0)];
        _output.WriteLine($"pad {width}x{height} into {boxWidth}x{boxHeight}: content in rows {rows[0]} to {rows[^1]}");
        (rows[0], rows[^1]).Should().Be((firstRow, lastRow));
        Enumerable.Range(0, 4).Select(channel => picture.At(0, 0, channel)).Should().Equal([0, 0, 0, 255]);
    }

    public static TheoryData<string, string, double> Conversions()
    {
        var data = new TheoryData<string, string, double>();
        foreach (string fixture in new[] { "lossless.webp", "palette.png", "photo-tagged.tiff", "photo.gif" })
        {
            data.Add(fixture, "jpg", 3);
            data.Add(fixture, "tiff", 0);
        }

        // A PNG with few colours may be written with a palette that is a little off.
        data.Add("lossless.webp", "png", 0);
        data.Add("photo-tagged.tiff", "png", 0);
        data.Add("palette.png", "png", 1.5);
        data.Add("photo.gif", "png", 1.5);
        data.Add("lossless.webp", "webp", 0);
        data.Add("palette.png", "webp", 0);
        data.Add("photo.gif", "webp", 0);
        data.Add("photo-tagged.tiff", "webp", 3);

        // Two decoders may round the pixels of one JPEG differently.
        data.Add("photo-tagged.jpg", "jpg", 3);
        data.Add("photo-tagged.jpg", "png", 1);
        data.Add("photo-tagged.jpg", "webp", 3);
        data.Add("photo-tagged.jpg", "tiff", 1);

        return data;
    }

    private void ShouldLookLike(PictureSamples written, PictureSamples expected, double most, string what)
    {
        (written.Width, written.Height).Should().Be((expected.Width, expected.Height), what);
        double difference = written.DifferenceFrom(expected);
        _output.WriteLine($"[pixels] {what}: mean difference {difference:F4} of 255, allowed {most}");
        difference.Should().BeLessThanOrEqualTo(most, what);
    }

    internal static Dictionary<string, string?> Tags(string path)
    {
        IReadOnlyList<MetadataExtractor.Directory> all = ImageMetadataReader.ReadMetadata(path);
        ExifIfd0Directory? main = all.OfType<ExifIfd0Directory>().FirstOrDefault(d => d.ContainsTag(ExifDirectoryBase.TagModel));

        // Looked at alone: a TIFF keeps it and loses the camera.
        ExifIfd0Directory? turned = all.OfType<ExifIfd0Directory>().FirstOrDefault(d => d.ContainsTag(ExifDirectoryBase.TagOrientation));
        GeoLocation? position = all.OfType<GpsDirectory>().FirstOrDefault()?.GetGeoLocation();
        return new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["orientation"] = turned?.GetString(ExifDirectoryBase.TagOrientation),
            ["maker"] = main?.GetString(ExifDirectoryBase.TagMake),
            ["camera"] = main?.GetString(ExifDirectoryBase.TagModel),
            ["taken"] = all.OfType<ExifSubIfdDirectory>().FirstOrDefault()?.GetString(ExifDirectoryBase.TagDateTimeOriginal),
            ["position"] = position is null ? null : FormattableString.Invariant($"{position.Value.Latitude}, {position.Value.Longitude}"),
            ["title"] = all.OfType<XmpDirectory>().Select(d => d.XmpMeta?.GetArrayItem("http://purl.org/dc/elements/1.1/", "title", 1)?.Value).FirstOrDefault(),
            ["profile"] = all.OfType<IccDirectory>().FirstOrDefault()?.GetDescription(IccDirectory.TagTagDesc),
        };
    }

    /// <summary>
    /// Runs one image step on a file, which an earlier step may have given the <paramref name="ending"/> of another
    /// format, and returns the path of the content it leaves.
    /// </summary>
    internal static async Task<string> RunAsync(RunContext context, string typeKey, object config, string source, string? ending = null)
    {
        ITransformNode node = NodeRegistry.CreateDefault(NullLoggerFactory.Instance).GetTransform(PipelineBuilder.Node(typeKey, config));
        var job = new FileJob { OriginalPath = source, CurrentPath = ending is null ? source : Path.ChangeExtension(source, ending), ContentPath = source };
        await node.TransformAsync(job, context);
        job.Status.Should().NotBe(FileJobStatus.Failed, job.ErrorMessage);
        return job.ContentPath;
    }
}
