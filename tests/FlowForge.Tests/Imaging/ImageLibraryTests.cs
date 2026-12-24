using FlowForge.Core.Imaging;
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

    // The picture takes seconds to write, so the token is cancelled in the middle of it. What was read by then lies
    // in the library's memory until the picture is disposed.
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

        using var duringSave = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        var time = System.Diagnostics.Stopwatch.StartNew();
        FluentActions.Invoking(() => engine.Write(saved, new ImageOutput(ImageFormat.Png) { PngLevel = 9 }, duringSave.Token)).Should().Throw<OperationCanceledException>();
        _output.WriteLine($"[cancel] save ended after {time.ElapsedMilliseconds} ms");

        using var duringRead = new CancellationTokenSource(TimeSpan.FromMilliseconds(20));
        time.Restart();
        FluentActions.Invoking(() => engine.ReadWhole(read, duringRead.Token)).Should().Throw<OperationCanceledException>();
        _output.WriteLine($"[cancel] reading ended after {time.ElapsedMilliseconds} ms");

        saved.Dispose();
        read.Dispose();
        _output.WriteLine($"[memory] {ImageEngine.LibraryMemory} bytes left");
        ImageEngine.LibraryMemory.Should().Be(0);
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

    private sealed class LineLogger : ILogger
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
            lock (_gate)
            {
                _lines.Add($"{logLevel} {formatter(state, exception)}");
            }
        }
    }
}
