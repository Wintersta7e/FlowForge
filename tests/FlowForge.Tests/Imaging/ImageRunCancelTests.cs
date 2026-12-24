using System.Security.Cryptography;
using FlowForge.Core.Execution;
using FlowForge.Core.Imaging;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Imaging;

/// <summary>A move of pictures that is stopped at a chosen point. Nothing half done stays, and no original is lost.</summary>
public class ImageRunCancelTests
{
    private const int Pictures = 3;
    private const int MostRuns = 20;

    private readonly ITestOutputHelper _output;

    public ImageRunCancelTests(ITestOutputHelper output) => _output = output;

    // The sources are JPG, so jpg stops the reading of a picture that would stay as it is. On a busy machine the library
    // can finish a picture, a small one above all, before it reports any work. Nothing was stopped then, so the run
    // proves nothing and is repeated.
    [Theory]
    [InlineData("png")]
    [InlineData("jpg")]
    public async Task Stopped_while_the_library_works(string format)
    {
        int runs = 1;
        while (!await StopsAtTheSecondPictureAsync(format))
        {
            runs++.Should().BeLessThan(MostRuns, "the library reports its work in nearly every run");
        }

        _output.WriteLine($"[cancel] runs needed: {runs}");
    }

    /// <returns>False when the library reported no work on the second picture, so that nothing was stopped.</returns>
    private async Task<bool> StopsAtTheSecondPictureAsync(string format)
    {
        using var dir = new TempDirectory();
        Dictionary<string, string> before = CreateInput(dir, width: 2400, height: 1800);
        using var cancel = new CancellationTokenSource();
        var after = new List<PictureMoment>();
        int opened = 0;
        ImageEngine.Watcher = moment =>
        {
            opened += moment == PictureMoment.Opening ? 1 : 0;
            if (cancel.IsCancellationRequested)
            {
                after.Add(moment);
            }
            else if (opened == 2 && moment == PictureMoment.LibraryAtWork)
            {
                cancel.Cancel();
            }
        };

        Exception? end = await Record.ExceptionAsync(() => Runner(dir).RunAsync(Graph(dir, format), ct: cancel.Token));
        if (end is null && !cancel.IsCancellationRequested)
        {
            return false;
        }

        end.Should().BeAssignableTo<OperationCanceledException>();
        _output.WriteLine($"[cancel] at work, picture {opened} of {Pictures}, then {string.Join(", ", after)}");
        opened.Should().Be(2, "the cancel came in the middle of the second picture");
        after.Should().Equal([PictureMoment.Closed], "the library stopped, and the picture was let go without a result");
        NothingIsDelivered(dir, before);
        return true;
    }

    [Fact]
    public async Task Stopped_between_staging_and_delivery()
    {
        using var dir = new TempDirectory();
        Dictionary<string, string> before = CreateInput(dir);
        using var cancel = new CancellationTokenSource();
        int staged = 0;
        int waiting = 0;
        ImageEngine.Watcher = moment =>
        {
            if (moment == PictureMoment.Staged && ++staged == Pictures)
            {
                waiting = Directory.GetFiles(dir.StagingRoot, "*.png", SearchOption.AllDirectories).Length;
                cancel.Cancel();
            }
        };

        await FluentActions.Awaiting(() => Runner(dir).RunAsync(Graph(dir, "png"), ct: cancel.Token)).Should().ThrowAsync<OperationCanceledException>();

        waiting.Should().Be(Pictures, "every picture was finished and none delivered");
        NothingIsDelivered(dir, before);
    }

    [Fact]
    public async Task Stopped_after_the_first_delivery_leaves_it_in_place()
    {
        using var dir = new TempDirectory();
        Dictionary<string, string> before = CreateInput(dir);
        using var cancel = new CancellationTokenSource();
        var progress = new SynchronousProgress(value =>
        {
            if (value is FileProcessed)
            {
                cancel.Cancel();
            }
        });

        await FluentActions.Awaiting(() => Runner(dir).RunAsync(Graph(dir, "png"), progress: progress, ct: cancel.Token)).Should().ThrowAsync<OperationCanceledException>();

        string delivered = Directory.GetFileSystemEntries(dir.OutputPath).Should().ContainSingle("one was finished, and no other was begun").Subject;
        PictureReader.Size(delivered).Should().Be((1200, 900));
        string original = before.Keys.Single(path => string.Equals(Path.GetFileNameWithoutExtension(path), Path.GetFileNameWithoutExtension(delivered), StringComparison.Ordinal));
        _output.WriteLine($"[cancel] delivered {Path.GetFileName(delivered)}, its original {(File.Exists(original) ? "stays" : "is moved")}");
        before.Remove(original);
        before.Should().HaveCount(Pictures - 1).And.OnlyContain(file => File.Exists(file.Key) && Hash(file.Key) == file.Value);
        Directory.GetFileSystemEntries(dir.StagingRoot).Should().BeEmpty();
    }

    private static void NothingIsDelivered(TempDirectory dir, Dictionary<string, string> before)
    {
        before.Should().HaveCount(Pictures).And.OnlyContain(file => File.Exists(file.Key) && Hash(file.Key) == file.Value);
        Directory.GetFileSystemEntries(dir.OutputPath).Should().BeEmpty();
        if (Directory.Exists(dir.StagingRoot))
        {
            Directory.GetFileSystemEntries(dir.StagingRoot).Should().BeEmpty();
        }
    }

    private static Dictionary<string, string> CreateInput(TempDirectory dir, int width = 1200, int height = 900)
    {
        string input = Directory.CreateDirectory(Path.Combine(dir.Path, "in")).FullName;
        Directory.CreateDirectory(dir.OutputPath);
        for (int i = 1; i <= Pictures; i++)
        {
            TestFileFactory.CreatePhoto(Path.Combine(input, $"photo{i}.jpg"), width, height, seed: i, quality: 90);
        }

        return Directory.GetFiles(input).ToDictionary(path => path, Hash, StringComparer.Ordinal);
    }

    private static PipelineGraph Graph(TempDirectory dir, string format) => PipelineBuilder.New()
        .AddSource("FolderInput", new { path = Path.Combine(dir.Path, "in") })
        .AddTransform("ImageConvert", new { format })
        .AddOutput("FolderOutput", new { path = dir.OutputPath, mode = "move" })
        .Build();

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static PipelineRunner Runner(TempDirectory dir) =>
        new(NodeRegistry.CreateDefault(NullLoggerFactory.Instance), NullLogger<PipelineRunner>.Instance, maxConcurrency: 1, stagingRoot: dir.StagingRoot);

    private sealed class SynchronousProgress(Action<PipelineProgressEvent> report) : IProgress<PipelineProgressEvent>
    {
        public void Report(PipelineProgressEvent value) => report(value);
    }
}
