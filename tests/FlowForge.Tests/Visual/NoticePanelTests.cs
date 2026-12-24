using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FlowForge.UI.Services;
using FlowForge.UI.ViewModels;
using FlowForge.UI.Views;
using FluentAssertions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Visual;

/// <summary>A file an older version saved says what works differently now, before any run, until it is dismissed.</summary>
[Collection(VisualCollection.Name)]
public sealed class NoticePanelTests
{
    // Two more steps, connected to nothing: one shares its change with the Resize step, and the loose ends are a change of their own.
    private const string MoreSteps = """
        , { "id": "0e000000-0000-0000-0000-000000000004", "typeKey": "ImageConvert", "position": { "x": 300, "y": 220 }, "config": { "format": "tiff" } },
          { "id": "0e000000-0000-0000-0000-000000000005", "typeKey": "ImageResize", "position": { "x": 600, "y": 220 }, "config": { "width": 40, "height": 40, "dpi": 72 } }
        """;

    private static readonly TimeSpan RunDeadline = TimeSpan.FromSeconds(60);

    private readonly ITestOutputHelper _output;

    public NoticePanelTests(ITestOutputHelper output) => _output = output;

    [AvaloniaTheory]
    [InlineData("Open", false)]
    [InlineData("Open", true)]
    [InlineData("Open recent", false)]
    [InlineData("Open recent", true)]
    public async Task Old_file_says_what_changed_until_dismissed_and_again_when_reopened(string command, bool withPage)
    {
        using var session = VisualSession.Open(_output);
        MainWindowViewModel vm = session.ViewModel;
        string path = await WriteAsync(session, "old", "1.0", withPage);
        string before = await File.ReadAllTextAsync(path);

        await OpenAsync(session, command, path);

        vm.IsPageOpen.Should().Be(withPage);
        ShouldShowNotices(session);
        PixelRect panel = session.BoundsInWindow(Panel(session));
        Control below = withPage ? session.Window.GetVisualDescendants().OfType<JobPageView>().Single() : session.Canvas();
        panel.Bottom.Should().BeLessThanOrEqualTo(session.BoundsInWindow(below).Y, "it stands above what it is about and covers none of it");
        if (string.Equals(command, "Open", StringComparison.Ordinal))
        {
            if (!withPage)
            {
                session.RenderUntil(session.StationsInsideCanvas, "every station inside the canvas");
            }

            session.Capture(withPage ? VisualFrames.OldFileNoticesPage : VisualFrames.OldFileNotices).Dispose();
        }

        session.Click(session.ById<Button>("DismissNotices"));
        session.Pump();
        Panel(session).IsEffectivelyVisible.Should().BeFalse();
        vm.IsDirty.Should().BeTrue("reading the notices saves nothing");

        await OpenAsync(session, command, path);
        ShouldShowNotices(session);
        (await File.ReadAllTextAsync(path)).Should().Be(before, "opening a file never writes to it");
    }

    [AvaloniaFact]
    public async Task Steps_are_named_as_on_the_canvas_and_equal_sentences_come_once()
    {
        using var session = VisualSession.Open(_output);
        string path = await WriteAsync(session, "old", "1.0", withPage: false);
        IReadOnlyList<CompatNotice> notices = (await PipelineSerializer.LoadAsync(path)).LoadNotices;

        await OpenAsync(session, "Open", path);

        IReadOnlyList<LoadNoticeViewModel> lines = session.ViewModel.LoadNotices;
        foreach (LoadNoticeViewModel line in lines)
        {
            _output.WriteLine($"[notice] {line.Steps}{line.Text}");
        }

        lines.Select(line => line.Text).Should().Equal(notices.Select(notice => notice.Message).Distinct(StringComparer.Ordinal));
        lines.Should().HaveCountLessThan(notices.Count);
        string resize = Title("ImageResize");
        lines.Select(line => line.Steps).Distinct(StringComparer.Ordinal).Should().BeEquivalentTo([$"{Title("ImageConvert")}, {resize}: ", $"{resize}: ", string.Empty]);

        string Title(string typeKey) => session.ViewModel.Editor.Nodes.First(node => string.Equals(node.TypeKey, typeKey, StringComparison.Ordinal)).Title;
    }

    [AvaloniaTheory]
    [InlineData("Open")]
    [InlineData("Open recent")]
    [InlineData("New")]
    [InlineData("Template")]
    public async Task Another_pipeline_takes_the_notices_away_after_asking(string command)
    {
        using var session = VisualSession.Open(_output);
        MainWindowViewModel vm = session.ViewModel;
        string old = await WriteAsync(session, "old", "1.0", withPage: true);
        string current = await WriteAsync(session, "current", KnownVersions.Current, withPage: true);
        await OpenAsync(session, "Open", old);
        IReadOnlyList<LoadNoticeViewModel> notices = vm.LoadNotices;

        session.Dialogs.ConfirmResult = UnsavedChangesChoice.Cancel;
        await ReplaceAsync(session, command, current);
        session.Dialogs.Calls.Should().ContainSingle(call => string.Equals(call, nameof(IDialogService.ConfirmUnsavedChangesAsync), StringComparison.Ordinal));
        session.Dialogs.LastPipelineName.Should().Be("old.ffpipe");
        ShouldStillBeOpen(session, old, notices);

        session.Dialogs.ConfirmResult = UnsavedChangesChoice.Discard;
        await ReplaceAsync(session, command, current);
        session.Pump();
        vm.CurrentFilePath.Should().NotBe(old);
        vm.LoadNotices.Should().BeEmpty();
        Panel(session).IsEffectivelyVisible.Should().BeFalse();
        vm.IsDirty.Should().Be(string.Equals(command, "Template", StringComparison.Ordinal), "a current file and an empty pipeline have nothing to save");
    }

    [AvaloniaFact]
    public async Task Old_file_counts_as_changed_until_it_is_saved()
    {
        using var session = VisualSession.Open(_output);
        MainWindowViewModel vm = session.ViewModel;
        string path = await WriteAsync(session, "old", "1.0", withPage: false);
        await OpenAsync(session, "Open", path);

        vm.IsDirty.Should().BeTrue();
        vm.DocumentName.Should().Be("old.ffpipe");
        vm.Title.Should().Be("FlowForge - old *");
        vm.Editor.AddNode("Filter", default, vm.Registry);
        vm.UndoCommand.Execute(null);
        vm.IsDirty.Should().BeTrue("undoing an edit does not save the file");
        session.Dialogs.ConfirmResult = UnsavedChangesChoice.Cancel;
        (await vm.ConfirmCloseAsync()).Should().BeFalse("closing the window asks first");

        await vm.SaveCommand.ExecuteAsync(null);
        vm.IsDirty.Should().BeFalse();
        vm.DocumentName.Should().Be("old.ffpipe");

        int asked = session.Dialogs.Calls.Count;
        await OpenAsync(session, "Open recent", path);
        session.Pump();
        session.Dialogs.Calls.Should().HaveCount(asked, "there is nothing left to ask about");
        vm.LoadNotices.Should().BeEmpty();
        Panel(session).IsEffectivelyVisible.Should().BeFalse();
        vm.IsDirty.Should().BeFalse();
    }

    [AvaloniaTheory]
    [InlineData("no JSON")]
    [InlineData("an unknown step")]
    [InlineData("no such file")]
    public async Task Failed_open_leaves_the_file_and_its_notices(string trouble)
    {
        using var session = VisualSession.Open(_output);
        string old = await WriteAsync(session, "old", "1.0", withPage: true);
        string bad = Path.Combine(session.Temp.Path, "bad.ffpipe");
        if (!string.Equals(trouble, "no such file", StringComparison.Ordinal))
        {
            string good = PageShapes.File(page: null);
            await File.WriteAllTextAsync(bad, string.Equals(trouble, "no JSON", StringComparison.Ordinal) ? good[..40] : good.Replace("ImageResize", "ImageMelt", StringComparison.Ordinal));
        }

        await OpenAsync(session, "Open", old);
        IReadOnlyList<LoadNoticeViewModel> notices = session.ViewModel.LoadNotices;
        foreach (string command in new[] { "Open", "Open recent" })
        {
            await OpenAsync(session, command, bad);
            _output.WriteLine($"[notice] {trouble}: {session.ViewModel.ExecutionLog.Summary}");
            session.ViewModel.ExecutionLog.Summary.Should().NotBeNull();
            ShouldStillBeOpen(session, old, notices);
        }
    }

    [AvaloniaFact]
    public async Task Open_refused_after_reading_leaves_the_file_and_its_notices()
    {
        using var gate = new RunGate();
        using var session = VisualSession.Open(_output, loggerProvider: gate);
        MainWindowViewModel vm = session.ViewModel;
        string old = await WriteAsync(session, "old", "1.0", withPage: true);
        await RunnableAsync(session, old);
        string other = await WriteAsync(session, "other", "1.0", withPage: false);
        await OpenAsync(session, "Open", old);
        IReadOnlyList<LoadNoticeViewModel> notices = vm.LoadNotices;
        PipelineGraph read = await PipelineSerializer.LoadAsync(other);
        var file = new TaskCompletionSource<PipelineGraph>();
        vm.ReadFileAsync = _ => file.Task;

        Task waiting = OpenAsync(session, "Open", other);
        gate.Arm();
        vm.RunCommand.Execute(null);
        session.RenderUntil(() => gate.IsHolding, RunDeadline, "the run held in progress");
        file.SetResult(read);
        session.RenderUntil(() => waiting.IsCompleted, "the command ended");
        await waiting;

        vm.ExecutionLog.Refusal.Should().Contain("has to wait: a run is going");
        ShouldStillBeOpen(session, old, notices);
        gate.Release();
        session.RenderUntil(() => !vm.ExecutionLog.IsRunning, RunDeadline, "the run ended");
        ShouldStillBeOpen(session, old, notices);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Smallest_window_keeps_every_button_of_the_page_in_reach(bool withResults)
    {
        using var session = VisualSession.Open(_output, new Size(900, 560));
        MainWindowViewModel vm = session.ViewModel;
        string path = await WriteAsync(session, "old", "1.0", withPage: true);
        if (withResults)
        {
            await RunnableAsync(session, path);
        }

        await OpenAsync(session, "Open", path);
        if (withResults)
        {
            vm.DryRunCommand.Execute(null);
            session.RenderUntil(() => vm.ExecutionLog.IsPreviewShown && !vm.ExecutionLog.IsRunning, RunDeadline, "the dry run ended");
            session.Pump();
        }

        ShouldShowNotices(session);
        if (withResults)
        {
            session.Capture(VisualFrames.MinOldFileNotices).Dispose();
        }

        JobPageView page = session.Window.GetVisualDescendants().OfType<JobPageView>().Single();
        PixelRect pane = session.BoundsInWindow(page);
        pane.Height.Should().BeGreaterThan(session.BoundsInWindow(Panel(session)).Height, "the page keeps more of the window than the notices");
        var buttons = page.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible && button.TemplatedParent is null).ToList();
        _output.WriteLine($"[notice] page={pane} buttons={buttons.Count}");
        buttons.Should().HaveCountGreaterThanOrEqualTo(5, "the way to the steps, two folders to choose, and two ways to run");
        foreach (Button button in buttons)
        {
            button.BringIntoView();
            session.Pump();
            PixelRect bounds = session.BoundsInWindow(button);
            pane.Contains(bounds).Should().BeTrue("{0} at {1} can be reached in {2}", button.Command, bounds, pane);
            session.Window.GetVisualAt(session.CentreOf(button))!.GetSelfAndVisualAncestors().Should().Contain(button, "nothing covers it");
        }
    }

    private static Border Panel(VisualSession session) => session.ById<Border>("LoadNotices");

    // Each line is laid out in full, and the list scrolls to the last one.
    private void ShouldShowNotices(VisualSession session)
    {
        Border panel = Panel(session);

        // A panel shown again keeps its old height, and an empty list, until the next layout: wait for the lines themselves.
        session.RenderUntil(
            () => panel.IsEffectivelyVisible && Lines().Count(line => line.IsArrangeValid && line.Bounds.Height > 0) == session.ViewModel.LoadNotices.Count,
            "a line for each notice");
        session.InsideClient("notices", panel).Should().BeTrue();
        session.InsideClient("Got it", session.ById<Button>("DismissNotices")).Should().BeTrue();
        session.TextCutOffBy(panel, session.BoundsInWindow(panel)).Should().BeEmpty();
        ScrollViewer list = panel.GetVisualDescendants().OfType<ScrollViewer>().Single();
        var lines = Lines().ToList();
        lines.Should().HaveSameCount(session.ViewModel.LoadNotices).And.NotBeEmpty();
        lines.Select(line => line.Inlines!.Text).Should().Equal(session.ViewModel.LoadNotices.Select(notice => notice.Steps + notice.Text));
        lines[^1].BringIntoView();
        session.Window.UpdateLayout();
        PixelRect last = session.BoundsInWindow(lines[^1]);
        _output.WriteLine($"[notice] lines={lines.Count} list={session.BoundsInWindow(list)} extent={list.Extent.Height} last={last}");
        last.Bottom.Should().BeLessThanOrEqualTo(session.BoundsInWindow(list).Bottom, "the last line can be read");
        list.ScrollToHome();
        session.Pump();
        session.ViewModel.ExecutionLog.IsRunning.Should().BeFalse("no run is needed to see them");

        IEnumerable<TextBlock> Lines() => panel.GetVisualDescendants().OfType<ItemsControl>().SelectMany(items => items.GetVisualDescendants().OfType<TextBlock>());
    }

    private static void ShouldStillBeOpen(VisualSession session, string path, IReadOnlyList<LoadNoticeViewModel> notices)
    {
        MainWindowViewModel vm = session.ViewModel;
        session.Pump();
        vm.CurrentFilePath.Should().Be(path);
        vm.LoadNotices.Should().BeSameAs(notices);
        Panel(session).IsEffectivelyVisible.Should().BeTrue();
        vm.IsPageOpen.Should().BeTrue();
        vm.Editor.Nodes.Should().HaveCount(5);
        vm.Editor.Connections.Should().NotBeEmpty();
        vm.IsDirty.Should().BeTrue();
    }

    private static async Task<string> WriteAsync(VisualSession session, string name, string version, bool withPage)
    {
        string path = Path.Combine(session.Temp.Path, name + ".ffpipe");
        string json = PageShapes.File(withPage ? PageShapes.Good : null, MoreSteps).Replace("\"version\": \"2.0\"", $"\"version\": \"{version}\"", StringComparison.Ordinal);
        await File.WriteAllTextAsync(path, json);
        return path;
    }

    // Gives the file folders that exist and connects its loose steps, so that a run accepts it.
    private static async Task RunnableAsync(VisualSession session, string path)
    {
        string input = Directory.CreateDirectory(Path.Combine(session.Temp.Path, "in")).FullName;
        TestFileFactory.CreateTestImage(Path.Combine(input, "a.jpg"), 60, 40);
        PipelineGraph graph = await PipelineSerializer.LoadAsync(path);
        NodeDefinition source = graph.Nodes.Single(node => string.Equals(node.TypeKey, "FolderInput", StringComparison.Ordinal));
        NodeDefinition output = graph.Nodes.Single(node => string.Equals(node.TypeKey, "FolderOutput", StringComparison.Ordinal));
        source.Config["path"] = System.Text.Json.JsonSerializer.SerializeToElement(input);
        output.Config["path"] = System.Text.Json.JsonSerializer.SerializeToElement(session.Temp.OutputPath);
        foreach (NodeDefinition loose in graph.Nodes.Where(node => !graph.Connections.Any(pipe => pipe.FromNode == node.Id || pipe.ToNode == node.Id)).ToList())
        {
            graph.Connections.Add(new Connection { FromNode = source.Id, ToNode = loose.Id });
            graph.Connections.Add(new Connection { FromNode = loose.Id, ToNode = output.Id });
        }

        await PipelineSerializer.SaveAsync(graph, path);
        await File.WriteAllTextAsync(path, (await File.ReadAllTextAsync(path)).Replace("\"version\": \"2.0\"", "\"version\": \"1.0\"", StringComparison.Ordinal));
    }

    private static Task OpenAsync(VisualSession session, string command, string path)
    {
        session.Dialogs.OpenFileResult = path;
        return string.Equals(command, "Open", StringComparison.Ordinal)
            ? session.ViewModel.OpenCommand.ExecuteAsync(null)
            : session.ViewModel.OpenRecentCommand.ExecuteAsync(path);
    }

    private static Task ReplaceAsync(VisualSession session, string command, string path) => command switch
    {
        "New" => session.ViewModel.NewCommand.ExecuteAsync(null),
        "Template" => session.ViewModel.LoadTemplateCommand.ExecuteAsync(VisualSession.WebExportTemplate),
        _ => OpenAsync(session, command, path),
    };
}
