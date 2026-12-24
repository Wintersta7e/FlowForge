using System.Collections.Concurrent;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using FlowForge.Core.Imaging;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FlowForge.UI.UndoRedo.Commands;
using FlowForge.UI.ViewModels;
using FlowForge.UI.Views;
using FluentAssertions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Visual;

/// <summary>
/// The button that repeats a dry run with the dates the photos were taken: when it is there, when it goes, and what it
/// shows. Of the three photos one has no date; every file was last changed on 2026-01-05, which a plain dry run uses.
/// </summary>
[Collection(VisualCollection.Name)]
public sealed class ReadDatesTests
{
    private const string PlainSummary = "Dry run: 3 photos, 3 files would be written, dates taken not read, 3 names decided at the run";

    private static readonly Size Smallest = new(900, 560);
    private static readonly TimeSpan RunDeadline = TimeSpan.FromSeconds(60);

    private readonly ITestOutputHelper _output;
    private readonly ConcurrentQueue<string> _opened = new();

    public ReadDatesTests(ITestOutputHelper output) => _output = output;

    [AvaloniaTheory]
    [InlineData(true, VisualFrames.MinReadDatesPage)]
    [InlineData(false, VisualFrames.MinReadDates)]
    public void Everything_of_it_is_in_sight_in_the_smallest_window(bool onPage, string frameId)
    {
        using VisualSession session = Open(onPage, Smallest);
        IsOffered(session).Should().BeFalse("nothing was tried yet");

        DryRun(session);

        IsOffered(session).Should().BeTrue();
        using WriteableBitmap frame = session.Capture(frameId);
        Grid strip = session.ById<Grid>("ReadDatesStrip");
        Button button = session.ById<Button>("ReadDates");
        TextBlock note = session.ById<TextBlock>("ReadDatesNote");
        PixelRect panel = session.BoundsInWindow(session.Window.GetVisualDescendants().OfType<ExecutionLogView>().Single());
        foreach (Control part in new Control[] { strip, button, note })
        {
            session.InsideClient(part.Name ?? part.GetType().Name, part).Should().BeTrue();
            panel.Contains(session.BoundsInWindow(part)).Should().BeTrue();
        }

        session.TextCutOffBy(strip, session.BoundsInWindow(strip)).Should().BeEmpty();
        note.TextLayout.Height.Should().BeLessThanOrEqualTo(note.Bounds.Height + 0.5, "every line of the note is shown");
        note.Foreground.Should().BeSameAs(session.ById<TextBlock>("RunSummary").Foreground, "it reads as well as the line above it");
        session.BoundsInWindow(button).Intersects(session.BoundsInWindow(note)).Should().BeFalse();
        session.BoundsInWindow(session.ById<TextBlock>("RunSummary")).Bottom.Should().BeLessThanOrEqualTo(session.BoundsInWindow(strip).Y);

        PixelRect firstRow = session.BoundsInWindow(session.Window.GetVisualDescendants().OfType<Border>().First(border => border.Classes.Contains("resultRow")));
        _output.WriteLine($"[strip] panel={panel} strip={session.BoundsInWindow(strip)} first row={firstRow}");
        firstRow.Y.Should().BeGreaterThanOrEqualTo(session.BoundsInWindow(strip).Bottom);
        panel.Contains(firstRow).Should().BeTrue("the names it is about are in sight");
        if (onPage)
        {
            PixelRect page = session.BoundsInWindow(session.Window.GetVisualDescendants().OfType<JobPageView>().Single());
            page.Contains(session.BoundsInWindow(session.ById<Button>("PageIgnite"))).Should().BeTrue();
        }

        session.Click(button);
        WaitForEnd(session);
        _opened.Should().HaveCount(3, "a click reaches the button");
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void After_it_the_names_are_those_a_run_writes(bool onPage)
    {
        using VisualSession session = Open(onPage);
        ExecutionLogViewModel log = session.ViewModel.ExecutionLog;
        DryRun(session);
        log.Summary.Should().Be(PlainSummary);
        List<string?> guessed = Names(log);
        _opened.Should().BeEmpty("a plain dry run opens no photo");

        ReadDates(session);

        IsOffered(session).Should().BeFalse("the dates are read");
        log.Summary.Should().Be("Dry run: 3 photos, 3 files would be written, 1 without a date taken");
        session.ById<TextBlock>("ConsoleIdleCaption").Text.Should().Be("// dry run finished, nothing was written");
        List<string?> shown = Names(log);
        shown.Should().NotEqual(guessed);
        Directory.Exists(Out(session)).Should().BeFalse();

        session.ViewModel.RunCommand.Execute(null);
        WaitForEnd(session);

        log.Summary.Should().StartWith("Run complete: 3 files, 3 OK, 0 failed, 0 skipped, 1 without a date taken (");
        Names(log).Should().Equal(shown);
        string[] written = Directory.GetFiles(Out(session), "*", SearchOption.AllDirectories);
        written.Select(file => Path.GetRelativePath(Out(session), file)).Should().BeEquivalentTo(
            Path.Combine("2024", "05", "2024-05-06_a.jpg"),
            Path.Combine("2025", "07", "2025-07-08_b.jpg"),
            Path.Combine("2026", "01", "2026-01-05_undated.jpg"));
        shown.Should().OnlyContain(name => written.Any(file => file.EndsWith(name!, StringComparison.Ordinal)));
    }

    [AvaloniaFact]
    public void It_comes_and_goes_with_the_preview_it_is_about()
    {
        using VisualSession session = Open(onPage: false);
        MainWindowViewModel vm = session.ViewModel;
        DryRun(session);
        IsOffered(session).Should().BeTrue();

        PipelineNodeViewModel output = vm.Editor.Nodes[2];
        vm.Editor.UndoRedo.Execute(new MoveNodeCommand(output, output.Location, output.Location + new Vector(40, 0)));
        IsOffered(session).Should().BeTrue("where a station stands changes no name");
        vm.Editor.UndoRedo.Execute(new ChangeConfigCommand(output.Config, "overwrite", default, JsonSerializer.SerializeToElement(true), keyExisted: false, "Change overwrite"));
        IsOffered(session).Should().BeFalse("the preview is out of date");
        vm.Editor.Undo();
        IsOffered(session).Should().BeTrue("the preview is current again");

        ReadDates(session);
        IsOffered(session).Should().BeFalse("the dates are read");
        vm.Editor.UndoRedo.Execute(new ChangeConfigCommand(output.Config, "overwrite", default, JsonSerializer.SerializeToElement(true), keyExisted: false, "Change overwrite"));
        vm.Editor.Undo();
        IsOffered(session).Should().BeFalse("nothing is left to read");

        DryRun(session);
        IsOffered(session).Should().BeTrue("a plain dry run guesses again");
        vm.RunCommand.Execute(null);
        IsOffered(session).Should().BeFalse("a run began");
        WaitForEnd(session);
        IsOffered(session).Should().BeFalse("a run reads the dates by itself");

        DryRun(session);
        vm.NewCommand.Execute(null);
        session.Pump();
        vm.Editor.HasNodes.Should().BeFalse();
        IsOffered(session).Should().BeFalse("the preview went with its pipeline");
    }

    [AvaloniaFact]
    public void Names_without_the_date_taken_have_nothing_to_read()
    {
        using VisualSession session = Open(onPage: false, pattern: "{name}{ext}");

        DryRun(session);

        session.ViewModel.ExecutionLog.Summary.Should().Be("Dry run: 3 photos, 3 files would be written");
        IsOffered(session).Should().BeFalse();
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Reading_goes_by_keyboard_and_stops_without_a_trace(bool onPage)
    {
        using var release = new ManualResetEventSlim();
        using VisualSession session = Open(onPage, open: path =>
        {
            release.Wait(RunDeadline);
            return PhotoDate.Open(path);
        });
        MainWindowViewModel vm = session.ViewModel;
        DryRun(session);
        var before = TreeSnapshot.Take(session.Temp.Path);

        session.Window.GetVisualDescendants().OfType<ToggleButton>().Last(tab => tab.Classes.Contains("outputTab")).Focus(NavigationMethod.Tab);
        session.Press("Tab");
        session.Window.FocusManager!.GetFocusedElement().Should().BeSameAs(session.ById<Button>("ReadDates"), "it follows the tabs");
        session.Press("Enter");
        session.RenderUntil(() => !_opened.IsEmpty, RunDeadline, "a photo about to be opened");

        vm.ExecutionLog.IsRunning.Should().BeTrue();
        vm.Editor.Nodes.Should().OnlyContain(node => node.IsRunning);
        vm.JobPage.IsLocked.Should().BeTrue();
        IsOffered(session).Should().BeFalse("it is at it");
        session.Press("Escape");
        release.Set();
        WaitForEnd(session);

        vm.ExecutionLog.Summary.Should().Be("Execution cancelled.");
        vm.ExecutionLog.IsPreviewShown.Should().BeFalse();
        IsOffered(session).Should().BeFalse("the preview it was about is no longer on show");
        TreeSnapshot.AssertUnchanged(before, TreeSnapshot.Take(session.Temp.Path), _output, "a stopped reading");
        foreach (string photo in Directory.GetFiles(In(session)))
        {
            // Refused while anything still has the photo open.
            using var alone = new FileStream(photo, FileMode.Open, FileAccess.Read, FileShare.None);
        }

        DryRun(session);
        IsOffered(session).Should().BeTrue("a new dry run brings it back");
        ReadDates(session);
        vm.ExecutionLog.Summary.Should().Contain("1 without a date taken");
    }

    [AvaloniaFact]
    public void It_is_refused_while_another_run_is_going()
    {
        using var gate = new RunGate();
        using VisualSession session = Open(onPage: false, gate: gate);
        MainWindowViewModel vm = session.ViewModel;
        gate.Arm();
        vm.DryRunCommand.Execute(null);
        session.RenderUntil(() => gate.IsHolding, RunDeadline, "the dry run held in progress");

        vm.ReadDatesCommand.Execute(null);
        session.Pump();
        gate.Release();
        WaitForEnd(session);

        _opened.Should().BeEmpty("the plain dry run went on alone");
        vm.ExecutionLog.Summary.Should().Be(PlainSummary);
        IsOffered(session).Should().BeTrue();
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_reading_that_fails_shows_why_and_offers_nothing(bool folderGone)
    {
        using VisualSession session = Open(onPage: false, open: _ => throw new IOException("The drive is gone."));
        ExecutionLogViewModel log = session.ViewModel.ExecutionLog;
        DryRun(session);
        if (folderGone)
        {
            Directory.Delete(In(session), recursive: true);
        }

        ReadDates(session);

        log.IsErrorsTabSelected.Should().BeTrue();
        log.ErrorEntries.Should().HaveCount(folderGone ? 1 : 3);
        _opened.Should().HaveCount(folderGone ? 0 : 3);
        IsOffered(session).Should().BeFalse();
    }

    // The page's file is opened the way a user opens it; without the page the same pipeline shows its canvas.
    private VisualSession Open(bool onPage, Size? window = null, string pattern = "{taken:yyyy/MM}/{taken:yyyy-MM-dd}_{name}{ext}", RunGate? gate = null, Func<string, Stream>? open = null)
    {
        var session = VisualSession.Open(_output, window, gate, openForDates: path =>
        {
            _opened.Enqueue(path);
            return (open ?? PhotoDate.Open)(path);
        });
        Directory.CreateDirectory(In(session));
        DatedPhoto.Jpeg(Path.Combine(In(session), "a.jpg"), "2024:05:06 07:08:09");
        DatedPhoto.Jpeg(Path.Combine(In(session), "b.jpg"), "2025:07:08 09:10:11");
        DatedPhoto.Jpeg(Path.Combine(In(session), "undated.jpg"));
        foreach (string photo in Directory.GetFiles(In(session)))
        {
            File.SetLastWriteTime(photo, new DateTime(2026, 1, 5, 12, 0, 0, DateTimeKind.Local));
        }

        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = In(session) })
            .AddTransform("RenamePattern", new { pattern })
            .AddOutput("FolderOutput", new { path = Out(session), mode = "copy" })
            .Build();
        if (onPage)
        {
            graph.Page = new PipelinePage(
                "Photos by date",
                "Copies every photo into folders by the date it was taken.",
                [
                    new PageQuestion("From", null, [new(graph.Nodes[0].Id, "path")]),
                    new PageQuestion("To", null, [new(graph.Nodes[2].Id, "path")]),
                    new PageQuestion("Folders and names", null, [new(graph.Nodes[1].Id, "pattern")]),
                ]);
        }

        string file = Path.Combine(session.Temp.Path, "dated.ffpipe");
        PipelineSerializer.SaveAsync(graph, file).GetAwaiter().GetResult();
        session.Dialogs.OpenFileResult = file;
        session.ViewModel.OpenCommand.Execute(null);
        session.RenderUntil(() => session.ViewModel.Editor.Nodes.Count == 3 && session.ViewModel.IsPageOpen == onPage, "the pipeline opened");
        return session;
    }

    private static string In(VisualSession session) => Path.Combine(session.Temp.Path, "in");

    private static string Out(VisualSession session) => Path.Combine(session.Temp.Path, "dated");

    private static void DryRun(VisualSession session)
    {
        session.ViewModel.DryRunCommand.Execute(null);
        WaitForEnd(session);
        session.ViewModel.ExecutionLog.IsPreviewShown.Should().BeTrue();
    }

    private static void ReadDates(VisualSession session)
    {
        session.ViewModel.ReadDatesCommand.Execute(null);
        WaitForEnd(session);
    }

    private static void WaitForEnd(VisualSession session)
    {
        session.RenderUntil(() => !session.ViewModel.ExecutionLog.IsRunning, RunDeadline, "the run ended");
        session.Pump();
    }

    private static bool IsOffered(VisualSession session)
    {
        session.Pump();
        return session.ById<Button>("ReadDates").IsEffectivelyVisible;
    }

    private static List<string?> Names(ExecutionLogViewModel log) => [.. log.Entries.Select(entry => entry.DestinationText).Order(StringComparer.Ordinal)];
}
