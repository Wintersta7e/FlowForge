using System.Security.Cryptography;
using FlowForge.Core.Execution;
using FlowForge.Core.Imaging;
using FlowForge.Core.Models;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Nodes;

/// <summary>A picture that already is what the step would make of it arrives byte for byte; every other one is written.</summary>
public class UnchangedPictureTests
{
    private readonly ITestOutputHelper _output;

    public UnchangedPictureTests(ITestOutputHelper output) => _output = output;

    public static TheoryData<string, string, string, string, string> NoChange()
    {
        var data = new TheoryData<string, string, string, string, string>();
        foreach (string mode in new[] { "copy", "move" })
        {
            data.Add(mode, "photo-tagged.jpg", "photo.jpg", "jpg", "photo.jpg");
            data.Add(mode, "photo-tagged.jpg", "photo.jpeg", "jpg", "photo.jpg");
            data.Add(mode, "gain-map.jpg", "photo.jfif", "jpeg", "photo.jpg");
            data.Add(mode, "photo-tagged.jpg", "misnamed.png", "jpg", "misnamed.jpg");
            data.Add(mode, "preview.jpg", "photo.jpg", "jpg", "photo.jpg");
            data.Add(mode, "palette.png", "drawing.png", "png", "drawing.png");
            data.Add(mode, "lossless.webp", "photo.webp", "webp", "photo.webp");
            data.Add(mode, "ccitt-g4.tiff", "page.tif", "tiff", "page.tiff");
            foreach ((string fixture, string name) in new[]
                     {
                         ("photo-tagged.jpg", "photo.jpeg"), ("half-transparent.png", "drawing.png"), ("lossless.webp", "photo.webp"),
                         ("photo-tagged.tiff", "scan.tif"), ("photo.gif", "old.gif"),
                     })
            {
                data.Add(mode, fixture, name, "max", name);
            }

            foreach (string way in new[] { "exact min", "exact crop", "exact pad", "exact stretch", "same dpi" })
            {
                data.Add(mode, "photo-tagged.jpg", "photo.jpg", way, "photo.jpg");
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(NoChange))]
    public async Task Picture_that_needs_no_change_keeps_every_byte(string mode, string fixture, string name, string step, string expectedName)
    {
        using var dir = new TempDirectory();
        string source = Place(dir, fixture, name);
        string before = Hash(source);
        DateTime written = File.GetLastWriteTimeUtc(source);

        ExecutionResult result = await Runner(dir).RunAsync(Graph(dir, Step(step), dir.OutputPath, mode));

        FileJob job = result.Jobs.Should().ContainSingle().Subject;
        _output.WriteLine($"[unchanged] {job.Status} {string.Join(" | ", job.NodeLog)}");
        job.Status.Should().Be(FileJobStatus.Succeeded, job.ErrorMessage);
        Directory.GetFiles(dir.OutputPath).Select(Path.GetFileName).Should().Equal(expectedName);
        string delivered = Path.Combine(dir.OutputPath, expectedName);
        Hash(delivered).Should().Be(before);
        File.GetLastWriteTimeUtc(delivered).Should().Be(written, "it is the same file, not a new one");
        job.NodeLog[0].Should().Contain("unchanged");
        Directory.Exists(dir.StagingRoot).Should().BeFalse("a picture that stays as it is needs no working copy");
        File.Exists(source).Should().Be(string.Equals(mode, "copy", StringComparison.Ordinal));
    }

    // Each of these differs from the wanted result in one thing only.
    [Theory]
    [InlineData("half-transparent.png", "misnamed.jpg", "max", "JPEG")]
    [InlineData("photo-tagged.jpg", "photo.jpg", "other dpi", "JPEG")]
    [InlineData("palette.png", "drawing.png", "96 dpi", "PNG")]
    [InlineData("photo-tagged.jpg", "photo.jpg", "one less", "JPEG")]
    [InlineData("photo-tagged.jpg", "photo.jpg", "compress", "JPEG")]
    [InlineData("photo-tagged.jpg", "photo.jpg", "png", "PNG")]
    public async Task Picture_that_differs_in_one_thing_is_written(string fixture, string name, string step, string format)
    {
        using var dir = new TempDirectory();
        string source = Place(dir, fixture, name);
        string before = Hash(source);

        ExecutionResult result = await Runner(dir).RunAsync(Graph(dir, Step(step), dir.OutputPath, "move"));

        FileJob job = result.Jobs.Should().ContainSingle().Subject;
        _output.WriteLine($"[written] {job.Status} {string.Join(" | ", job.NodeLog)}");
        job.Status.Should().Be(FileJobStatus.Succeeded, job.ErrorMessage);
        string delivered = Directory.GetFiles(dir.OutputPath).Should().ContainSingle().Subject;
        Hash(delivered).Should().NotBe(before);
        ImageFormats.Sniff(await File.ReadAllBytesAsync(delivered)).ToString().Should().BeEquivalentTo(format);
        job.NodeLog.Should().NotContain(line => line.Contains("unchanged", StringComparison.Ordinal));
        File.Exists(source).Should().BeFalse("it was moved");
    }

    // A dry run cannot know which of the pictures stay as they are, so what it says has to hold for both.
    [Theory]
    [InlineData("max", "copy", false)]
    [InlineData("max", "copy", true)]
    [InlineData("max", "move", false)]
    [InlineData("max", "move", true)]
    [InlineData("jpg", "copy", false)]
    [InlineData("jpg", "copy", true)]
    [InlineData("jpg", "move", false)]
    [InlineData("jpg", "move", true)]
    public async Task Dry_run_is_right_about_pictures_that_go_back_to_their_folder(string step, string mode, bool overwrite)
    {
        using var dir = new TempDirectory();
        string kept = Place(dir, "photo-tagged.jpg", "kept.jpg");
        Place(dir, "photo-tagged.jpg", "ending.jpeg");
        TestFileFactory.CreatePhoto(Path.Combine(Input(dir), "large.jpg"), 400, 300, seed: 1);
        TestFileFactory.CreateTestPng(Path.Combine(Input(dir), "drawing.png"), 500, 400);
        string before = Hash(kept);
        PipelineGraph graph = Graph(dir, Step(step), Input(dir), mode, overwrite);

        OriginalsForecast forecast = await OriginalsForecast.CompareAsync(graph, dir.StagingRoot, trapped: Input(dir));

        Report(forecast);
        forecast.Dry.Failed.Should().Be(0, "every file is closed to it, and it opens none");
        forecast.Contradictions().Should().BeEmpty();
        forecast.Live.Jobs.Single(job => string.Equals(job.OriginalPath, kept, StringComparison.Ordinal)).AlreadyThere.Should().BeTrue("the picture is its own result");
        Hash(kept).Should().Be(before);
    }

    [Theory]
    [InlineData("max", "copy")]
    [InlineData("max", "move")]
    [InlineData("jpg", "copy")]
    [InlineData("jpg", "move")]
    public async Task Second_run_finds_the_unchanged_picture_there_and_keeps_the_original(string step, string secondMode)
    {
        using var dir = new TempDirectory();
        string kept = Place(dir, "photo-tagged.jpg", "kept.jpg");
        TestFileFactory.CreatePhoto(Path.Combine(Input(dir), "large.jpg"), 400, 300, seed: 1);
        (await Runner(dir).RunAsync(Graph(dir, Step(step), dir.OutputPath, "copy"))).Succeeded.Should().Be(2);

        OriginalsForecast second = await OriginalsForecast.CompareAsync(Graph(dir, Step(step), dir.OutputPath, secondMode), dir.StagingRoot, trapped: dir.Path);

        Report(second);
        second.Dry.Failed.Should().Be(0, "every file is closed to it, and it opens none");
        second.Contradictions().Should().BeEmpty();
        second.Live.AlreadyThere.Should().Be(2);
        File.Exists(kept).Should().BeTrue();
        Directory.GetFiles(dir.OutputPath).Should().HaveCount(2);
    }

    [Fact]
    public async Task Convert_tells_a_dry_run_what_happens_to_a_picture_that_has_the_format()
    {
        using var dir = new TempDirectory();
        Place(dir, "photo-tagged.jpg", "photo.jpeg");

        ExecutionResult dry = await Runner(dir).RunAsync(Graph(dir, Step("jpg"), dir.OutputPath, "copy"), dryRun: true);

        dry.Jobs.Should().ContainSingle().Which.NodeLog[0].Should().Be("ImageConvert: would convert to jpg; a picture that is JPG already keeps its content");
    }

    private void Report(OriginalsForecast forecast)
    {
        foreach (FileJob dry in forecast.Dry.Jobs.OrderBy(job => job.OriginalPath, StringComparer.Ordinal))
        {
            FileJob live = forecast.Live.Jobs.Single(job => string.Equals(job.OriginalPath, dry.OriginalPath, StringComparison.Ordinal));
            _output.WriteLine($"[dry] {Path.GetFileName(dry.OriginalPath)}: {dry.Status} {dry.PreviewClaim} {dry.PreviewMarker}: {string.Join(" | ", dry.NodeLog.Select(NamesOnly))}");
            _output.WriteLine($"[live] {live.Status}{(live.AlreadyThere ? " already there" : string.Empty)}: {string.Join(" | ", live.NodeLog.Select(NamesOnly))}");
        }

        string NamesOnly(string line) => line.Replace(Path.GetDirectoryName(forecast.Dry.Jobs[0].OriginalPath)! + Path.DirectorySeparatorChar, "in:", StringComparison.Ordinal);
    }

    // photo-tagged.jpg is 160x120 with 300 dots per inch.
    private static (string TypeKey, object Config) Step(string step) => step switch
    {
        "max" => ("ImageResize", new { width = 200, height = 200 }),
        "exact min" => ("ImageResize", new { width = 160, height = 120, mode = "min" }),
        "exact crop" => ("ImageResize", new { width = 160, height = 120, mode = "crop" }),
        "exact pad" => ("ImageResize", new { width = 160, height = 120, mode = "pad" }),
        "exact stretch" => ("ImageResize", new { width = 160, height = 120, maintainAspect = false }),
        "same dpi" => ("ImageResize", new { width = 200, dpi = 300 }),
        "other dpi" => ("ImageResize", new { width = 200, dpi = 299 }),
        "96 dpi" => ("ImageResize", new { width = 2000, dpi = 96 }),
        "one less" => ("ImageResize", new { width = 159 }),
        "compress" => ("ImageCompress", new { quality = 95 }),
        _ => ("ImageConvert", new { format = step }),
    };

    private static PipelineGraph Graph(TempDirectory dir, (string TypeKey, object Config) step, string output, string mode, bool overwrite = false) => PipelineBuilder.New()
        .AddSource("FolderInput", new { path = Input(dir) })
        .AddTransform(step.TypeKey, step.Config)
        .AddOutput("FolderOutput", new { path = output, mode, overwrite })
        .Build();

    private static string Input(TempDirectory dir) => Path.Combine(dir.Path, "in");

    // Dated well in the past, so that a file written now cannot pass for it.
    private static string Place(TempDirectory dir, string fixture, string name)
    {
        string path = Path.Combine(Directory.CreateDirectory(Input(dir)).FullName, name);
        File.Copy(TestFileFactory.ImageFixturePath(fixture), path);
        File.SetLastWriteTimeUtc(path, new DateTime(2020, 5, 4, 3, 2, 0, DateTimeKind.Utc));
        return path;
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static PipelineRunner Runner(TempDirectory dir) =>
        new(NodeRegistry.CreateDefault(NullLoggerFactory.Instance), NullLogger<PipelineRunner>.Instance, stagingRoot: dir.StagingRoot);
}
