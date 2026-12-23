using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using FlowForge.Core.Pipeline;
using FlowForge.Core.Pipeline.Templates;
using FlowForge.Tests.Helpers;
using FlowForge.UI.UndoRedo.Commands;
using FlowForge.UI.ViewModels;
using FluentAssertions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Visual;

/// <summary>
/// What the window says became of each file: one row per output, with where the file came from, where it went and why
/// not when it did not, in the dry run and in the run; and a summary that says when the dry run no longer holds.
/// </summary>
[Collection(VisualCollection.Name)]
public sealed class ResultRowsTests
{
    private const string AlreadyThere = "already there with the same content";
    private const string Dropped = "dropped by a filter";
    private const string AtTheRun = "checked at the run";

    private static readonly TimeSpan RunDeadline = TimeSpan.FromSeconds(30);

    private readonly ITestOutputHelper _output;

    public ResultRowsTests(ITestOutputHelper output) => _output = output;

    [AvaloniaFact]
    public void Dry_run_of_three_photos_into_three_sizes_reads_as_designed()
    {
        using var session = VisualSession.Open(_output, new Size(1400, 820));
        MainWindowViewModel vm = session.ViewModel;
        string[] photos = ["IMG_2041.jpg", "IMG_2042.jpg", "IMG_2043.jpg"];
        string input = Path.Combine(session.Temp.Path, "Photos");
        TestFileFactory.CreateTestImages(input, photos);
        PipelineGraph graph = PipelineTemplateLibrary.CreateFromTemplate("photo-versions");
        PreviewPipelineRows.Answer(graph, "From", input);
        PreviewPipelineRows.Answer(graph, "To", session.Temp.OutputPath);
        vm.Editor.LoadGraph(graph, vm.Registry).Should().Be(0);
        TextBlock caption = session.ById<TextBlock>("ConsoleIdleCaption");
        caption.Text.Should().Be("// awaiting ignition signal");

        Preview(session);
        session.Drag(session.CentreOf(session.Window.GetVisualDescendants().OfType<GridSplitter>().Single()), new Vector(0, -120), MouseButton.Left);
        session.Window.MouseMove(new Point(1, 1));
        vm.Editor.RequestFitToScreen();
        session.RenderUntil(session.StationsInsideCanvas, "every station fitted on screen");
        using WriteableBitmap frame = session.Capture(VisualFrames.DryRunResults);

        Row[] expected = photos.SelectMany(photo => new[]
        {
            new Row("OK", photo, Path.Combine("full", photo), null, null),
            new Row("OK", photo, Path.Combine("web", photo), null, AtTheRun),
            new Row("OK", photo, Path.Combine("thumbs", photo), null, AtTheRun),
        }).ToArray();
        RowsOf(vm.ExecutionLog).Should().BeEquivalentTo(expected, "each photo has a row for every output");
        session.ById<TextBlock>("RunSummary").Text.Should().Be("Dry run: 3 photos, 9 files would be written, 6 checked at the run");
        session.ById<TextBlock>("SucceededCount").Text.Should().Be("9");
        caption.Text.Should().Be("// dry run finished, nothing was written");
        session.ShownText(session.Window).Should().Contain(Path.Combine("thumbs", photos[0]));
    }

    [AvaloniaFact]
    public void Every_output_of_every_file_has_its_row_in_the_dry_run_and_in_the_run()
    {
        using var session = VisualSession.Open(_output);
        MainWindowViewModel vm = session.ViewModel;
        string input = Path.Combine(session.Temp.Path, "in");
        string Out(string name) => Path.Combine(session.Temp.OutputPath, name);
        TestFileFactory.CreateTestImages(input, "a.jpg");
        TestFileFactory.CreateTestImages(Path.Combine(input, "trip"), "b.jpg");
        File.WriteAllText(Path.Combine(input, "trip", "notes.txt"), "notes");
        Directory.CreateDirectory(Out("flat"));
        File.Copy(Path.Combine(input, "a.jpg"), Path.Combine(Out("flat"), "a.jpg"));

        NodeDefinition source = PipelineBuilder.Node("FolderInput", new { path = input, recursive = true });
        NodeDefinition tree = PipelineBuilder.Node("FolderOutput", new { path = Out("tree"), mode = "copy", preserveStructure = true, sourceBasePath = input });
        NodeDefinition flat = PipelineBuilder.Node("FolderOutput", new { path = Out("flat"), mode = "copy" });
        NodeDefinition pictures = PipelineBuilder.Node("Filter", new { conditions = new[] { new { field = "extension", @operator = "equals", value = ".jpg" } } });
        NodeDefinition resize = PipelineBuilder.Node("ImageResize", new { width = 32 });
        NodeDefinition affix = PipelineBuilder.Node("RenameAddAffix", new { suffix = "_web" });
        NodeDefinition web = PipelineBuilder.Node("FolderOutput", new { path = Out("web"), mode = "copy" });
        var graph = new PipelineGraph { Name = "three outputs", Nodes = [source, tree, flat, pictures, resize, affix, web] };
        foreach ((NodeDefinition from, NodeDefinition to) in new[] { (source, tree), (source, flat), (source, pictures), (pictures, resize), (resize, affix), (affix, web) })
        {
            graph.Connections.Add(new Connection { FromNode = from.Id, ToNode = to.Id });
        }

        vm.Editor.LoadGraph(graph, vm.Registry).Should().Be(0);
        string b = Path.Combine("trip", "b.jpg");
        string notes = Path.Combine("trip", "notes.txt");

        Preview(session);
        List<Row> preview = RowsOf(vm.ExecutionLog);

        preview.Should().BeEquivalentTo(
        [
            new Row("OK", "a.jpg", Path.Combine("tree", "a.jpg"), null, null),
            new Row("OK", b, Path.Combine("tree", "trip", "b.jpg"), null, null),
            new Row("OK", notes, Path.Combine("tree", "trip", "notes.txt"), null, null),
            new Row("OK", "a.jpg", Path.Combine("flat", "a.jpg"), null, AtTheRun),
            new Row("OK", b, Path.Combine("flat", "b.jpg"), null, null),
            new Row("OK", notes, Path.Combine("flat", "notes.txt"), null, null),
            new Row("OK", "a.jpg", Path.Combine("web", "a_web.jpg"), null, AtTheRun),
            new Row("OK", b, Path.Combine("web", "b_web.jpg"), null, AtTheRun),
            new Row("SKIP", notes, null, Dropped, null),
        ]);
        vm.ExecutionLog.Summary.Should().Be("Dry run: 3 files, up to 8 files would be written, 1 skipped, 3 checked at the run");

        vm.RunCommand.Execute(null);
        session.RenderUntil(() => !vm.ExecutionLog.IsRunning, RunDeadline, "the run ended");
        List<Row> run = RowsOf(vm.ExecutionLog);

        run.Should().BeEquivalentTo(
        [
            new Row("OK", "a.jpg", Path.Combine("tree", "a.jpg"), null, null),
            new Row("OK", b, Path.Combine("tree", "trip", "b.jpg"), null, null),
            new Row("OK", notes, Path.Combine("tree", "trip", "notes.txt"), null, null),
            new Row("SKIP", "a.jpg", Path.Combine("flat", "a.jpg"), AlreadyThere, null),
            new Row("OK", b, Path.Combine("flat", "b.jpg"), null, null),
            new Row("OK", notes, Path.Combine("flat", "notes.txt"), null, null),
            new Row("OK", "a.jpg", Path.Combine("web", "a_web.jpg"), null, null),
            new Row("OK", b, Path.Combine("web", "b_web.jpg"), null, null),
            new Row("SKIP", notes, null, Dropped, null),
        ]);
        vm.ExecutionLog.Summary.Should().StartWith("Run complete: 3 files, 7 OK, 0 failed, 2 skipped, 1 of them already there (");
        session.ById<TextBlock>("ConsoleIdleCaption").Text.Should().Be("// awaiting ignition signal", "a run did write");

        // Every row the preview was sure of went where it said.
        run.Should().Contain(preview.Where(row => row.Marker is null));

        vm.ExecutionLog.SelectTabCommand.Execute("2");
        session.RenderUntil(() => session.ShownText(session.Window).Contains(Dropped), "the skipped files shown");
        using WriteableBitmap frame = session.Capture(VisualFrames.SkippedReasons);
        session.ShownText(session.Window).Should().Contain(AlreadyThere).And.Contain(Dropped);
    }

    [AvaloniaFact]
    public void A_setting_changed_after_a_dry_run_puts_the_preview_out_of_date()
    {
        const string summary = "Dry run: 1 file, 1 file would be written";
        using var session = VisualSession.Open(_output);
        MainWindowViewModel vm = session.ViewModel;
        LoadCopy(session, "a.txt");
        PipelineNodeViewModel output = vm.Editor.Nodes[1];
        TextBlock shown = session.ById<TextBlock>("RunSummary");

        Preview(session);
        shown.Text.Should().Be(summary);

        vm.Editor.UndoRedo.Execute(new MoveNodeCommand(output, output.Location, output.Location + new Vector(40, 0)));
        shown.Text.Should().Be(summary, "where a station stands changes nothing a run does");

        vm.Editor.UndoRedo.Execute(new ChangeConfigCommand(output.Config, "overwrite", default, JsonSerializer.SerializeToElement(true), keyExisted: false, "Change overwrite"));
        session.Pump();
        using WriteableBitmap frame = session.Capture(VisualFrames.DryRunOutOfDate);
        shown.Text.Should().Be("Preview out of date. " + summary);

        vm.Editor.Undo();
        shown.Text.Should().Be(summary, "the pipeline is again the one the dry run saw");

        vm.Editor.Undo();
        vm.Editor.Redo();
        vm.Editor.Redo();
        shown.Text.Should().StartWith("Preview out of date.");
        Preview(session);
        shown.Text.Should().Be(summary, "a new dry run is up to date");
    }

    [AvaloniaFact]
    public void Failures_with_nothing_delivered_open_the_errors_tab_until_the_next_run()
    {
        using var session = VisualSession.Open(_output);
        MainWindowViewModel vm = session.ViewModel;
        ExecutionLogViewModel log = vm.ExecutionLog;
        string input = LoadBroken(session);

        Run(session);
        _output.WriteLine($"summary='{log.Summary}' tab={log.SelectedTabIndex} reason='{log.ErrorEntries.Single().Reason}'");
        log.Failed.Should().Be(1);
        log.IsErrorsTabSelected.Should().BeTrue();
        log.ErrorEntries.Single().SourceText.Should().Be("broken.jpg");
        log.ErrorEntries.Single().Reason.Should().NotBeNullOrEmpty();
        log.ErrorEntries.Single().DestinationText.Should().BeNull("it failed before any output saw it");

        TestFileFactory.CreateTestImages(input, "fine.jpg");
        Run(session);
        log.Failed.Should().Be(1);
        log.Succeeded.Should().Be(1);
        log.IsOutputTabSelected.Should().BeTrue("something was delivered, and the user did not ask for the Errors tab");
    }

    [AvaloniaFact]
    public void A_tab_picked_during_the_run_stays()
    {
        using var gate = new RunGate();
        using var session = VisualSession.Open(_output, loggerProvider: gate);
        MainWindowViewModel vm = session.ViewModel;
        LoadBroken(session);

        gate.Arm();
        vm.RunCommand.Execute(null);
        session.RenderUntil(() => gate.IsHolding, "the run held in progress");
        vm.ExecutionLog.SelectTabCommand.Execute("2");
        gate.Release();
        session.RenderUntil(() => !vm.ExecutionLog.IsRunning, RunDeadline, "the run ended");

        vm.ExecutionLog.Failed.Should().Be(1);
        vm.ExecutionLog.IsWarningsTabSelected.Should().BeTrue();
    }

    private static void Preview(VisualSession session)
    {
        session.ViewModel.DryRunCommand.Execute(null);
        session.RenderUntil(() => !session.ViewModel.ExecutionLog.IsRunning && session.ViewModel.ExecutionLog.Summary is not null, RunDeadline, "the dry run ended");
        session.Pump();
    }

    private static void Run(VisualSession session)
    {
        session.ViewModel.RunCommand.Execute(null);
        session.RenderUntil(() => !session.ViewModel.ExecutionLog.IsRunning && session.ViewModel.ExecutionLog.Summary is not null, RunDeadline, "the run ended");
    }

    private static void LoadCopy(VisualSession session, string file)
    {
        session.Temp.CreateFiles(Path.Combine("in", file));
        Load(session, PipelineBuilder.New()
            .AddSource("FolderInput", new { path = Path.Combine(session.Temp.Path, "in") })
            .AddOutput("FolderOutput", new { path = session.Temp.OutputPath, mode = "copy" })
            .Build());
    }

    // One file that is no picture, on its way through a node that opens pictures. Returns the input folder.
    private static string LoadBroken(VisualSession session)
    {
        string input = Path.Combine(session.Temp.Path, "in");
        Directory.CreateDirectory(input);
        File.WriteAllText(Path.Combine(input, "broken.jpg"), "not a picture");
        Load(session, PipelineBuilder.New()
            .AddSource("FolderInput", new { path = input })
            .AddTransform("ImageResize", new { width = 32 })
            .AddOutput("FolderOutput", new { path = session.Temp.OutputPath, mode = "copy" })
            .Build());
        return input;
    }

    private static void Load(VisualSession session, PipelineGraph graph) =>
        session.ViewModel.Editor.LoadGraph(graph, session.ViewModel.Registry).Should().Be(0);

    private List<Row> RowsOf(ExecutionLogViewModel log)
    {
        var rows = log.Entries.Concat(log.ErrorEntries).Concat(log.WarningEntries)
            .Select(entry => new Row(entry.StatusText, entry.SourceText, entry.DestinationText, entry.Reason, entry.Marker))
            .ToList();
        rows.ForEach(row => _output.WriteLine(row.ToString()));
        _output.WriteLine($"summary='{log.Summary}'");
        return rows;
    }

    private sealed record Row(string State, string Source, string? Destination, string? Reason, string? Marker);
}
