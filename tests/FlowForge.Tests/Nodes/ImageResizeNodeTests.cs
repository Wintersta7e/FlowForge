using System.Text.Json;
using FluentAssertions;
using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Transforms;
using FlowForge.Core.Nodes.Base;
using FlowForge.Tests.Helpers;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlowForge.Tests.Nodes;

public class ImageResizeNodeTests
{
    // How the two formats number their units of resolution.
    private const byte PngPerMetre = 1;
    private const byte JpegPerInch = 1;
    private const byte JpegPerCentimetre = 2;

    private static Dictionary<string, JsonElement> MakeConfig(object config)
    {
        string json = JsonSerializer.Serialize(config);
        var doc = JsonDocument.Parse(json);
        return doc.RootElement.EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.Clone());
    }

    [Fact]
    public async Task Resize_by_max_width_maintains_aspect()
    {
        using var dir = new TempDirectory();
        using RunContext ctx = TestRunContext.Live(dir.StagingRoot);
        string filePath = Path.Combine(dir.Path, "wide.jpg");
        TestFileFactory.CreateTestImage(filePath, width: 800, height: 600);
        byte[] sourceBytes = await File.ReadAllBytesAsync(filePath);

        var node = new ImageResizeNode(NullLogger<ImageResizeNode>.Instance);
        node.Configure(MakeConfig(new { width = 400, mode = "max" }));

        var job = new FileJob
        {
            OriginalPath = filePath,
            CurrentPath = filePath,
            ContentPath = filePath
        };

        IEnumerable<FileJob> result = await node.TransformAsync(job, ctx);
        result.Should().HaveCount(1);

        PictureReader.Size(job.ContentPath).Should().Be((400, 300), "the shape is kept");
        (await File.ReadAllBytesAsync(filePath)).Should().Equal(sourceBytes, "the source is never rewritten");
    }

    [Fact]
    public async Task Resize_by_max_height()
    {
        using var dir = new TempDirectory();
        using RunContext ctx = TestRunContext.Live(dir.StagingRoot);
        string filePath = Path.Combine(dir.Path, "tall.jpg");
        TestFileFactory.CreateTestImage(filePath, width: 600, height: 800);
        byte[] sourceBytes = await File.ReadAllBytesAsync(filePath);

        var node = new ImageResizeNode(NullLogger<ImageResizeNode>.Instance);
        node.Configure(MakeConfig(new { height = 400, mode = "max" }));

        var job = new FileJob
        {
            OriginalPath = filePath,
            CurrentPath = filePath,
            ContentPath = filePath
        };

        IEnumerable<FileJob> result = await node.TransformAsync(job, ctx);
        result.Should().HaveCount(1);

        PictureReader.Size(job.ContentPath).Should().Be((300, 400), "the shape is kept");
        (await File.ReadAllBytesAsync(filePath)).Should().Equal(sourceBytes, "the source is never rewritten");
    }

    [Theory]
    [InlineData("small.jpg", 800, 600, 2048, 2048, "max", 800, 600)]
    [InlineData("small.png", 800, 600, 2048, 2048, "max", 800, 600)]
    [InlineData("small.png", 800, 600, 2048, 2048, null, 800, 600)]
    [InlineData("exact.png", 800, 600, 800, 600, "max", 800, 600)]
    [InlineData("small.jpg", 800, 600, 2048, null, "max", 800, 600)]
    [InlineData("small.jpg", 800, 600, null, 2048, "max", 800, 600)]
    [InlineData("large.jpg", 3000, 2000, 2048, 2048, "max", 2048, 1365)]
    [InlineData("large.png", 3000, 2000, 2048, 2048, "max", 2048, 1365)]
    [InlineData("large.jpg", 3000, 2000, 2048, null, "max", 2048, 1365)]
    [InlineData("large.jpg", 3000, 2000, null, 1000, "max", 1500, 1000)]
    [InlineData("tall.png", 300, 1200, 600, 600, "max", 150, 600)]
    [InlineData("small.png", 800, 600, 2048, 2048, "crop", 2048, 2048)]
    [InlineData("small.png", 800, 600, 2048, 2048, "pad", 2048, 2048)]
    [InlineData("small.png", 800, 600, 2048, 2048, "stretch", 2048, 2048)]
    [InlineData("small.png", 800, 600, 2048, 2048, "min", 800, 600)]
    public async Task Max_shrinks_but_never_enlarges_and_other_modes_keep_their_sizes(
        string name, int sourceWidth, int sourceHeight, int? width, int? height, string? mode, int expectedWidth, int expectedHeight)
    {
        using var dir = new TempDirectory();
        using RunContext ctx = TestRunContext.Live(dir.StagingRoot);
        string filePath = Path.Combine(dir.Path, name);
        if (string.Equals(Path.GetExtension(name), ".png", StringComparison.Ordinal))
        {
            TestFileFactory.CreateTestPng(filePath, sourceWidth, sourceHeight);
        }
        else
        {
            TestFileFactory.CreateTestImage(filePath, sourceWidth, sourceHeight);
        }

        var node = new ImageResizeNode(NullLogger<ImageResizeNode>.Instance);
        node.Configure(MakeConfig(new { width, height, mode }));
        var job = new FileJob { OriginalPath = filePath, CurrentPath = filePath, ContentPath = filePath };

        await node.TransformAsync(job, ctx);

        PictureReader.Size(job.ContentPath).Should().Be((expectedWidth, expectedHeight));
        bool untouched = mode is "max" or null && (sourceWidth, sourceHeight) == (expectedWidth, expectedHeight);
        job.NodeLog.Any(line => line.Contains("already fits", StringComparison.Ordinal))
            .Should().Be(untouched, "the log says when a picture was left at its size: {0}", string.Join("; ", job.NodeLog));
    }

    [Fact]
    public async Task Picture_that_already_fits_still_gets_the_dpi_and_the_output_format()
    {
        using var dir = new TempDirectory();
        using RunContext ctx = TestRunContext.Live(dir.StagingRoot);
        string filePath = Path.Combine(dir.Path, "small.jpg");
        TestFileFactory.CreateTestImage(filePath, width: 800, height: 600);
        var node = new ImageResizeNode(NullLogger<ImageResizeNode>.Instance);
        node.Configure(MakeConfig(new { width = 2048, height = 2048, mode = "max", dpi = 300 }));

        // Renamed earlier in the pipeline, so the name asks for PNG while the bytes are still JPEG.
        var job = new FileJob { OriginalPath = filePath, CurrentPath = Path.ChangeExtension(filePath, ".png"), ContentPath = filePath };

        await node.TransformAsync(job, ctx);

        PictureReader.Size(job.ContentPath).Should().Be((800, 600));
        PictureReader.Format(job.ContentPath).Should().Be("PNG");
        PictureReader.DotsPerInch(job.ContentPath).Should().Be((300, 300));
    }

    [Theory]
    [InlineData("source.png", "out.png", PngPerMetre)]
    [InlineData("source.png", "out.jpg", PngPerMetre)]
    [InlineData("source.jpg", "out.jpg", JpegPerCentimetre)]
    [InlineData("source.jpg", "out.png", JpegPerInch)]
    public async Task Dpi_is_dots_per_inch_whatever_unit_the_source_uses(string source, string output, byte sourceUnit)
    {
        using var dir = new TempDirectory();
        using RunContext ctx = TestRunContext.Live(dir.StagingRoot);
        string filePath = Path.Combine(dir.Path, source);
        if (source.EndsWith(".png", StringComparison.Ordinal))
        {
            TestFileFactory.CreateTestPng(filePath, 400, 300);
        }
        else
        {
            TestFileFactory.CreateTestImage(filePath, 400, 300);
        }

        TestFileFactory.SetResolution(filePath, sourceUnit, density: 100);

        var node = new ImageResizeNode(NullLogger<ImageResizeNode>.Instance);
        node.Configure(MakeConfig(new { width = 200, dpi = 300 }));
        var job = new FileJob { OriginalPath = filePath, CurrentPath = Path.Combine(dir.Path, output), ContentPath = filePath };

        await node.TransformAsync(job, ctx);

        PictureReader.DotsPerInch(job.ContentPath).Should().Be((300, 300));
    }

    [Fact]
    public async Task Dry_run_of_max_says_the_box_is_a_limit()
    {
        var node = new ImageResizeNode(NullLogger<ImageResizeNode>.Instance);
        node.Configure(MakeConfig(new { width = 1920 }));
        using var dir = new TempDirectory();
        string filePath = Path.Combine(dir.Path, "photo.jpg");
        TestFileFactory.CreateTestImage(filePath);
        var job = new FileJob { OriginalPath = filePath, CurrentPath = filePath, ContentPath = filePath };

        await node.TransformAsync(job, TestRunContext.Dry());

        job.NodeLog.Should().ContainSingle().Which.Should().Be("ImageResize: would shrink to fit width 1920; a picture that already fits keeps its size");
    }

    [Theory]
    [InlineData("""{ "width": 640, "mode": "min" }""", "would shrink as far as it still covers width 640, and never enlarge")]
    [InlineData("""{ "width": 640, "height": 480, "mode": "crop" }""", "would resize to 640x480 (Crop), unless it has that size already")]
    [InlineData("""{ "height": 480, "mode": "pad" }""", "would resize to height 480 (Pad), unless it has that size already")]
    [InlineData("""{ "width": 640, "height": 480, "maintainAspect": false }""", "would resize to 640x480 (Stretch), unless it has that size already")]
    public async Task Dry_run_says_what_the_mode_would_do(string config, string expected)
    {
        var node = new ImageResizeNode(NullLogger<ImageResizeNode>.Instance);
        node.Configure(JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(config)!);
        using var dir = new TempDirectory();
        string filePath = Path.Combine(dir.Path, "photo.jpg");
        TestFileFactory.CreateTestImage(filePath);
        var job = new FileJob { OriginalPath = filePath, CurrentPath = filePath, ContentPath = filePath };

        await node.TransformAsync(job, TestRunContext.Dry());

        job.NodeLog.Should().Equal($"ImageResize: {expected}");
    }

    [Fact]
    public async Task Resize_stretch_ignores_aspect()
    {
        using var dir = new TempDirectory();
        using RunContext ctx = TestRunContext.Live(dir.StagingRoot);
        string filePath = Path.Combine(dir.Path, "stretch.jpg");
        TestFileFactory.CreateTestImage(filePath, width: 800, height: 600);
        byte[] sourceBytes = await File.ReadAllBytesAsync(filePath);

        var node = new ImageResizeNode(NullLogger<ImageResizeNode>.Instance);
        node.Configure(MakeConfig(new { width = 200, height = 200, mode = "stretch" }));

        var job = new FileJob
        {
            OriginalPath = filePath,
            CurrentPath = filePath,
            ContentPath = filePath
        };

        await node.TransformAsync(job, ctx);

        PictureReader.Size(job.ContentPath).Should().Be((200, 200));
        (await File.ReadAllBytesAsync(filePath)).Should().Equal(sourceBytes, "the source is never rewritten");
    }

    [Fact]
    public async Task DryRun_does_not_modify_image()
    {
        using var dir = new TempDirectory();
        string filePath = Path.Combine(dir.Path, "notouch.jpg");
        TestFileFactory.CreateTestImage(filePath, width: 800, height: 600);
        long originalSize = new FileInfo(filePath).Length;

        var node = new ImageResizeNode(NullLogger<ImageResizeNode>.Instance);
        node.Configure(MakeConfig(new { width = 100 }));

        var job = new FileJob
        {
            OriginalPath = filePath,
            CurrentPath = filePath,
            ContentPath = filePath
        };

        await node.TransformAsync(job, TestRunContext.Dry());

        PictureReader.Size(filePath).Should().Be((800, 600));
    }

    [Fact]
    public void Missing_dimensions_throws()
    {
        var node = new ImageResizeNode(NullLogger<ImageResizeNode>.Instance);
        Action act = () => node.Configure(MakeConfig(new { mode = "max" }));
        act.Should().Throw<NodeConfigurationException>();
    }

    [Fact]
    public async Task CancellationToken_cancelled_throws_OperationCanceledException()
    {
        using var dir = new TempDirectory();
        using RunContext ctx = TestRunContext.Live(dir.StagingRoot);
        string filePath = Path.Combine(dir.Path, "cancel.png");
        TestFileFactory.CreateTestPng(filePath, width: 100, height: 100);

        var node = new ImageResizeNode(NullLogger<ImageResizeNode>.Instance);
        node.Configure(MakeConfig(new { width = 50 }));

        var job = new FileJob
        {
            OriginalPath = filePath,
            CurrentPath = filePath,
            ContentPath = filePath
        };

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Func<Task> act = () => node.TransformAsync(job, ctx, ct: cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public void Configure_width_exceeds_max_throws()
    {
        var node = new ImageResizeNode(NullLogger<ImageResizeNode>.Instance);
        Action act = () => node.Configure(MakeConfig(new { width = 50000 }));
        act.Should().Throw<NodeConfigurationException>();
    }

    [Fact]
    public async Task MaintainAspect_false_forces_stretch()
    {
        using var dir = new TempDirectory();
        using RunContext ctx = TestRunContext.Live(dir.StagingRoot);
        string filePath = Path.Combine(dir.Path, "stretch_test.png");
        TestFileFactory.CreateTestImage(filePath, 200, 100);
        byte[] sourceBytes = await File.ReadAllBytesAsync(filePath);

        var node = new ImageResizeNode(NullLogger<ImageResizeNode>.Instance);
        node.Configure(MakeConfig(new { width = 50, height = 50, mode = "max", maintainAspect = false }));

        var job = new FileJob { OriginalPath = filePath, CurrentPath = filePath, ContentPath = filePath };
        await node.TransformAsync(job, ctx);

        PictureReader.Size(job.ContentPath).Should().Be((50, 50));
        (await File.ReadAllBytesAsync(filePath)).Should().Equal(sourceBytes, "the source is never rewritten");
    }

    [Theory]
    [InlineData("ccitt-g3.tiff")]
    [InlineData("ccitt-g4.tiff")]
    public async Task Resize_of_ccitt_tiff_writes_lzw(string fixture)
    {
        using var dir = new TempDirectory();
        using RunContext ctx = TestRunContext.Live(dir.StagingRoot);
        string filePath = Path.Combine(dir.Path, fixture);
        File.Copy(TestFileFactory.ImageFixturePath(fixture), filePath);
        byte[] sourceBytes = await File.ReadAllBytesAsync(filePath);

        var node = new ImageResizeNode(NullLogger<ImageResizeNode>.Instance);
        node.Configure(MakeConfig(new { width = 32, mode = "max" }));

        var job = new FileJob
        {
            OriginalPath = filePath,
            CurrentPath = filePath,
            ContentPath = filePath
        };

        await node.TransformAsync(job, ctx);

        job.Status.Should().NotBe(FileJobStatus.Failed);
        TiffTagReader.ReadCompression(job.ContentPath).Should().Be(5, "TIFF output is written as LZW");
        (await File.ReadAllBytesAsync(filePath)).Should().Equal(sourceBytes, "the source is never rewritten");
    }

    [Fact(Timeout = 10000)]
    public async Task BigTiff_header_without_a_picture_is_refused()
    {
        using var dir = new TempDirectory();
        using RunContext ctx = TestRunContext.Live(dir.StagingRoot);
        string filePath = Path.Combine(dir.Path, "header.tiff");
        TestFileFactory.CreateBigTiffHeader(filePath);
        byte[] originalBytes = File.ReadAllBytes(filePath);

        var node = new ImageResizeNode(NullLogger<ImageResizeNode>.Instance);
        node.Configure(MakeConfig(new { width = 50 }));

        var job = new FileJob
        {
            OriginalPath = filePath,
            CurrentPath = filePath,
            ContentPath = filePath
        };

        IEnumerable<FileJob> result = await node.TransformAsync(job, ctx);

        result.Should().ContainSingle().Which.Should().BeSameAs(job);
        job.Status.Should().Be(FileJobStatus.Failed);
        job.ErrorMessage.Should().MatchRegex("^ImageResize: .+");
        Directory.GetFiles(dir.Path).Should().Equal(filePath);
        File.ReadAllBytes(filePath).Should().Equal(originalBytes);
    }

    [Theory(Timeout = 10000)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    [InlineData(4, true)]
    [InlineData(4, false)]
    public async Task Tiled_fax_tiff_without_a_picture_is_refused(ushort compression, bool withBitsPerSample)
    {
        using var dir = new TempDirectory();
        using RunContext ctx = TestRunContext.Live(dir.StagingRoot);
        string filePath = Path.Combine(dir.Path, "tiled.tiff");
        TestFileFactory.CreateFaxTiff(filePath, compression, withBitsPerSample: withBitsPerSample);
        byte[] originalBytes = await File.ReadAllBytesAsync(filePath);

        var node = new ImageResizeNode(NullLogger<ImageResizeNode>.Instance);
        node.Configure(MakeConfig(new { width = 50 }));

        var job = new FileJob
        {
            OriginalPath = filePath,
            CurrentPath = filePath,
            ContentPath = filePath
        };

        IEnumerable<FileJob> result = await node.TransformAsync(job, ctx);

        result.Should().ContainSingle().Which.Should().BeSameAs(job);
        job.Status.Should().Be(FileJobStatus.Failed);
        job.ErrorMessage.Should().MatchRegex("^ImageResize: .+");
        Directory.GetFiles(dir.Path).Should().Equal(filePath);
        (await File.ReadAllBytesAsync(filePath)).Should().Equal(originalBytes);
    }
}
