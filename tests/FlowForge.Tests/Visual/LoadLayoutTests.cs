using Avalonia.Headless.XUnit;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Visual;

/// <summary>Where the stations stand when a file or a template opens, and that opening one never marks it as changed.</summary>
[Collection(VisualCollection.Name)]
public sealed class LoadLayoutTests
{
    private readonly ITestOutputHelper _output;

    public LoadLayoutTests(ITestOutputHelper output) => _output = output;

    [AvaloniaFact]
    public async Task Stacked_file_is_laid_out_on_open_and_stays_clean()
    {
        using var session = VisualSession.Open(_output);
        string path = await SaveAsync(session, new CanvasPosition(), new CanvasPosition(), new CanvasPosition());

        await session.ViewModel.OpenCommand.ExecuteAsync(null);
        CheckLaidOut("open");
        session.RenderUntil(() => session.Stations().Count == 3, "three stations shown");
        session.Capture(VisualFrames.StackedFileLaidOut);

        session.ViewModel.NewCommand.Execute(null);
        await session.ViewModel.OpenRecentCommand.ExecuteAsync(path);
        CheckLaidOut("open-recent");

        void CheckLaidOut(string entry)
        {
            var places = session.ViewModel.Editor.Nodes.Select(n => n.Location).ToList();
            _output.WriteLine($"[layout] entry={entry} positions={string.Join(' ', places)} dirty={session.ViewModel.IsDirty}");
            places.Should().HaveCount(3).And.OnlyHaveUniqueItems();
            places.Select(p => p.Y).Distinct().Should().ContainSingle("they stand in a row");
            session.ViewModel.Editor.BuildGraph().Nodes.Select(n => n.Position).Should().OnlyHaveUniqueItems();
            session.ViewModel.IsDirty.Should().BeFalse("opening a file changes nothing the user did");
            session.ViewModel.Editor.UndoRedo.CanUndo.Should().BeFalse();
        }
    }

    [AvaloniaFact]
    public async Task File_with_places_of_its_own_keeps_them()
    {
        using var session = VisualSession.Open(_output);
        CanvasPosition[] places = [new(10, 20), new(10, 20), new(600, 60)];
        await SaveAsync(session, places);

        await session.ViewModel.OpenCommand.ExecuteAsync(null);

        session.ViewModel.Editor.BuildGraph().Nodes.Select(n => n.Position).Should().Equal(places, "one station elsewhere means someone placed them");
    }

    [AvaloniaFact]
    public void Template_with_branches_keeps_its_own_places()
    {
        using var session = VisualSession.Open(_output);
        session.LoadTemplate("photo-versions");

        var places = session.ViewModel.Editor.Nodes.Select(n => (n.TypeKey, n.Location.X, n.Location.Y)).ToList();
        places.Should().Equal(
            ("FolderInput", 100, 190),
            ("FolderOutput", 1000, 100),
            ("ImageResize", 400, 280),
            ("ImageCompress", 700, 280),
            ("FolderOutput", 1000, 280),
            ("ImageResize", 400, 460),
            ("FolderOutput", 1000, 460));

        session.ViewModel.Editor.RequestFitToScreen();
        session.RenderUntil(session.StationsInsideCanvas, "every station inside the canvas");
        session.Capture(VisualFrames.VersionsTemplate);
    }

    // A real open through the window for each broken page: the file is there, on the canvas, and clean.
    [AvaloniaFact]
    public async Task File_with_a_broken_page_opens_on_the_canvas()
    {
        using var session = VisualSession.Open(_output);
        string path = Path.Combine(session.Temp.Path, "page.ffpipe");
        session.Dialogs.OpenFileResult = path;
        foreach ((string name, string page) in PageShapes.Broken)
        {
            await File.WriteAllTextAsync(path, PageShapes.File(page));
            await session.ViewModel.NewCommand.ExecuteAsync(null);
            await session.ViewModel.OpenCommand.ExecuteAsync(null);

            session.ViewModel.Editor.Nodes.Should().HaveCount(3, "{0}: {1}", name, session.ViewModel.ExecutionLog.Summary);
            session.ViewModel.Editor.Page.Should().BeNull(name);
            session.ViewModel.IsDirty.Should().BeFalse(name);
        }

        _output.WriteLine($"[page] broken shapes opened in the app={PageShapes.Broken.Count}");
    }

    private static async Task<string> SaveAsync(VisualSession session, params CanvasPosition[] places)
    {
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = "in" })
            .AddTransform("RenamePattern", new { pattern = "{name}{ext}" })
            .AddOutput("FolderOutput", new { path = "out" })
            .Build();
        for (int i = 0; i < places.Length; i++)
        {
            graph.Nodes[i].Position = places[i];
        }

        string path = Path.Combine(session.Temp.Path, "stacked.ffpipe");
        await PipelineSerializer.SaveAsync(graph, path);
        session.Dialogs.OpenFileResult = path;
        return path;
    }
}
