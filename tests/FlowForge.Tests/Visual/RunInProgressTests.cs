using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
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
        switch (command)
        {
            case "New":
                vm.NewCommand.Execute(null);
                break;
            case "Open":
                vm.OpenCommand.Execute(null);
                break;
            case "Open recent":
                vm.OpenRecentCommand.Execute(other);
                break;
            default:
                vm.LoadTemplateCommand.Execute(VisualSession.WebExportTemplate);
                break;
        }

        // Long enough for a file to be read and shown, if the command went ahead.
        session.TryRenderUntil(() => !vm.Editor.Nodes.Select(node => node.Id).SequenceEqual(stations), TimeSpan.FromMilliseconds(500), "the canvas replaced");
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
}
