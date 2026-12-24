using FlowForge.Core.Execution;
using FlowForge.Core.Imaging;
using FlowForge.Core.Imaging.Clean;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Transforms;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;
using static FlowForge.Tests.Helpers.PictureBlocks;

namespace FlowForge.Tests.Nodes;

/// <summary>The step as a run uses it: a clean copy goes on, and a file in any doubt fails and stays where it is.</summary>
public class MetadataRemoveNodeTests
{
    private const string Unsafe = "This picture is damaged or unusual, so it cannot be cleaned safely. Nothing was saved.";
    private const string OtherKind = "Location and camera data cannot be removed from this kind of file.";
    private const string Damaged = "the picture is damaged or incomplete.";
    private const string Moving = "the picture has 3 pages or frames; only single pictures can be changed.";

    private readonly ITestOutputHelper _output;

    public MetadataRemoveNodeTests(ITestOutputHelper output) => _output = output;

    [Theory]
    [InlineData("photo-tagged.jpg")]
    [InlineData("oriented.png")]
    [InlineData("oriented.webp")]
    public async Task A_clean_copy_is_delivered_with_the_date_of_the_original(string fixture)
    {
        using var dir = new TempDirectory();
        string input = Input(dir, (fixture, DamagedPictures.Fixture(fixture)));
        string original = Path.Combine(input, fixture);
        var date = new DateTime(2020, 5, 17, 8, 30, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(original, date);

        ExecutionResult result = await Runner(dir).RunAsync(Graph(input, dir.OutputPath, "copy"));

        result.Succeeded.Should().Be(1);
        string copy = Path.Combine(dir.OutputPath, fixture);
        (await File.ReadAllBytesAsync(copy)).Should().Equal(Cleaned(DamagedPictures.Fixture(fixture)));
        File.GetLastWriteTimeUtc(copy).Should().Be(date);
        (await File.ReadAllBytesAsync(original)).Should().Equal(DamagedPictures.Fixture(fixture));
        result.Jobs.Single().NodeLog.Should().Contain("MetadataRemove: removed location, camera data, comments and previews, if there were any");
    }

    [Fact]
    public async Task A_move_keeps_every_file_the_step_refuses()
    {
        byte[] jpeg = DamagedPictures.Fixture("photo-422.jpg");
        byte[] png = DamagedPictures.Fixture("palette.png");
        byte[] heic = [0, 0, 0, 24, .. Text("ftypheic"), 0, 0, 0, 0, .. Text("mif1heic"), .. new byte[64]];
        (string Name, byte[] Bytes, string Sentence, bool ByName)[] refused =
        [
            ("cut.jpg", DamagedPictures.Cut("photo-tagged.jpg"), Damaged, false),
            ("no-end.jpg", jpeg[..^2], Damaged, false),
            ("no-end.png", DamagedPictures.PngWithoutEnd("palette.png"), Damaged, false),
            ("cut.webp", DamagedPictures.Cut("lossless.webp"), Damaged, false),
            ("unknown-marker.jpg", [.. jpeg[..2], .. Segment(0xF0, 1), .. jpeg[2..]], Damaged, false),
            ("two-adobes.jpg", [.. jpeg[..2], .. Adobe(0), .. Adobe(1), .. jpeg[2..]], Unsafe, false),
            ("two-turns.png", [.. png[..33], .. Chunk("eXIf", Exif(3)), .. Chunk("eXIf", Exif(6)), .. png[33..]], Unsafe, false),
            ("moving.png", DamagedPictures.Fixture("animated.png"), Moving, false),
            ("apart.png", AnimatedPng(png, frames: 1, stillIsFrame: false), "the picture has 2 pages or frames; only single pictures can be changed.", false),
            ("moving.webp", DamagedPictures.Fixture("animated.webp"), Moving, false),
            ("phone.jpg", heic, OtherKind, false),
            ("scan.jpg", DamagedPictures.Fixture("photo-tagged.tiff"), NotFrom("TIFF"), false),
            ("empty.jpg", [], OtherKind, false),
            ("photo.heic", heic, "Location and camera data cannot be removed from a .heic file. Convert it to JPG, PNG or WebP with another program first.", true),
            ("photo.tiff", DamagedPictures.Fixture("photo-tagged.tiff"), NotFrom(".tiff"), true),
            ("photo.gif", DamagedPictures.Fixture("photo.gif"), NotFrom(".gif"), true),
            ("notes.txt", Text("notes"), OtherKind, true),
        ];
        using var dir = new TempDirectory();
        string input = Input(dir, [.. refused.Select(file => (file.Name, file.Bytes)), ("healthy.png", png)]);
        PipelineGraph graph = Graph(input, dir.OutputPath, "move");

        ExecutionResult dry;
        using (ContentOpenTrap.Arm(Directory.GetFiles(input)))
        {
            dry = await Runner(dir).RunAsync(graph, dryRun: true);
        }

        Errors(dry).Should().BeEquivalentTo(refused.Where(file => file.ByName).ToDictionary(file => file.Name, file => $"MetadataRemove: {file.Sentence}", StringComparer.Ordinal));

        ExecutionResult result = await Runner(dir).RunAsync(graph);

        foreach ((string name, string error) in Errors(result))
        {
            _output.WriteLine($"[refused] {name}: {error}");
        }

        Errors(result).Should().BeEquivalentTo(refused.ToDictionary(file => file.Name, file => $"MetadataRemove: {file.Sentence}", StringComparer.Ordinal));
        foreach ((string name, byte[] bytes, _, _) in refused)
        {
            (await File.ReadAllBytesAsync(Path.Combine(input, name))).Should().Equal(bytes);
        }

        Directory.GetFiles(input).Should().HaveCount(refused.Length, "only the healthy picture was moved");
        Directory.GetFiles(dir.OutputPath).Select(Path.GetFileName).Should().Equal("healthy.png");
    }

    // A cleaner that leaves something, or spoils the picture: the step notices, and no copy stays behind.
    [Theory]
    [InlineData("comment")]
    [InlineData("whole EXIF")]
    [InlineData("second picture")]
    [InlineData("another picture")]
    [InlineData("lost turn")]
    [InlineData("nothing")]
    public async Task A_broken_cleaner_is_caught(string mistake)
    {
        using var dir = new TempDirectory();
        byte[] photo = DamagedPictures.Fixture("photo-tagged.jpg");
        string original = Path.Combine(Input(dir, ("photo.jpg", photo)), "photo.jpg");
        var log = new LogLines<MetadataRemoveNode>();
        var node = new MetadataRemoveNode(log, (file, format) =>
        {
            byte[] clean = Cleaned(file.ToArray());
            return
            [
                mistake switch
                {
                    "comment" => [.. clean[..2], .. Segment(0xFE, Text("left")), .. clean[2..]],
                    "whole EXIF" => [.. clean[..2], .. Segment(0xE1, [.. Text("Exif\0\0"), .. Exif(6, "left")]), .. clean[2..]],
                    "second picture" => [.. clean, .. clean],
                    "another picture" => Cleaned(DamagedPictures.Fixture("photo-422.jpg")),
                    "lost turn" => Cleaned(photo.AsSpan().IndexOf("Exif\0\0"u8) is int at ? [.. photo[..at], (byte)'X', .. photo[(at + 1)..]] : []),
                    _ => [],
                },
            ];
        });
        string staging = Path.Combine(dir.Path, "staging");
        var job = new FileJob { OriginalPath = original, CurrentPath = original, ContentPath = original };

        using RunContext context = TestRunContext.Live(staging);
        FileJob after = (await node.TransformAsync(job, context)).Single();

        after.Status.Should().Be(FileJobStatus.Failed);
        after.ErrorMessage.Should().Be($"MetadataRemove: {Unsafe}");
        after.ContentPath.Should().Be(original);
        Directory.GetFiles(staging, "*.jpg", SearchOption.AllDirectories).Should().BeEmpty();
        _output.WriteLine($"[broken] {mistake}: {string.Join(" | ", log.All.Select(line => line.Text))}");
    }

    // The original's bytes go on when a Convert has nothing to do, and they must be cleaned like any others.
    [Fact]
    public async Task A_picture_convert_left_alone_is_cleaned_too()
    {
        using var dir = new TempDirectory();
        byte[] photo = DamagedPictures.Fixture("photo-tagged.jpg");
        string input = Input(dir, ("photo.jpg", photo));
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = input })
            .AddTransform("ImageConvert", new { format = "jpg" })
            .AddTransform("MetadataRemove", new { })
            .AddOutput("FolderOutput", new { path = dir.OutputPath, mode = "copy" })
            .Build();

        (await Runner(dir).RunAsync(graph)).Succeeded.Should().Be(1);

        (await File.ReadAllBytesAsync(Path.Combine(dir.OutputPath, "photo.jpg"))).Should().Equal(Cleaned(photo));
    }

    [Theory]
    [InlineData("copy")]
    [InlineData("move")]
    public async Task In_place_the_dry_run_and_the_run_agree(string mode)
    {
        using var dir = new TempDirectory();
        string input = Input(
            dir,
            ("tagged.jpg", DamagedPictures.Fixture("photo-tagged.jpg")),
            ("clean.jpg", Cleaned(DamagedPictures.Fixture("photo-tagged.jpg"))),
            ("broken.jpg", DamagedPictures.Cut("photo-tagged.jpg")),
            ("photo.gif", DamagedPictures.Fixture("photo.gif")));

        OriginalsForecast forecast = await OriginalsForecast.CompareAsync(Graph(input, input, mode, overwrite: true), dir.StagingRoot, trapped: input);

        forecast.Contradictions().Should().BeEmpty();
        forecast.Gone.Should().BeEmpty();
        forecast.Changed.Select(Path.GetFileName).Should().Equal("tagged.jpg");
        (await File.ReadAllBytesAsync(Path.Combine(input, "tagged.jpg"))).Should().Equal(Cleaned(DamagedPictures.Fixture("photo-tagged.jpg")));
    }

    private static byte[] Adobe(byte transform) => Segment(0xEE, [.. Text("Adobe"), 0, 100, 0, 0, 0, 0, transform]);

    private static byte[] Cleaned(byte[] file) =>
        [.. PictureCleaner.Clean(file, ImageFormats.Sniff(file)!.Value).SelectMany(part => part.ToArray())];

    private static string NotFrom(string kind) => $"Location and camera data cannot be removed from a {kind} file. Convert it to JPG, PNG or WebP first.";

    private static Dictionary<string, string> Errors(ExecutionResult result) => result.Jobs.Where(job => job.Status == FileJobStatus.Failed)
        .ToDictionary(job => Path.GetFileName(job.OriginalPath), job => job.ErrorMessage!, StringComparer.Ordinal);

    private static string Input(TempDirectory dir, params (string Name, byte[] Bytes)[] files)
    {
        string input = Path.Combine(dir.Path, "in");
        Directory.CreateDirectory(input);
        foreach ((string name, byte[] bytes) in files)
        {
            File.WriteAllBytes(Path.Combine(input, name), bytes);
        }

        return input;
    }

    private static PipelineGraph Graph(string input, string output, string mode, bool overwrite = false) => PipelineBuilder.New()
        .AddSource("FolderInput", new { path = input })
        .AddTransform("MetadataRemove", new { })
        .AddOutput("FolderOutput", new { path = output, mode, overwrite })
        .Build();

    private static PipelineRunner Runner(TempDirectory dir) =>
        new(NodeRegistry.CreateDefault(NullLoggerFactory.Instance), NullLogger<PipelineRunner>.Instance, stagingRoot: dir.StagingRoot);
}
