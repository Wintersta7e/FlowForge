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
using FlowForge.UI.ViewModels;
using FluentAssertions;
using Nodify.Avalonia;
using Xunit.Abstractions;

namespace FlowForge.Tests.Visual;

/// <summary>
/// The canvas shows the whole pipeline when it is first seen, and after that the view is the user's.
/// </summary>
[Collection(VisualCollection.Name)]
public sealed class CanvasFitTests
{
    private readonly ITestOutputHelper _output;

    public CanvasFitTests(ITestOutputHelper output) => _output = output;

    public static TheoryData<string, int, int> TemplatesAndSizes()
    {
        var rows = new TheoryData<string, int, int>();
        foreach (PipelineTemplate template in PipelineTemplateLibrary.Templates)
        {
            rows.Add(template.Id, 1400, 820);
            rows.Add(template.Id, 900, 560);
        }

        return rows;
    }

    [AvaloniaTheory]
    [MemberData(nameof(TemplatesAndSizes))]
    public void Edit_the_steps_shows_every_station(string templateId, int width, int height)
    {
        using var session = VisualSession.Open(_output, new Size(width, height));
        MainWindowViewModel vm = session.ViewModel;
        int stations = PipelineTemplateLibrary.CreateFromTemplate(templateId).Nodes.Count;
        vm.LoadTemplateCommand.Execute(templateId);
        if (vm.HasPage)
        {
            session.RenderUntil(() => EditSteps(session) is { IsEffectivelyVisible: true, Bounds.Width: > 0 }, "the page");
            session.Click(EditSteps(session)!);
        }

        session.RenderUntil(() => session.Stations().Count == stations && session.StationsInsideCanvas(), "every station inside the canvas");
        if (width == 900 && string.Equals(templateId, "photo-versions", StringComparison.Ordinal))
        {
            using WriteableBitmap frame = session.Capture(VisualFrames.MinJobPageSteps);
        }

        Button back = session.ById<Button>("BackToPage");
        Rect covered = back.IsEffectivelyVisible ? InWindow(session, back) : default;
        List<Rect> places = session.Stations().ConvertAll(station => InWindow(session, station));
        _output.WriteLine($"[fit] {templateId} {width}x{height}: page={vm.HasPage} stations checked={places.Count}/{stations} zoom={session.Canvas().ViewportZoom:0.###} canvas={InWindow(session, session.Canvas())} back={covered} at={string.Join(" ", places)}");
        places.Should().HaveCount(stations);
        places.Should().NotContain(place => place.Intersects(covered), "the way back stands on no station");
    }

    [AvaloniaTheory]
    [InlineData("pan")]
    [InlineData("zoom")]
    public void The_view_the_user_chose_stays(string way)
    {
        using var session = VisualSession.Open(_output);
        MainWindowViewModel vm = session.ViewModel;
        vm.LoadTemplateCommand.Execute("photo-versions");
        vm.EditStepsCommand.Execute(null);
        session.RenderUntil(() => session.Stations().Count == 7 && session.StationsInsideCanvas(), "every station inside the canvas");
        (Point, double) fitted = View(session);
        MoveView(session, way);
        (Point, double) chosen = View(session);
        chosen.Should().NotBe(fitted);

        vm.BackToPageCommand.Execute(null);
        session.Pump();
        vm.EditStepsCommand.Execute(null);
        session.Pump();
        View(session).Should().Be(chosen, "coming back from the page");

        vm.Editor.AddNode("Sort", new Point(4000, 4000), vm.Registry);
        session.Pump();
        vm.UndoCommand.Execute(null);
        session.Pump();
        View(session).Should().Be(chosen, "after an edit and its undo");
    }

    // A pipeline without a page opens on the canvas itself, far from where the view was left.
    [AvaloniaTheory]
    [InlineData(1400, 820)]
    [InlineData(900, 560)]
    public async Task A_file_opened_on_the_canvas_is_fitted_once(int width, int height)
    {
        using var session = VisualSession.Open(_output, new Size(width, height));
        MainWindowViewModel vm = session.ViewModel;
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = "in" })
            .AddTransform("Sort", new { field = "filename" })
            .AddOutput("FolderOutput", new { path = "out" })
            .Build();
        for (int i = 0; i < graph.Nodes.Count; i++)
        {
            graph.Nodes[i].Position = new CanvasPosition(3000 + (i * 500), 2000 + (i * 300));
        }

        string path = Path.Combine(session.Temp.Path, "far.ffpipe");
        await PipelineSerializer.SaveAsync(graph, path);
        await vm.OpenRecentCommand.ExecuteAsync(path);

        session.RenderUntil(() => session.Stations().Count == 3 && session.StationsInsideCanvas(), "every station inside the canvas");
        vm.IsDirty.Should().BeFalse("the view is not part of the pipeline");
        MoveView(session, "pan");
        (Point, double) chosen = View(session);
        vm.Editor.Nodes[0].IsSelected = true;
        await vm.DryRunCommand.ExecuteAsync(null);
        session.Pump();
        View(session).Should().Be(chosen);
    }

    private static void MoveView(VisualSession session, string way)
    {
        if (string.Equals(way, "pan", StringComparison.Ordinal))
        {
            session.Drag(session.OpenCanvasPoint(), new Vector(90, 60), MouseButton.Right);
        }
        else
        {
            session.Window.MouseWheel(session.OpenCanvasPoint(), new Vector(0, 1), RawInputModifiers.None);
        }

        session.Pump();
    }

    private static (Point Location, double Zoom) View(VisualSession session)
    {
        NodifyEditor canvas = session.Canvas();
        return (canvas.ViewportLocation, canvas.ViewportZoom);
    }

    private static Button? EditSteps(VisualSession session) =>
        session.Window.GetVisualDescendants().OfType<Button>().SingleOrDefault(button => button.Content is "Edit the steps");

    private static Rect InWindow(VisualSession session, Control control) => new(
        control.TranslatePoint(default, session.Window)!.Value,
        control.TranslatePoint(new Point(control.Bounds.Width, control.Bounds.Height), session.Window)!.Value);
}
