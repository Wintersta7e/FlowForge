using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FlowForge.UI.Services;
using FlowForge.UI.UndoRedo.Commands;
using FlowForge.UI.ViewModels;
using FluentAssertions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Visual;

/// <summary>
/// While a run is going, nothing takes the pipeline off the canvas or the stop button away: the
/// commands that would are refused, and the window says why.
/// </summary>
[Collection(VisualCollection.Name)]
public sealed class RunInProgressTests
{
    private static readonly TimeSpan RunDeadline = TimeSpan.FromSeconds(10);

    private readonly ITestOutputHelper _output;

    public RunInProgressTests(ITestOutputHelper output) => _output = output;

    [AvaloniaTheory]
    [InlineData("New")]
    [InlineData("Open")]
    [InlineData("Open recent")]
    [InlineData("Template")]
    public async Task Replacing_the_pipeline_waits_for_the_run_and_leaves_the_stop_button(string command)
    {
        using var gate = new RunGate();
        using var session = VisualSession.Open(_output, loggerProvider: gate);
        MainWindowViewModel vm = session.ViewModel;
        session.Temp.CreateFiles(Path.Combine("in", "a.txt"));
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = Path.Combine(session.Temp.Path, "in"), filter = "*.txt" })
            .AddOutput("FolderOutput", new { path = session.Temp.OutputPath, mode = "copy" })
            .Build();
        vm.Editor.LoadGraph(graph, vm.Registry).Should().Be(0);
        var stations = vm.Editor.Nodes.Select(node => node.Id).ToList();
        string other = Path.Combine(session.Temp.Path, "other.ffpipe");
        await PipelineSerializer.SaveAsync(PipelineBuilder.New().AddSource("FolderInput", new { path = "elsewhere" }).Build(), other);
        session.Dialogs.OpenFileResult = other;

        gate.Arm();
        vm.RunCommand.Execute(null);
        session.RenderUntil(() => gate.IsHolding, "the run held in progress");
        Task refused = Replace(vm, command, other);

        // Long enough for a file to be read and shown, if the command went ahead.
        session.TryRenderUntil(() => !vm.Editor.Nodes.Select(node => node.Id).SequenceEqual(stations), TimeSpan.FromMilliseconds(500), "the canvas replaced");
        await refused;
        _output.WriteLine($"{command}: running={vm.ExecutionLog.IsRunning} can stop={vm.CancelCommand.CanExecute(null)} stations={vm.Editor.Nodes.Count} dialogs={string.Join(",", session.Dialogs.Calls)}");

        vm.ExecutionLog.IsRunning.Should().BeTrue("the run is still going");
        vm.CancelCommand.CanExecute(null).Should().BeTrue("a run in progress can always be stopped");
        vm.Editor.Nodes.Select(node => node.Id).Should().Equal(stations, "the pipeline being run stays on the canvas");
        session.Dialogs.Calls.Should().BeEmpty("nothing is asked for a command that is refused");

        TextBlock refusal = session.ById<TextBlock>("RunRefusal");
        session.RenderUntil(() => refusal.IsEffectivelyVisible && refusal.Bounds.Width > 0, "the reason shown");
        session.InsideClient("reason", refusal).Should().BeTrue();
        refusal.Text.Should().Contain("has to wait: a run is going").And.Contain("Esc");
        if (string.Equals(command, "New", StringComparison.Ordinal))
        {
            using WriteableBitmap frame = session.Capture(VisualFrames.RefusedDuringRun);
        }

        session.Press("Escape");
        gate.Release();
        session.RenderUntil(() => !vm.ExecutionLog.IsRunning && vm.ExecutionLog.Summary is not null, RunDeadline, "the run ended");
        vm.ExecutionLog.Summary.Should().Be("Execution cancelled.");
        vm.ExecutionLog.Refusal.Should().BeNull("with the run over, nothing has to wait");
    }

    // The run starts while the command still waits: for a slow drive, or for the answer about unsaved changes.
    [AvaloniaTheory]
    [InlineData("Open", "the file")]
    [InlineData("Open recent", "the file")]
    [InlineData("New", "the answer")]
    [InlineData("Template", "the answer")]
    public async Task A_run_that_starts_while_a_command_waits_keeps_its_pipeline(string command, string waitsFor)
    {
        using var gate = new RunGate();
        using var session = VisualSession.Open(_output, loggerProvider: gate);
        MainWindowViewModel vm = session.ViewModel;
        session.Temp.CreateFiles(Path.Combine("in", "a.txt"));
        PipelineGraph running = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = Path.Combine(session.Temp.Path, "in") })
            .AddOutput("FolderOutput", new { path = session.Temp.OutputPath })
            .Build();
        vm.Editor.LoadGraph(running, vm.Registry).Should().Be(0);
        var stations = vm.Editor.Nodes.Select(node => node.Id).ToList();
        session.Dialogs.OpenFileResult = "other.ffpipe";
        var file = new TaskCompletionSource<PipelineGraph>();
        vm.ReadFileAsync = _ => file.Task;
        if (string.Equals(waitsFor, "the answer", StringComparison.Ordinal))
        {
            vm.Editor.UndoRedo.Execute(new CompositeCommand([], "an edit"));
            session.Dialogs.PendingConfirm = new TaskCompletionSource<UnsavedChangesChoice>();
        }

        string title = vm.Title;
        Task waiting = Replace(vm, command, "other.ffpipe");
        waiting.IsCompleted.Should().BeFalse("it waits for {0}", waitsFor);
        gate.Arm();
        vm.RunCommand.Execute(null);
        session.RenderUntil(() => gate.IsHolding, "the run held in progress");
        string phase = vm.ExecutionLog.PhaseLabel;

        file.SetResult(PipelineBuilder.New().AddSource("FolderInput", new { path = "elsewhere" }).Build());
        session.Dialogs.PendingConfirm?.SetResult(UnsavedChangesChoice.Discard);
        session.RenderUntil(() => waiting.IsCompleted, "the command ended");
        await waiting;

        vm.Editor.Nodes.Select(node => node.Id).Should().Equal(stations, "the pipeline being run stays on the canvas");
        vm.Title.Should().Be(title);
        vm.ExecutionLog.PhaseLabel.Should().Be(phase, "the log is still the run's");
        vm.ExecutionLog.Summary.Should().BeNull();
        vm.ExecutionLog.Refusal.Should().Contain("has to wait: a run is going");

        gate.Release();
        session.RenderUntil(() => !vm.ExecutionLog.IsRunning, RunDeadline, "the run ended");
        vm.Editor.Nodes.Select(node => node.Id).Should().Equal(stations);
        vm.ExecutionLog.Summary.Should().NotBeNull();
    }
    private static Task Replace(MainWindowViewModel vm, string command, string file) => command switch
    {
        "New" => vm.NewCommand.ExecuteAsync(null),
        "Open" => vm.OpenCommand.ExecuteAsync(null),
        "Open recent" => vm.OpenRecentCommand.ExecuteAsync(file),
        _ => vm.LoadTemplateCommand.ExecuteAsync(VisualSession.WebExportTemplate),
    };
}
