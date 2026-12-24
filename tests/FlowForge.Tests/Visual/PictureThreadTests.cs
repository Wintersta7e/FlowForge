using System.Collections.Concurrent;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using FlowForge.Core.Imaging;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FlowForge.UI.ViewModels;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Visual;

/// <summary>A run started from the window works on its pictures away from the window's thread, one after the other.</summary>
[Collection(VisualCollection.Name)]
public sealed class PictureThreadTests
{
    private readonly ITestOutputHelper _output;

    public PictureThreadTests(ITestOutputHelper output) => _output = output;

    [AvaloniaFact]
    public async Task Pictures_are_read_and_written_off_the_window_thread_one_at_a_time()
    {
        using var session = VisualSession.Open(_output);
        MainWindowViewModel vm = session.ViewModel;
        string input = Directory.CreateDirectory(Path.Combine(session.Temp.Path, "in")).FullName;
        TestFileFactory.CreatePhoto(Path.Combine(input, "stays.jpg"), 300, 200, seed: 1);
        TestFileFactory.CreatePhoto(Path.Combine(input, "shrinks.jpg"), 900, 600, seed: 2);
        TestFileFactory.CreateTestPng(Path.Combine(input, "converts.png"), 500, 400);
        vm.Editor.LoadGraph(Graph(input, session.Temp.OutputPath), vm.Registry).Should().Be(0);
        var seen = new ConcurrentQueue<(PictureMoment Moment, bool OnWindowThread)>();
        ImageEngine.Watcher = moment => seen.Enqueue((moment, Dispatcher.UIThread.CheckAccess()));

        vm.RunCommand.Execute(null);
        session.RenderUntil(() => !vm.ExecutionLog.IsRunning && vm.ExecutionLog.Summary is not null, TimeSpan.FromSeconds(20), "the run ended");

        (PictureMoment Moment, bool OnWindowThread)[] run = [.. seen];
        PictureMoment[] order = [.. run.Select(entry => entry.Moment).Where(moment => moment is PictureMoment.Opening or PictureMoment.Closed)];
        _output.WriteLine($"[threads] {vm.ExecutionLog.Summary} {string.Join(", ", run.GroupBy(entry => entry.Moment).Select(group => $"{group.Key} {group.Count()}"))}");
        run.Should().OnlyContain(entry => !entry.OnWindowThread);
        run.Select(entry => entry.Moment).Should().Contain([PictureMoment.LibraryCalled, PictureMoment.LibraryAtWork, PictureMoment.Staged]);
        order.Should().Equal(Enumerable.Repeat(new[] { PictureMoment.Opening, PictureMoment.Closed }, 6).SelectMany(pair => pair), "three pictures go through two steps, and each is let go before the next");

        // The watcher does notice the window's thread.
        seen.Clear();
        using ImageEngine.SourcePicture here = await new ImageEngine(NullLogger.Instance).OpenAsync(Path.Combine(input, "stays.jpg"), CancellationToken.None);
        seen.Should().Contain((PictureMoment.Opening, true));
    }

    private static PipelineGraph Graph(string input, string output) => PipelineBuilder.New()
        .AddSource("FolderInput", new { path = input })
        .AddTransform("ImageConvert", new { format = "jpg" })
        .AddTransform("ImageResize", new { width = 400 })
        .AddOutput("FolderOutput", new { path = output })
        .Build();
}
