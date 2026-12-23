using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using FlowForge.Tests.Helpers;
using FlowForge.UI.ViewModels;
using FluentAssertions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Visual;

/// <summary>
/// The pictures the README shows: a job's page with its answers, and the shipped photo sample open in the
/// editor and after a real run. Nothing in them may name a folder of the machine that rendered them.
/// </summary>
[Collection(VisualCollection.Name)]
public sealed class PublishedFrameTests
{
    private static readonly string[] Photos = ["garden.jpg", "harbour.jpg", "lake.jpg", "mountain.jpg"];

    private readonly ITestOutputHelper _output;

    public PublishedFrameTests(ITestOutputHelper output) => _output = output;

    [AvaloniaFact]
    [Trait("Category", "PublishedFrame")]
    public void Readme_picture_shows_the_page_of_a_job()
    {
        using var session = VisualSession.Open(_output, new Size(1280, 700));
        session.RenderUntil(() => session.TemplateCards().Count > 0, "the cards");
        session.Click(session.TemplateCards().Single(card => string.Equals(card.Tag as string, "photo-versions", StringComparison.Ordinal)));

        // The page writes folders out in full, so these are named from the root and need not exist.
        string root = Path.GetPathRoot(Path.GetFullPath("photos"))!;
        foreach ((string label, string folder) in new[] { ("From", "photos"), ("To", "export") })
        {
            session.RenderUntil(() => BoxesNamed(session, label).Any(), "the page");
            session.Click(BoxesNamed(session, label).Single());
            session.Window.KeyTextInput(Path.Combine(root, folder, "norway"));
        }

        session.Window.FocusManager!.ClearFocus();
        session.Window.MouseMove(new Point(1, 1));
        session.Pump();
        using WriteableBitmap frame = session.Capture(VisualFrames.ReadmePage);

        AssertNoLocalPath(session);
        session.ShownText(session.Window).Should().Contain(Path.Combine(root, "export", "norway", "thumbs"));
    }

    [AvaloniaFact]
    [Trait("Category", "PublishedFrame")]
    public async Task Readme_picture_shows_the_photo_sample_in_the_editor()
    {
        using var session = VisualSession.Open(_output, new Size(1280, 760));
        EditorViewModel editor = session.ViewModel.Editor;
        await OpenSampleAsync(session);
        PipelineNodeViewModel resize = editor.Nodes.First(n => string.Equals(n.TypeKey, "ImageResize", StringComparison.Ordinal));

        session.Click(session.WaitForStation(resize));
        session.RenderUntil(() => ReferenceEquals(editor.SelectedNode, resize) && session.InspectorReady(), "the web resize shown in the inspector");
        FitStations(session);
        using WriteableBitmap frame = session.Capture(VisualFrames.ReadmeEditor);

        AssertNoLocalPath(session);
        editor.SelectedNode.Should().BeSameAs(resize);
    }

    [AvaloniaFact]
    [Trait("Category", "PublishedFrame")]
    public async Task Readme_picture_shows_the_photo_sample_after_a_run()
    {
        using var session = VisualSession.Open(_output, new Size(1280, 900));
        ExecutionLogViewModel log = session.ViewModel.ExecutionLog;
        string folder = Path.Combine(session.Temp.Path, "photos");
        for (int i = 0; i < Photos.Length; i++)
        {
            TestFileFactory.CreatePhoto(Path.Combine(folder, "input", Photos[i]), 2400, 1600, seed: i + 1);
        }

        await OpenSampleAsync(session);

        // The sample names its folders relative to the working directory. Nothing else runs beside
        // the tests of this collection, so the process may change it for the length of the run.
        string previous = Directory.GetCurrentDirectory();
        Directory.SetCurrentDirectory(folder);
        try
        {
            session.ViewModel.RunCommand.Execute(null);
            session.RenderUntil(() => !log.IsRunning && log.Summary is not null, TimeSpan.FromSeconds(60), "the sample ran");
        }
        finally
        {
            Directory.SetCurrentDirectory(previous);
        }

        // Three results per photo, so the panel needs more room than it starts with.
        GridSplitter splitter = session.Window.GetVisualDescendants().OfType<GridSplitter>().Single();
        session.Drag(session.CentreOf(splitter), new Vector(0, -202), MouseButton.Left);
        FitStations(session);
        using WriteableBitmap frame = session.Capture(VisualFrames.ReadmeRun);

        _output.WriteLine($"summary='{log.Summary}'");
        AssertNoLocalPath(session);
        log.Succeeded.Should().Be(3 * Photos.Length);
        log.Failed.Should().Be(0);
        foreach (string version in new[] { "full", "web", "thumbs" })
        {
            Directory.GetFiles(Path.Combine(folder, "output", version)).Select(f => Path.GetFileName(f))
                .Should().BeEquivalentTo(Photos, "the run writes every photo to {0}", version);
        }
    }

    private static IEnumerable<TextBox> BoxesNamed(VisualSession session, string label) => session.Window.GetVisualDescendants().OfType<TextBox>()
        .Where(box => box.IsEffectivelyVisible && box.Bounds.Width > 0 && string.Equals(AutomationProperties.GetName(box), label, StringComparison.Ordinal));

    private static async Task OpenSampleAsync(VisualSession session)
    {
        EditorViewModel editor = session.ViewModel.Editor;
        await session.ViewModel.OpenRecentCommand.ExecuteAsync(RepoRoot.Combine("samples", "photo-versions.ffpipe"));
        session.ExpandLibraryGroups("Input");

        // The opened file is fitted into view; a click before that would miss its station.
        session.RenderUntil(() => editor.Nodes.Count == 7 && session.Stations().Count == 7 && session.StationsInsideCanvas(), "every station of the sample in view");
        editor.Connections.Should().HaveCount(6);
    }

    // The pointer leaves the stations first: a tooltip would cover one of them.
    private static void FitStations(VisualSession session)
    {
        session.Window.MouseMove(new Point(1, 1));
        session.Pump();
        session.ViewModel.Editor.RequestFitToScreen();
        session.RenderUntil(session.StationsInsideCanvas, "every station fitted on screen");
    }

    private static void AssertNoLocalPath(VisualSession session)
    {
        string[] local = [Path.GetTempPath(), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), RepoRoot.Combine(), "FlowForge_Test"];
        session.ShownText(session.Window)
            .Concat(session.Window.GetVisualDescendants().OfType<TextBox>().Select(box => box.Text ?? string.Empty))
            .Should().NotContain(text => local.Any(part => text.Contains(part, StringComparison.OrdinalIgnoreCase)));
    }
}
