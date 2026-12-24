using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Nodes;

/// <summary>What the image steps make of a file by its name: which they refuse, and what the results are called.</summary>
public class ImageFileNameTests
{
    private const string BmpRefusal = "BMP pictures cannot be opened; save them as PNG first.";

    private readonly ITestOutputHelper _output;

    public ImageFileNameTests(ITestOutputHelper output) => _output = output;

    [Theory]
    [InlineData("ImageConvert", "scan.bmp")]
    [InlineData("ImageConvert", "scan.DIB")]
    [InlineData("ImageCompress", "scan.BMP")]
    [InlineData("ImageCompress", "scan.dib")]
    [InlineData("ImageResize", "scan.bmp")]
    [InlineData("ImageResize", "scan.dib")]
    public async Task A_BMP_picture_fails_in_the_dry_run_and_the_run_and_the_others_go_on(string typeKey, string name)
    {
        using var dir = new TempDirectory();
        string input = Path.Combine(dir.Path, "in");
        TestFileFactory.CreateTestBmp(Path.Combine(input, name));
        TestFileFactory.CreateTestImage(Path.Combine(input, "photo.jpg"));
        PipelineGraph graph = Pipeline(input, dir.OutputPath, typeKey, new { width = 50, quality = 80, format = "png" }, mode: "move");

        foreach (bool dryRun in new[] { true, false })
        {
            ExecutionResult result = await RunAsync(dir, graph, dryRun);

            FileJob failed = result.Jobs.Single(job => job.Status == FileJobStatus.Failed);
            _output.WriteLine($"[bmp] {typeKey} dry={dryRun}: {failed.ErrorMessage}");
            Path.GetFileName(failed.OriginalPath).Should().Be(name);
            failed.ErrorMessage.Should().Be($"{typeKey}: {BmpRefusal}");
            result.Succeeded.Should().Be(1);
        }

        Directory.GetFiles(input).Select(Path.GetFileName).Should().Equal([name], "a refused original stays, though the run moves the others");
        Directory.GetFiles(dir.OutputPath).Should().ContainSingle();
    }

    [Theory]
    [InlineData("ImageResize", "photo.tga", "ImageResize: .tga files cannot be written. Files named jpg, jpeg, jfif, png, webp, tif, tiff or gif can.")]
    [InlineData("ImageResize", "photo", "ImageResize: files without an extension cannot be written. Files named jpg, jpeg, jfif, png, webp, tif, tiff or gif can.")]
    [InlineData("ImageCompress", "photo.gif", "ImageCompress: .gif files cannot be written. Files named jpg, jpeg, jfif, png or webp can; for others, pick an Output Format.")]
    public async Task A_name_the_step_cannot_write_is_refused_with_the_ones_it_can(string typeKey, string name, string expected)
    {
        using var dir = new TempDirectory();
        string input = Path.Combine(dir.Path, "in");
        TestFileFactory.CreateTestImage(Path.Combine(input, name));

        foreach (bool dryRun in new[] { true, false })
        {
            ExecutionResult result = await RunAsync(dir, Pipeline(input, dir.OutputPath, typeKey, new { width = 50, quality = 80 }), dryRun);

            result.Jobs.Should().ContainSingle().Which.ErrorMessage.Should().Be(expected);
        }
    }

    [Theory]
    [InlineData("ImageResize", "", "photo.jfif")]
    [InlineData("ImageCompress", "", "photo.jfif")]
    [InlineData("ImageCompress", "jpg", "photo.jpg")]
    [InlineData("ImageCompress", "webp", "photo.webp")]
    [InlineData("ImageConvert", "jpeg", "photo.jpg")]
    [InlineData("ImageConvert", "png", "photo.png")]
    public async Task A_jfif_file_is_a_JPEG_and_keeps_its_name_unless_a_format_is_chosen(string typeKey, string format, string expected)
    {
        using var dir = new TempDirectory();
        string input = Path.Combine(dir.Path, "in");
        TestFileFactory.CreateTestImage(Path.Combine(input, "photo.jfif"));
        PipelineGraph graph = Pipeline(input, dir.OutputPath, typeKey, new { width = 50, quality = 80, format });

        ExecutionResult preview = await RunAsync(dir, graph, dryRun: true);
        ExecutionResult result = await RunAsync(dir, graph, dryRun: false);

        result.Succeeded.Should().Be(1, result.Jobs[0].ErrorMessage);
        string written = Directory.GetFiles(dir.OutputPath).Single();
        Path.GetFileName(written).Should().Be(expected);
        Path.GetFileName(preview.Jobs.Single().CurrentPath).Should().Be(expected, "the dry run shows the same name");
        PictureReader.Format(written).Should().Be(Path.GetExtension(expected) switch { ".png" => "PNG", ".webp" => "WebP", _ => "JPEG" });
    }

    [Fact]
    public async Task A_jfif_and_a_jpg_of_one_name_both_arrive()
    {
        using var dir = new TempDirectory();
        string input = Path.Combine(dir.Path, "in");
        TestFileFactory.CreateTestImage(Path.Combine(input, "photo.jfif"), 30, 30);
        TestFileFactory.CreateTestImage(Path.Combine(input, "photo.jpg"), 60, 60);

        await RunAsync(dir, Pipeline(input, dir.OutputPath, "ImageConvert", new { format = "jpg" }), dryRun: false);

        Directory.GetFiles(dir.OutputPath).Select(Path.GetFileName).Should().BeEquivalentTo("photo.jpg", "photo_1.jpg");
        Directory.GetFiles(dir.OutputPath).Select(PictureReader.Size).Should().BeEquivalentTo([(30, 30), (60, 60)]);
    }

    private static PipelineGraph Pipeline(string input, string output, string typeKey, object settings, string mode = "copy") => PipelineBuilder.New()
        .AddSource("FolderInput", new { path = input })
        .AddTransform(typeKey, settings)
        .AddOutput("FolderOutput", new { path = output, mode })
        .Build();

    private static Task<ExecutionResult> RunAsync(TempDirectory dir, PipelineGraph graph, bool dryRun) =>
        new PipelineRunner(NodeRegistry.CreateDefault(NullLoggerFactory.Instance), NullLogger<PipelineRunner>.Instance, stagingRoot: dir.StagingRoot)
            .RunAsync(graph, dryRun);
}
