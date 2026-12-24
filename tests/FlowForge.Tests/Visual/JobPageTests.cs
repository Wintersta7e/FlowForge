using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using FlowForge.Core.Pipeline.Templates;
using FlowForge.Tests.Helpers;
using FlowForge.UI.ViewModels;
using FlowForge.UI.Views;
using FluentAssertions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Visual;

[Collection(VisualCollection.Name)]
public sealed class JobPageTests
{
    private const string Versions = "photo-versions";

    private static readonly TimeSpan RunDeadline = TimeSpan.FromSeconds(60);

    private readonly ITestOutputHelper _output;

    public JobPageTests(ITestOutputHelper output) => _output = output;

    public static TheoryData<string, string[]> Cards() => new()
    {
        { Versions, [Path.Combine("full", "holiday.jpg"), Path.Combine("full", "scan.png"), Path.Combine("thumbs", "holiday.jpg"), Path.Combine("thumbs", "scan.png"), Path.Combine("web", "holiday.jpg"), Path.Combine("web", "scan.png")] },
        { "image-web-export", ["holiday.webp", "scan.webp"] },
        { "photo-import-by-date", [Path.Combine("2026", "05", "2026-05-01_10-20-30_dated.jpg")] },
        { "batch-sequential-rename", ["001.jpg", "002.txt", "003.png"] },
    };

    [AvaloniaTheory]
    [MemberData(nameof(Cards))]
    public void From_card_to_files_without_the_canvas(string templateId, string[] expected)
    {
        using var session = VisualSession.Open(_output);
        MainWindowViewModel vm = session.ViewModel;
        string input = Path.Combine(session.Temp.Path, "photos");
        string output = Path.Combine(session.Temp.Path, "export");
        CreateInput(input, dated: string.Equals(templateId, "photo-import-by-date", StringComparison.Ordinal));
        var canvasOpened = new List<bool>();
        session.RenderUntil(() => session.TemplateCards().Count > 0, "the cards");

        session.Click(session.TemplateCards().Single(card => string.Equals(card.Tag as string, templateId, StringComparison.Ordinal)));
        session.RenderUntil(() => vm.IsPageOpen && IsShown(session), "the page");
        vm.PropertyChanged += (_, e) =>
        {
            if (string.Equals(e.PropertyName, nameof(MainWindowViewModel.IsPageOpen), StringComparison.Ordinal))
            {
                canvasOpened.Add(!vm.IsPageOpen);
            }
        };
        Type(session, "From", input);
        Type(session, "To", output);

        session.Click(session.ById<Button>("PageDryRun"));
        session.RenderUntil(() => vm.ExecutionLog.IsPreviewShown && !vm.ExecutionLog.IsRunning, RunDeadline, "the dry run ended");
        Directory.Exists(output).Should().BeFalse("a dry run writes nothing");
        int previewed = vm.ExecutionLog.Entries.Count;
        session.Pump();

        session.Click(session.ById<Button>("PageIgnite"));
        session.RenderUntil(() => vm.ExecutionLog.Summary?.StartsWith("Run complete", StringComparison.Ordinal) == true && !vm.ExecutionLog.IsRunning, RunDeadline, "the run ended");

        string[] written = Directory.GetFiles(output, "*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(output, file)).Order(StringComparer.Ordinal).ToArray();
        _output.WriteLine($"[page] {templateId}: previewed={previewed} written={string.Join(" | ", written)} summary={vm.ExecutionLog.Summary}");
        written.Should().Equal(expected).And.HaveCount(previewed);
        canvasOpened.Should().BeEmpty("the canvas never opens on the way");
    }

    [Fact]
    public void Every_card_is_walked()
    {
        string[] onStartScreen = PipelineTemplateLibrary.Templates.Where(template => template.OnStartScreen).Select(template => template.Id).ToArray();
        _output.WriteLine($"[page] cards={string.Join(", ", onStartScreen)}");
        Cards().Select(row => row[0]).Should().Equal(onStartScreen);
    }

    // The page's button, the toolbar's, and the keys; an empty setting and one that is filled in but refused.
    [AvaloniaTheory]
    [InlineData("page", false)]
    [InlineData("toolbar", false)]
    [InlineData("keys", false)]
    [InlineData("page", true)]
    [InlineData("toolbar", true)]
    [InlineData("keys", true)]
    public void A_refused_run_outlines_and_focuses_the_question(string way, bool filledIn)
    {
        using var session = VisualSession.Open(_output);
        MainWindowViewModel vm = session.ViewModel;
        OpenPage(session, Versions);
        if (filledIn)
        {
            Type(session, "From", session.Temp.Path);
            Type(session, "To", session.Temp.OutputPath);
            Type(session, "Thumbnail size", "0");
        }

        TextBox expected = Box(session, filledIn ? "Thumbnail size" : "From");
        foreach (bool dryRun in new[] { true, false })
        {
            vm.ExecutionLog.Clear();
            session.Window.FocusManager!.ClearFocus();
            Start(session, way, dryRun);
            session.RenderUntil(() => expected.IsFocused, "the question focused");

            vm.IsPageOpen.Should().BeTrue();
            vm.ExecutionLog.IsRunning.Should().BeFalse();
            vm.ExecutionLog.ErrorCount.Should().Be(filledIn ? 1 : 2, "every reason has its row, and one answer is one reason");
            vm.ExecutionLog.SourceCountText.Should().Be("\u2014", "the runner was never started");
            expected.Classes.Should().Contain("error");
        }

        if (string.Equals(way, "page", StringComparison.Ordinal) && !filledIn)
        {
            using WriteableBitmap frame = session.Capture(VisualFrames.JobPageRefused);
        }

        Type(session, filledIn ? "Thumbnail size" : "From", filledIn ? "300" : session.Temp.Path);
        session.Pump();
        expected.Classes.Should().NotContain("error", "the reason has gone");
    }

    [AvaloniaFact]
    public void Page_steps_and_back()
    {
        using var session = VisualSession.Open(_output);
        MainWindowViewModel vm = session.ViewModel;
        OpenPage(session, Versions);
        session.Window.GetVisualDescendants().OfType<CanvasView>().Single().IsEffectivelyVisible.Should().BeFalse();
        string root = Path.GetPathRoot(Path.GetFullPath("photos"))!;
        Type(session, "From", Path.Combine(root, "Photos", "Norway 2026"));
        Type(session, "To", Path.Combine(root, "Photos", "Norway 2026 export"));
        session.Window.FocusManager!.ClearFocus();
        session.Pump();
        using (WriteableBitmap page = session.Capture(VisualFrames.JobPage))
        {
            page.PixelSize.Width.Should().Be(1400);
        }

        session.Click(session.Window.GetVisualDescendants().OfType<Button>().Single(button => button.Content is "Edit the steps"));
        session.RenderUntil(() => session.Stations().Count == 7 && session.StationsInsideCanvas(), "every station inside the canvas");
        using (WriteableBitmap steps = session.Capture(VisualFrames.JobPageSteps))
        {
            steps.PixelSize.Width.Should().Be(1400);
        }

        session.Click(session.ById<Button>("BackToPage"));
        session.RenderUntil(() => Box(session, "To").IsEffectivelyVisible, "the page again");
        vm.IsPageOpen.Should().BeTrue();
    }

    // The box of a list explains nothing by itself, so the words below it are part of the question.
    [AvaloniaTheory]
    [InlineData("photo-import-by-date", VisualFrames.JobPagePhotoImport, 1400, 900)]
    [InlineData("photo-import-by-date", VisualFrames.MinJobPagePhotoImport, 900, 560)]
    [InlineData("image-web-export", VisualFrames.JobPageWebExport, 1400, 900)]
    public void Photo_pages_show_every_question_with_its_help(string templateId, string frameId, int width, int height)
    {
        using var session = VisualSession.Open(_output, new Size(width, height));
        OpenPage(session, templateId);
        string root = Path.GetPathRoot(Path.GetFullPath("photos"))!;
        Type(session, "From", Path.Combine(root, "Photos", "Norway 2026"));
        Type(session, "To", Path.Combine(root, "Photos", "Norway 2026 export"));
        session.Window.FocusManager!.ClearFocus();
        session.Pump();

        foreach (PageQuestionViewModel question in session.ViewModel.JobPage.Questions.Where(question => question.Help is not null))
        {
            TextBlock help = session.Window.GetVisualDescendants().OfType<TextBlock>()
                .Single(text => text.IsEffectivelyVisible && string.Equals(text.Text, question.Help, StringComparison.Ordinal));
            help.Bounds.Height.Should().BePositive(question.Label);
            if (question.IsChoice)
            {
                question.Options.Should().OnlyContain(option => question.Help!.Contains(option + ":", StringComparison.Ordinal), "{0} explains each choice", question.Label);
            }
        }

        using WriteableBitmap frame = session.Capture(frameId);
        frame.PixelSize.Should().Be(new PixelSize(width, height));
    }

    [AvaloniaFact]
    public void Keys_that_change_the_canvas_do_nothing_behind_the_page()
    {
        using var session = VisualSession.Open(_output);
        MainWindowViewModel vm = session.ViewModel;
        OpenPage(session, Versions);
        vm.EditStepsCommand.Execute(null);
        vm.Editor.Nodes[0].IsSelected = true;
        vm.BackToPageCommand.Execute(null);
        session.RenderUntil(() => Box(session, "To").IsEffectivelyVisible, "the page again");
        session.ById<Button>("PageDryRun").Focus();

        session.Press("Delete");

        vm.Editor.Nodes.Should().HaveCount(7);
    }

    [AvaloniaFact]
    public void Undo_in_a_box_takes_back_the_whole_answer()
    {
        using var session = VisualSession.Open(_output);
        OpenPage(session, Versions);
        Type(session, "To", session.Temp.OutputPath);

        session.Press("Ctrl+Z");
        session.Pump();

        Box(session, "To").Text.Should().BeEmpty();
        session.ViewModel.Editor.UndoRedo.CanUndo.Should().BeFalse();
    }

    [AvaloniaFact]
    public void Tab_goes_through_the_page_in_reading_order_and_every_box_has_a_name()
    {
        using var session = VisualSession.Open(_output);
        OpenPage(session, Versions);
        session.Window.GetVisualDescendants().OfType<Button>().Single(button => button.Content is "Edit the steps").Focus(NavigationMethod.Tab);

        var names = new List<string>();
        for (int i = 0; i < 8; i++)
        {
            session.Press("Tab");
            session.Pump();
            var focused = (Control)session.Window.FocusManager!.GetFocusedElement()!;
            names.Add(AutomationProperties.GetAutomationId(focused) ?? ControlAutomationPeer.CreatePeerForElement(focused).GetName());
        }

        _output.WriteLine($"[page] tab order: {string.Join(" > ", names)}");
        names.Should().Equal("From", "Browse: From", "To", "Browse: To", "Web size", "Thumbnail size", "PageDryRun", "PageIgnite");
    }

    [AvaloniaFact]
    public void Results_stand_below_the_page()
    {
        using var session = VisualSession.Open(_output);
        OpenPage(session, Versions);
        string input = Path.Combine(session.Temp.Path, "photos");
        CreateInput(input, dated: false);
        Type(session, "From", input);
        Type(session, "To", Path.Combine(session.Temp.Path, "export"));

        Start(session, "page", dryRun: true);
        session.RenderUntil(() => session.ViewModel.ExecutionLog.IsPreviewShown && !session.ViewModel.ExecutionLog.IsRunning, RunDeadline, "the dry run ended");
        using WriteableBitmap frame = session.Capture(VisualFrames.JobPageResults);
    }

    [AvaloniaFact]
    public void Smallest_window_reaches_both_buttons_and_cuts_nothing_off()
    {
        using var session = VisualSession.Open(_output, new Size(900, 560));
        OpenPage(session, Versions);
        using (WriteableBitmap frame = session.Capture(VisualFrames.MinJobPage))
        {
            frame.PixelSize.Width.Should().Be(900);
        }

        PixelRect pane = session.BoundsInWindow(session.Window.GetVisualDescendants().OfType<JobPageView>().Single());
        foreach (string id in new[] { "PageDryRun", "PageIgnite" })
        {
            Button button = session.ById<Button>(id);
            button.BringIntoView();
            session.Window.UpdateLayout();
            pane.Contains(session.BoundsInWindow(button)).Should().BeTrue("{0} can be scrolled to", id);
        }

        PixelRect content = session.BoundsInWindow(session.ById<Grid>("JobPage"));
        content.X.Should().BeGreaterThanOrEqualTo(pane.X);
        content.Right.Should().BeLessThanOrEqualTo(pane.Right);
    }

    private static void OpenPage(VisualSession session, string templateId)
    {
        session.ViewModel.LoadTemplateCommand.Execute(templateId);
        session.RenderUntil(() => session.ViewModel.IsPageOpen && IsShown(session), "the page");
    }

    private static bool IsShown(VisualSession session) => session.Window.GetVisualDescendants().OfType<TextBox>()
        .Any(box => box.IsEffectivelyVisible && box.Bounds.Width > 0 && string.Equals(AutomationProperties.GetName(box), "To", StringComparison.Ordinal));

    private static TextBox Box(VisualSession session, string label) => session.Window.GetVisualDescendants().OfType<TextBox>()
        .Single(box => box.IsVisible && box.GetVisualParent()!.IsVisible && string.Equals(AutomationProperties.GetName(box), label, StringComparison.Ordinal));

    // As a user does: into the box, everything selected, typed over.
    private static void Type(VisualSession session, string label, string text)
    {
        TextBox box = Box(session, label);
        box.Focus();
        box.SelectAll();
        session.Window.KeyTextInput(text);
        session.Pump();
        box.Text.Should().Be(text);
    }

    private static void Start(VisualSession session, string way, bool dryRun)
    {
        if (string.Equals(way, "page", StringComparison.Ordinal))
        {
            session.Click(session.ById<Button>(dryRun ? "PageDryRun" : "PageIgnite"));
        }
        else if (string.Equals(way, "toolbar", StringComparison.Ordinal))
        {
            string content = dryRun ? "DRY RUN" : "IGNITE";
            session.Click(session.Window.GetVisualDescendants().OfType<ToolbarView>().Single()
                .GetVisualDescendants().OfType<TextBlock>().Single(text => string.Equals(text.Text, content, StringComparison.Ordinal))
                .FindAncestorOfType<Button>()!);
        }
        else
        {
            session.Press(dryRun ? "F5" : "Ctrl+Shift+Enter");
        }
    }

    private static void CreateInput(string input, bool dated)
    {
        if (!dated)
        {
            PreviewPipelineRows.CreateFixture(input);
            return;
        }

        TestFileFactory.CreateTaggedImage(Path.Combine(input, "dated.jpg"), 64, 48, dateTaken: "2026:05:01 10:20:30");
    }
}
