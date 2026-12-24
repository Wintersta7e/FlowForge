using FlowForge.Core.Imaging;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using Xunit.Abstractions;

namespace FlowForge.Tests.Imaging;

/// <summary>What the engine makes of a planned size.</summary>
public class ImageEngineResizeTests
{
    private readonly ITestOutputHelper _output;

    public ImageEngineResizeTests(ITestOutputHelper output) => _output = output;

    // The library is told two factors, not a size.
    [Fact]
    public async Task Every_size_comes_out_as_planned()
    {
        using var dir = new TempDirectory();
        var random = new Random(11);
        ResizeMode[] modes = Enum.GetValues<ResizeMode>();
        for (int i = 0; i < 250; i++)
        {
            string source = Path.Combine(dir.Path, "plain.png");
            (int width, int height) = (random.Next(1, 700), random.Next(1, 700));
            TestFileFactory.CreateTestPng(source, width, height);
            (int across, int down, ResizeMode mode) = (random.Next(1, 700), random.Next(1, 700), modes[i % modes.Length]);
            ResizePlan plan = ResizeGeometry.Plan(width, height, across, down, mode, keepAspect: true);

            string written = await EngineRun.ResizeAsync(source, ImageFormat.Png, across, down, mode, dir.Path);

            PictureReader.Size(written).Should().Be((plan.Width, plan.Height), $"{width}x{height}, {mode} {across}x{down}");
            File.Delete(written);
        }
    }

    [Theory]
    [InlineData("Crop", 65_535, 1, 1, 100)]
    [InlineData("Crop", 1, 9_000, 1_000, 1)]
    [InlineData("Stretch", 65_535, 1, 1, 65_535)]
    [InlineData("Max", 1, 65_535, null, 1)]
    public async Task Extreme_shapes_come_out_as_planned(string mode, int width, int height, int? boxWidth, int boxHeight)
    {
        using var dir = new TempDirectory();
        string source = Path.Combine(dir.Path, "thin.png");
        TestFileFactory.CreateTestPng(source, width, height);

        string written = await EngineRun.ResizeAsync(source, ImageFormat.Png, boxWidth, boxHeight, Enum.Parse<ResizeMode>(mode), dir.Path);

        PictureReader.Size(written).Should().Be((boxWidth ?? 1, boxHeight));
    }

    // Said as what they are, not as damage.
    [Theory]
    [InlineData("Crop", 1, 65_535, 32_768, 20, nameof(ImageFormat.Png), "the picture is too long and narrow to be cropped to 32768x20.")]
    [InlineData("Stretch", 8, 8, 32_768, 32_768, nameof(ImageFormat.Png), "this picture would be 32768x32768; the limit is 268 million pixels.")]
    [InlineData("Stretch", 8, 8, 16_384, 8, nameof(ImageFormat.WebP), "WebP allows at most 16383 pixels on a side; this picture would be 16384x8.")]
    [InlineData("Crop", 3, 1_000, 32_768, null, nameof(ImageFormat.Png), "PNG allows at most 65535 pixels on a side; this picture would be 32768x10922667.")]
    public async Task Sizes_out_of_reach_are_refused(string mode, int width, int height, int boxWidth, int? boxHeight, string format, string sentence)
    {
        using var dir = new TempDirectory();
        string source = Path.Combine(dir.Path, "plain.png");
        TestFileFactory.CreateTestPng(source, width, height);

        await FluentActions.Awaiting(() => EngineRun.ResizeAsync(source, Enum.Parse<ImageFormat>(format), boxWidth, boxHeight, Enum.Parse<ResizeMode>(mode), dir.Path))
            .Should().ThrowAsync<ImageRefusedException>().WithMessage(sentence);
    }

    // A picture too long for a format may be written in it once it is smaller.
    [Fact]
    public async Task Only_the_new_size_has_to_fit_the_format()
    {
        using var dir = new TempDirectory();
        string source = Path.Combine(dir.Path, "long.png");
        TestFileFactory.CreateTestPng(source, 20_000, 10);

        PictureReader.Size(await EngineRun.ResizeAsync(source, ImageFormat.WebP, 2_000, null, ResizeMode.Max, dir.Path)).Should().Be((2_000, 1));
    }

    [Fact]
    public async Task The_exif_block_states_the_new_size()
    {
        using var dir = new TempDirectory();

        string written = await EngineRun.ResizeAsync(TestFileFactory.ImageFixturePath("photo-tagged.jpg"), ImageFormat.Jpeg, 80, null, ResizeMode.Max, dir.Path);

        ExifSubIfdDirectory tags = ImageMetadataReader.ReadMetadata(written).OfType<ExifSubIfdDirectory>().First();
        (tags.GetInt32(ExifDirectoryBase.TagExifImageWidth), tags.GetInt32(ExifDirectoryBase.TagExifImageHeight)).Should().Be((80, 60));
    }

    // With four inks, zeros would be bare paper.
    [Fact]
    public async Task Bars_of_a_picture_made_of_inks_are_black_ink()
    {
        using var dir = new TempDirectory();

        string written = await EngineRun.ResizeAsync(TestFileFactory.ImageFixturePath("cmyk-profile.jpg"), ImageFormat.Jpeg, 128, 128, ResizeMode.Pad, dir.Path);

        PictureReader.JpegSampling(written).Split(' ').Should().HaveCount(4);
        PictureSamples picture = PictureReader.Pixels(written);
        Enumerable.Range(0, 3).Select(channel => (int)picture.At(64, 4, channel)).Should().OnlyContain(value => value < 6);
        Enumerable.Range(0, 3).Max(channel => (int)picture.At(16, 64, channel)).Should().BeGreaterThan(150, "the inks themselves are kept");
    }

    // A palette holds few colours, and between two of them scaling makes new ones.
    [Fact]
    public async Task A_scaled_picture_with_a_palette_is_packed_like_any_other()
    {
        using var dir = new TempDirectory();
        string source = TestFileFactory.ImageFixturePath("palette.png");

        string scaled = await EngineRun.ResizeAsync(source, ImageFormat.Png, 100, null, ResizeMode.Max, dir.Path);
        string cropped = await EngineRun.ResizeAsync(source, ImageFormat.Png, 160, 60, ResizeMode.Crop, dir.Path);

        _output.WriteLine($"[size] scaled {new FileInfo(scaled).Length}, cropped {new FileInfo(cropped).Length}");
        PictureReader.PngFilters(scaled).Length.Should().BeGreaterThan(1);
        PictureReader.PngFilters(cropped).Should().Equal(0);
    }
}
