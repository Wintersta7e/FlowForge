using System.Security.Cryptography;
using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Nodes;

/// <summary>What an image step does with a file it cannot read whole: it says why, and a move leaves the file where it is.</summary>
public class ImageStepRefusalTests
{
    private const string Damaged = "the picture is damaged or incomplete.";
    private const string NoPicture = "this is not a picture FlowForge can open (JPG, PNG, WebP, TIFF or GIF).";

    private readonly ITestOutputHelper _output;

    public ImageStepRefusalTests(ITestOutputHelper output) => _output = output;

    [Theory]
    [InlineData("ImageConvert", "jpg")]
    [InlineData("ImageConvert", "png")]
    [InlineData("ImageConvert", "webp")]
    [InlineData("ImageConvert", "tiff")]
    [InlineData("ImageCompress", "jpg")]
    [InlineData("ImageCompress", "png")]
    [InlineData("ImageCompress", "webp")]
    [InlineData("ImageResize", "max")]
    [InlineData("ImageResize", "fits")]
    [InlineData("ImageResize", "min")]
    [InlineData("ImageResize", "crop")]
    [InlineData("ImageResize", "pad")]
    [InlineData("ImageResize", "stretch")]
    public async Task A_move_keeps_every_file_the_step_refuses(string typeKey, string choice)
    {
        using var dir = new TempDirectory();
        string input = Path.Combine(dir.Path, "in");
        Directory.CreateDirectory(input);
        var expected = new Dictionary<string, string?>(StringComparer.Ordinal) { ["healthy.png"] = null };
        await File.WriteAllBytesAsync(Path.Combine(input, "healthy.png"), DamagedPictures.Fixture("palette.png"));
        foreach ((string name, byte[] bytes, string sentence) in Refused())
        {
            await File.WriteAllBytesAsync(Path.Combine(input, name), bytes);
            expected[name] = $"{typeKey}: {sentence}";
        }

        Dictionary<string, string> before = Hashes(input);
        PipelineGraph graph = Graph(input, dir.OutputPath, typeKey, choice);

        ExecutionResult dry;
        using (ContentOpenTrap.Arm(Directory.GetFiles(input)))
        {
            dry = await Runner(dir).RunAsync(graph, dryRun: true);
        }

        dry.Failed.Should().Be(0, "a dry run opens no file, so it cannot know");

        ExecutionResult result = await Runner(dir).RunAsync(graph);

        foreach (FileJob job in result.Jobs)
        {
            _output.WriteLine($"[refused] {Path.GetFileName(job.OriginalPath)}: {job.Status} {job.ErrorMessage}");
        }

        result.Jobs.ToDictionary(job => Path.GetFileName(job.OriginalPath), job => job.ErrorMessage, StringComparer.Ordinal).Should().BeEquivalentTo(expected);
        result.Failed.Should().Be(expected.Count - 1);
        before.Remove("healthy.png");
        Hashes(input).Should().BeEquivalentTo(before);
        Directory.GetFiles(dir.OutputPath).Select(Path.GetFileName).Should().Equal(typeKey is "ImageResize" ? "healthy.png" : $"healthy.{choice}");

        // With the healthy picture unchanged, nothing was staged at all.
        if (Directory.Exists(dir.StagingRoot))
        {
            Directory.GetFileSystemEntries(dir.StagingRoot).Should().BeEmpty();
        }
    }

    private static List<(string Name, byte[] Bytes, string Sentence)> Refused() =>
    [
        ("cut.jpg", DamagedPictures.Cut("photo-tagged.jpg"), Damaged),
        ("last-bytes.jpg", DamagedPictures.Fixture("photo-tagged.jpg")[..^2], Damaged),
        ("last-bytes.webp", DamagedPictures.Fixture("lossless.webp")[..^2], Damaged),
        ("last-rows.jpg", DamagedPictures.JpegCutAndClosed("photo-tagged.jpg", lostBytes: 40), Damaged),
        ("last-tile.tiff", DamagedPictures.Overwritten("tiled.tiff", at: 2457 - 60, count: 40), Damaged),
        ("closed.jpg", DamagedPictures.JpegCutAndClosed("photo-tagged.jpg", lostBytes: 500), Damaged),
        ("no-end.png", DamagedPictures.PngWithoutEnd("palette.png"), Damaged),
        ("cut.webp", DamagedPictures.Cut("lossless.webp"), Damaged),
        ("cut.gif", DamagedPictures.Cut("photo.gif"), Damaged),
        ("cut.tiff", DamagedPictures.Fixture("cut-lzw.tiff"), Damaged),
        ("fax.tiff", DamagedPictures.Overwritten("ccitt-g4.tiff", at: 150, count: 40, value: 0), Damaged),
        ("moving.gif", DamagedPictures.Fixture("animated.gif"), "the picture has 3 pages or frames; only single pictures can be changed."),
        ("moving.png", DamagedPictures.Fixture("animated.png"), "the picture has 3 pages or frames; only single pictures can be changed."),
        ("moving.webp", DamagedPictures.Fixture("animated.webp"), "the picture has 3 pages or frames; only single pictures can be changed."),
        ("apart.png", PictureBlocks.AnimatedPng(DamagedPictures.Fixture("palette.png"), frames: 1, stillIsFrame: false), "the picture has 2 pages or frames; only single pictures can be changed."),
        ("pages.tiff", DamagedPictures.Fixture("two-page.tiff"), "the picture has 2 pages or frames; only single pictures can be changed."),
        ("bitmap.jpg", Bitmap(), NoPicture),
        ("targa.jpg", Targa(), NoPicture),
        ("empty.jpg", [], NoPicture),
    ];

    private static byte[] Bitmap()
    {
        using var dir = new TempDirectory();
        string path = Path.Combine(dir.Path, "bitmap.bmp");
        TestFileFactory.CreateTestBmp(path, 8, 8);
        return File.ReadAllBytes(path);
    }

    // 8x8, three bytes for each pixel, not packed. The format has no mark of its own at its start.
    private static byte[] Targa() => [0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 8, 0, 8, 0, 24, 0, .. Enumerable.Repeat((byte)120, 192)];

    private static Dictionary<string, string> Hashes(string folder) => Directory.GetFiles(folder)
        .ToDictionary(path => Path.GetFileName(path), path => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), StringComparer.Ordinal);

    private static PipelineGraph Graph(string input, string output, string typeKey, string choice) => PipelineBuilder.New()
        .AddSource("FolderInput", new { path = input })
        .AddTransform(typeKey, Config(typeKey, choice))
        .AddOutput("FolderOutput", new { path = output, mode = "move" })
        .Build();

    // The crop is a strip through the middle, so what is damaged in the last rows lies far outside it.
    // With "fits" every healthy picture stays as it is, as it does when it is converted to its own format.
    private static object Config(string typeKey, string choice) => typeKey switch
    {
        "ImageConvert" => new { format = choice },
        "ImageResize" when choice is "fits" => new { width = 32768 },
        "ImageResize" => new { width = 64, height = 8, mode = choice },
        _ => new { quality = 80, format = choice },
    };

    private static PipelineRunner Runner(TempDirectory dir) =>
        new(NodeRegistry.CreateDefault(NullLoggerFactory.Instance), NullLogger<PipelineRunner>.Instance, stagingRoot: dir.StagingRoot);
}
