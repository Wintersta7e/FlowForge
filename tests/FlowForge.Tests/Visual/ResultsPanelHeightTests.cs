using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using FlowForge.Tests.Helpers;
using FlowForge.UI.ViewModels;
using FlowForge.UI.Views;
using FluentAssertions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Visual;

/// <summary>How much of the window the results panel takes, its splitter included: more once there are results to read.</summary>
[Collection(VisualCollection.Name)]
public sealed class ResultsPanelHeightTests
{
    private const int Idle = 164;
    private const int WithResults = 278;

    private readonly ITestOutputHelper _output;

    public ResultsPanelHeightTests(ITestOutputHelper output) => _output = output;

    [AvaloniaTheory]
    [InlineData(1400, 820, WithResults)]
    [InlineData(900, 560, 190)]
    public void The_panel_grows_when_a_dry_run_ends_and_both_buttons_stay_in_sight(int width, int height, int expected)
    {
        using var session = VisualSession.Open(_output, new Size(width, height));
        PanelHeight(session).Should().Be(Idle);
        OpenAnsweredPage(session);
        PanelHeight(session).Should().Be(Idle, "a page alone has no results");

        DryRun(session);

        PanelHeight(session).Should().Be(expected);
        PixelRect pane = session.BoundsInWindow(session.Window.GetVisualDescendants().OfType<JobPageView>().Single());
        foreach (string id in new[] { "PageDryRun", "PageIgnite" })
        {
            pane.Contains(session.BoundsInWindow(session.ById<Button>(id))).Should().BeTrue("{0} is the next thing to press", id);
        }

        ScrollViewer questions = session.ById<Grid>("JobPage").FindAncestorOfType<ScrollViewer>()!;
        PixelRect inSight = session.BoundsInWindow(questions);
        foreach (string label in new[] { "From", "To" })
        {
            TextBox box = questions.GetVisualDescendants().OfType<TextBox>()
                .Single(candidate => candidate.IsEffectivelyVisible && string.Equals(AutomationProperties.GetName(candidate), label, StringComparison.Ordinal));
            _output.WriteLine($"[panel] {label}={session.BoundsInWindow(box)} questions={inSight} page={pane}");
            inSight.Contains(session.BoundsInWindow(box)).Should().BeTrue("{0} says which photos the results are about", label);
        }

        if (width == 900)
        {
            using WriteableBitmap frame = session.Capture(VisualFrames.MinJobPageResults);
        }

        session.ViewModel.NewCommand.Execute(null);
        session.Pump();
        PanelHeight(session).Should().Be(Idle, "the results went with their pipeline");
    }

    [AvaloniaFact]
    public void A_panel_that_grew_by_itself_follows_the_window()
    {
        using var session = VisualSession.Open(_output);
        OpenAnsweredPage(session);
        DryRun(session);

        foreach ((int height, int expected) in new[] { (560, 190), (700, 238), (820, WithResults), (1200, WithResults) })
        {
            session.Window.Height = height;
            session.Pump();
            PanelHeight(session).Should().Be(expected, "the window is {0} high", height);
        }
    }

    [AvaloniaFact]
    public void A_height_the_user_set_stays()
    {
        using var session = VisualSession.Open(_output);
        OpenAnsweredPage(session);
        GridSplitter splitter = session.Window.GetVisualDescendants().OfType<GridSplitter>().Single();
        session.Drag(session.CentreOf(splitter), new Vector(0, 40), MouseButton.Left);
        int chosen = PanelHeight(session);
        chosen.Should().BeLessThan(Idle);

        DryRun(session);
        PanelHeight(session).Should().Be(chosen);

        session.Window.Height = 600;
        session.Pump();
        PanelHeight(session).Should().Be(chosen);

        session.ViewModel.NewCommand.Execute(null);
        session.Pump();
        PanelHeight(session).Should().Be(chosen);
    }

    [AvaloniaFact]
    public void Results_on_the_canvas_leave_the_height_as_it_is()
    {
        using var session = VisualSession.Open(_output);
        OpenAnsweredPage(session);
        session.ViewModel.EditStepsCommand.Execute(null);

        DryRun(session);

        PanelHeight(session).Should().Be(Idle);
    }

    private static void OpenAnsweredPage(VisualSession session)
    {
        string input = Path.Combine(session.Temp.Path, "photos");
        PreviewPipelineRows.CreateFixture(input);
        session.ViewModel.LoadTemplateCommand.Execute("photo-versions");
        session.RenderUntil(() => session.ViewModel.IsPageOpen, "the page");
        IReadOnlyList<PageQuestionViewModel> questions = session.ViewModel.JobPage.Questions;
        questions.Single(question => question.Label is "From").Text = input;
        questions.Single(question => question.Label is "To").Text = session.Temp.OutputPath;
        session.Pump();
    }

    private static void DryRun(VisualSession session)
    {
        session.ViewModel.DryRunCommand.Execute(null);
        session.RenderUntil(
            () => session.ViewModel.ExecutionLog.IsPreviewShown && !session.ViewModel.ExecutionLog.IsRunning,
            TimeSpan.FromSeconds(60),
            "the dry run ended");
    }

    // From the top of the splitter to the bottom of the window.
    private int PanelHeight(VisualSession session)
    {
        session.Window.UpdateLayout();
        PixelRect splitter = session.BoundsInWindow(session.Window.GetVisualDescendants().OfType<GridSplitter>().Single());
        int height = (int)session.Window.ClientSize.Height - splitter.Y;
        _output.WriteLine($"[panel] height={height} splitter={splitter}");
        return height;
    }
}
