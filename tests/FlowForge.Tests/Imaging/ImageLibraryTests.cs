using FlowForge.Core.Execution;
using FlowForge.Core.Imaging;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Transforms;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Imaging;

[Collection(ImageLibraryCollection.Name)]
public class ImageLibraryTests
{
    private readonly ITestOutputHelper _output;

    public ImageLibraryTests(ITestOutputHelper output) => _output = output;

    // Cancelled at the first pixels of each call. What was read by then lies in the library's memory until the picture
    // is disposed.
    [Fact]
    public async Task A_save_stops_when_it_is_cancelled_and_leaves_no_memory_behind()
    {
        using var dir = new TempDirectory();
        string path = Path.Combine(dir.Path, "large.jpg");
        TestFileFactory.CreatePhoto(path, 6000, 4000, seed: 1, quality: 95);
        var engine = new ImageEngine(NullLogger.Instance);
        ImageEngine.SourcePicture saved = await engine.OpenAsync(path, CancellationToken.None);
        ImageEngine.SourcePicture read = await engine.OpenAsync(path, CancellationToken.None);
        using var beforeSave = new CancellationTokenSource();
        await beforeSave.CancelAsync();

        FluentActions.Invoking(() => engine.Write(saved, new ImageOutput(ImageFormat.Png), beforeSave.Token)).Should().Throw<OperationCanceledException>();

        using var duringSave = new CancellationTokenSource();
        ImageEngine.Watcher = CancelAtTheFirstPixels(duringSave);
        var time = System.Diagnostics.Stopwatch.StartNew();
        FluentActions.Invoking(() => engine.Write(saved, new ImageOutput(ImageFormat.Png) { PngLevel = 9 }, duringSave.Token)).Should().Throw<OperationCanceledException>();
        _output.WriteLine($"[cancel] save ended after {time.ElapsedMilliseconds} ms");

        using var duringRead = new CancellationTokenSource();
        ImageEngine.Watcher = CancelAtTheFirstPixels(duringRead);
        time.Restart();
        FluentActions.Invoking(() => engine.ReadWhole(read, duringRead.Token)).Should().Throw<OperationCanceledException>();
        _output.WriteLine($"[cancel] reading ended after {time.ElapsedMilliseconds} ms");

        saved.Dispose();
        read.Dispose();
        NoMemoryShouldStayBehind();
    }

    // Without a handler the library writes its warnings to the error output of the process. Its errors are one list
    // for all threads, so its text must not be tied to a file.
    [Fact]
    public async Task What_the_library_says_goes_to_the_log_and_not_to_the_user()
    {
        using var dir = new TempDirectory();
        var logger = new LineLogger();
        string path = Path.Combine(dir.Path, "holiday.jpg");
        await File.WriteAllBytesAsync(path, DamagedPictures.JpegCutAndClosed("photo-tagged.jpg", lostBytes: 500));

        ImageRefusedException refusal = (await FluentActions.Awaiting(() => EngineRun.WriteAsync(path, new ImageOutput(ImageFormat.Png), dir.Path, logger))
            .Should().ThrowAsync<ImageRefusedException>()).Which;

        _output.WriteLine(string.Join(Environment.NewLine, logger.Lines));
        refusal.Message.Should().Be("the picture is damaged or incomplete.");
        refusal.InnerException.Should().BeNull("whoever logs it would add the library's text to this file's name");
        logger.Lines.Should().Contain(line => line.Contains("error in tile", StringComparison.Ordinal), "that is a warning, which has no other way out than the handler")
            .And.Contain(line => line.Contains("Corrupt JPEG data", StringComparison.Ordinal), "that is the error itself");
        logger.Lines.Should().OnlyContain(line => line.StartsWith("Information Picture library: ", StringComparison.Ordinal) || line.StartsWith("Debug Picture library: ", StringComparison.Ordinal))
            .And.NotContain(line => line.Contains("holiday", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_step_logs_a_damaged_picture_once_and_leaves_nothing_behind()
    {
        using var dir = new TempDirectory();
        using RunContext context = TestRunContext.Live(dir.StagingRoot);
        var logger = new LineLogger();
        FileJob job = await DamagedJobAsync(dir);

        await Convert(logger).TransformAsync(job, context);

        job.Status.Should().Be(FileJobStatus.Failed);
        job.ErrorMessage.Should().Be("ImageConvert: the picture is damaged or incomplete.");
        job.ContentPath.Should().Be(job.OriginalPath);
        logger.Lines.Where(line => !line.Contains(" Picture library: ", StringComparison.Ordinal) && !line.StartsWith("Debug", StringComparison.Ordinal))
            .Should().Equal($"Warning ImageConvert refused {job.OriginalPath}: {job.ErrorMessage}");
        logger.Lines.Should().NotContain(line => line.StartsWith("Warning Picture library", StringComparison.Ordinal), "the command shows warnings");
        Directory.Exists(dir.StagingRoot).Should().BeFalse();
        NoMemoryShouldStayBehind();
    }

    // The token is cancelled while the library reports the damage, so both ends meet in one save.
    [Fact]
    public async Task A_cancelled_step_does_not_call_the_picture_damaged()
    {
        using var dir = new TempDirectory();
        using RunContext context = TestRunContext.Live(dir.StagingRoot);
        using var cancel = new CancellationTokenSource();
        var logger = new LineLogger(line =>
        {
            if (line.Contains(" Picture library: ", StringComparison.Ordinal))
            {
                cancel.Cancel();
            }
        });
        FileJob job = await DamagedJobAsync(dir);

        await FluentActions.Awaiting(() => Convert(logger).TransformAsync(job, context, cancel.Token)).Should().ThrowAsync<OperationCanceledException>();

        job.Status.Should().NotBe(FileJobStatus.Failed);
        job.ErrorMessage.Should().BeNull();
        logger.Lines.Should().NotContain(line => line.StartsWith("Warning", StringComparison.Ordinal));
        Directory.Exists(dir.StagingRoot).Should().BeFalse();
        NoMemoryShouldStayBehind();
    }

    // A thread of the library gives its last buffer back when it ends, which on a busy machine is a few milliseconds
    // after the call that was stopped has returned.
    private void NoMemoryShouldStayBehind()
    {
        long atOnce = ImageEngine.LibraryMemory;
        SpinWait.SpinUntil(() => ImageEngine.LibraryMemory == 0, TimeSpan.FromSeconds(5));
        _output.WriteLine($"[memory] {atOnce} bytes left at once, {ImageEngine.LibraryMemory} in the end");
        ImageEngine.LibraryMemory.Should().Be(0);
    }

    private static Action<PictureMoment> CancelAtTheFirstPixels(CancellationTokenSource cancel) => moment =>
    {
        if (moment == PictureMoment.LibraryAtWork)
        {
            cancel.Cancel();
        }
    };

    private static async Task<FileJob> DamagedJobAsync(TempDirectory dir)
    {
        string path = Path.Combine(dir.Path, "holiday.jpg");
        await File.WriteAllBytesAsync(path, DamagedPictures.JpegCutAndClosed("photo-tagged.jpg", lostBytes: 500));
        return new FileJob { OriginalPath = path, CurrentPath = path, ContentPath = path };
    }

    private static ImageConvertNode Convert(ILogger<ImageConvertNode> logger)
    {
        var node = new ImageConvertNode(logger);
        node.Configure(PipelineBuilder.Node("ImageConvert", new { format = "png" }).Config);
        return node;
    }

    private sealed class LineLogger(Action<string>? onLine = null) : ILogger<ImageConvertNode>
    {
        private readonly Lock _gate = new();
        private readonly List<string> _lines = [];

        public IReadOnlyList<string> Lines
        {
            get
            {
                lock (_gate)
                {
                    return [.. _lines];
                }
            }
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        // The library calls from threads of its own.
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            string line = $"{logLevel} {formatter(state, exception)}";
            lock (_gate)
            {
                _lines.Add(line);
            }

            onLine?.Invoke(line);
        }
    }
}
