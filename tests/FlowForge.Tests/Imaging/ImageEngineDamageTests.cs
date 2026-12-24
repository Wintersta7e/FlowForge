using System.Security.Cryptography;
using FlowForge.Core.Execution;
using FlowForge.Core.Imaging;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlowForge.Tests.Imaging;

/// <summary>A picture that was not read whole must never come back, since a move deletes its original afterwards.</summary>
public class ImageEngineDamageTests
{
    private const string Damaged = "the picture is damaged or incomplete.";

    /// <summary>What is broken, by a name the test output can show.</summary>
    private static readonly Dictionary<string, Func<byte[]>> Broken = new(StringComparer.Ordinal)
    {
        ["jpeg cut"] = () => DamagedPictures.Cut("photo-tagged.jpg"),
        ["jpeg without its last two bytes"] = () => DamagedPictures.Fixture("photo-tagged.jpg")[..^2],
        ["jpeg cut and closed"] = () => DamagedPictures.JpegCutAndClosed("photo-tagged.jpg", lostBytes: 500),
        ["jpeg cut and closed near its end"] = () => DamagedPictures.JpegCutAndClosed("photo-tagged.jpg", lostBytes: 40),
        ["png cut"] = () => DamagedPictures.Cut("palette.png"),
        ["png without its end"] = () => DamagedPictures.PngWithoutEnd("palette.png"),
        ["png overwritten"] = () => DamagedPictures.Overwritten("palette.png", at: 500, count: 4),
        ["gif cut"] = () => DamagedPictures.Cut("photo.gif"),
        ["gif with an empty first block"] = () => DamagedPictures.Overwritten("photo.gif", at: 408, count: 1, value: 0),
        ["gif cut and closed"] = () => DamagedPictures.GifCutAndClosed("photo.gif", lostBlocks: 2),
        ["webp cut"] = () => DamagedPictures.Cut("lossless.webp"),
        ["lzw tiff cut"] = () => DamagedPictures.Fixture("cut-lzw.tiff"),
        ["uncompressed tiff cut"] = () => DamagedPictures.Fixture("bigtiff.tiff")[..^200],
        ["tiled tiff overwritten"] = () => DamagedPictures.Overwritten("tiled.tiff", at: 2457 - 60, count: 40),
        ["tiled tiff cut"] = () => DamagedPictures.Cut("tiled.tiff"),
        ["jpeg tiff overwritten"] = () => DamagedPictures.Overwritten("jpeg-strips.tiff", at: 3000, count: 200, value: 0),
        ["fax 3 overwritten"] = () => DamagedPictures.Overwritten("ccitt-g3.tiff", at: 200, count: 40, value: 0),
        ["fax 3 without its dots"] = () => DamagedPictures.FaxWithoutDots(compression: 3),
        ["fax 4 without its dots"] = () => DamagedPictures.FaxWithoutDots(compression: 4),
        ["fax 4 overwritten"] = () => DamagedPictures.Overwritten("ccitt-g4.tiff", at: 150, count: 40, value: 0),
    };

    public static TheoryData<string> BrokenFiles() => [.. Broken.Keys];

    [Theory]
    [MemberData(nameof(BrokenFiles))]
    public async Task Damaged_pictures_never_come_back(string what)
    {
        using var dir = new TempDirectory();

        (await EngineRun.RefusalAsync(Broken[what](), dir.Path)).Should().Be(Damaged);
    }

    // A smaller result may need few of the pixels, and a crop none of the damaged ones.
    [Theory]
    [MemberData(nameof(BrokenFiles))]
    public async Task Damaged_pictures_never_come_back_in_another_size(string what)
    {
        using var dir = new TempDirectory();
        string path = Path.Combine(dir.Path, "picture");
        await File.WriteAllBytesAsync(path, Broken[what]());
        (int Width, int Height, ResizeMode Mode)[] sizes =
        [
            (400, 4, ResizeMode.Crop), (4, 400, ResizeMode.Crop), (1, 1, ResizeMode.Crop), (1, 1, ResizeMode.Stretch), (31, 7, ResizeMode.Stretch),
            (50, 50, ResizeMode.Max), (50, 50, ResizeMode.Min), (300, 300, ResizeMode.Pad), (1000, 1000, ResizeMode.Max),
        ];

        foreach ((int width, int height, ResizeMode mode) in sizes)
        {
            await FluentActions.Awaiting(() => EngineRun.ResizeAsync(path, ImageFormat.Png, width, height, mode, dir.Path))
                .Should().ThrowAsync<ImageRefusedException>($"{mode} {width}x{height}").WithMessage(Damaged);
        }
    }

    // What is kept as it is, or cropped, has to be read to its end as well.
    [Theory]
    [MemberData(nameof(BrokenFiles))]
    public async Task Reading_a_picture_whole_finds_the_damage(string what)
    {
        using var dir = new TempDirectory();
        string path = Path.Combine(dir.Path, "picture");
        await File.WriteAllBytesAsync(path, Broken[what]());
        var engine = new ImageEngine(NullLogger.Instance);

        Func<Task> read = async () =>
        {
            using ImageEngine.SourcePicture source = await engine.OpenAsync(path, CancellationToken.None);
            engine.ReadWhole(source, CancellationToken.None);
        };

        await read.Should().ThrowAsync<ImageRefusedException>().WithMessage(Damaged);
    }

    [Fact]
    public async Task A_picture_read_whole_can_still_be_written()
    {
        var engine = new ImageEngine(NullLogger.Instance);
        using ImageEngine.SourcePicture source = await engine.OpenAsync(TestFileFactory.ImageFixturePath("photo-tagged.jpg"), CancellationToken.None);

        engine.ReadWhole(source, CancellationToken.None);
        engine.Write(source, new ImageOutput(ImageFormat.Png), CancellationToken.None).Should().NotBeEmpty();
        FluentActions.Invoking(() => engine.Write(source, new ImageOutput(ImageFormat.Png), CancellationToken.None))
            .Should().Throw<InvalidOperationException>("the pixels come only once");
    }

    // Phones put more behind the picture: a second one, or a short film.
    [Fact]
    public async Task Bytes_after_the_end_of_a_jpeg_do_no_harm()
    {
        using var dir = new TempDirectory();

        (await EngineRun.RefusalAsync([.. DamagedPictures.Fixture("photo-tagged.jpg"), .. DamagedPictures.Fixture("photo-tagged.jpg"), 0, 1, 2], dir.Path))
            .Should().BeNull();
    }

    [Fact]
    public async Task A_move_keeps_every_damaged_original_and_delivers_nothing_for_it()
    {
        using var dir = new TempDirectory();
        var before = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string what, Func<byte[]> file) in Broken)
        {
            string path = Path.Combine(dir.Path, what + ".png");
            await File.WriteAllBytesAsync(path, file());
            before[path] = Hash(path);
        }

        string healthy = Path.Combine(dir.Path, "healthy.png");
        await File.WriteAllBytesAsync(healthy, DamagedPictures.Fixture("palette.png"));
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = dir.Path, recursive = false })
            .AddTransform(ImageEngineNode.RegisteredTypeKey, new { })
            .AddOutput("FolderOutput", new { path = dir.OutputPath, mode = "move" })
            .Build();

        ExecutionResult result = await CreateRunner(dir.StagingRoot).RunAsync(graph);

        result.Failed.Should().Be(Broken.Count);
        File.Exists(healthy).Should().BeFalse("a healthy picture is moved");
        before.Keys.Where(path => !File.Exists(path) || !string.Equals(Hash(path), before[path], StringComparison.Ordinal)).Should().BeEmpty();
        Directory.GetFiles(dir.OutputPath).Select(Path.GetFileName).Should().Equal("healthy.png");
        Directory.GetFileSystemEntries(dir.StagingRoot).Should().BeEmpty();
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static PipelineRunner CreateRunner(string stagingRoot)
    {
        var registry = NodeRegistry.CreateDefault(NullLoggerFactory.Instance);
        registry.Register<ImageEngineNode>(ImageEngineNode.RegisteredTypeKey, () => new ImageEngineNode(), "Image Engine Probe", NodeCategory.Transform, () => []);
        return new PipelineRunner(registry, NullLogger<PipelineRunner>.Instance, maxConcurrency: 2, stagingRoot: stagingRoot);
    }
}
