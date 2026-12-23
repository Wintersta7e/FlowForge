using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using FlowForge.Core.Pipeline.Templates;
using FlowForge.UI.ViewModels;
using FlowForge.UI.Views;
using FluentAssertions;
using Nodify.Avalonia;
using Xunit.Abstractions;

namespace FlowForge.Tests.Visual;

/// <summary>
/// The empty canvas's template cards: one per library template that asks for a card, each showing that template's
/// title, description and station count, inside the canvas pane, and loading it when clicked.
/// </summary>
[Collection(VisualCollection.Name)]
public sealed class TemplateCardTests
{
    // With a page the way back to it stands where the hint does.
    private const string WithoutPage = "bulk-image-compress";

    private readonly ITestOutputHelper _output;

    public TemplateCardTests(ITestOutputHelper output) => _output = output;

    [AvaloniaFact]
    public void TemplateCards_MatchLibraryAndLoadOnClick()
    {
        using var session = VisualSession.Open(_output);
        var templates = PipelineTemplateLibrary.Templates.Where(t => t.OnStartScreen).ToList();
        IReadOnlyList<TemplateCardViewModel> cards = session.ViewModel.Editor.TemplateCards;
        session.RenderUntil(() => session.TemplateCards().Count == templates.Count, "template cards laid out");
        List<Button> shown = session.TemplateCards();

        _output.WriteLine($"cards={cards.Count} templates={templates.Count} shown={shown.Count}");
        cards.Should().HaveCount(templates.Count);
        shown.Select(button => button.Tag).Should().Equal(templates.Select(template => template.Id));
        for (int i = 0; i < templates.Count; i++)
        {
            PipelineTemplate template = templates[i];
            int stations = template.Graph.Nodes.Count;
            List<string> text = session.ShownText(shown[i]);
            _output.WriteLine($"{template.Id}: stations={cards[i].StationCount} graph={stations} shown=[{string.Join(" | ", text)}]");
            cards[i].Id.Should().Be(template.Id);
            cards[i].StationCount.Should().Be(stations);
            text.Should().Contain([$"TPL.{i + 1:00}", template.ShortName, template.Description, $"{stations} stations", "ignite ▸"]);
        }

        PipelineTemplate first = templates[0];
        session.Click(shown[0]);
        session.RenderUntil(() => session.ViewModel.Editor.Nodes.Count == first.Graph.Nodes.Count, $"{first.Id} loaded by its card");
        _output.WriteLine($"clicked={first.Id} nodes={session.ViewModel.Editor.Nodes.Count}");
    }

    // At the default size every card shows without scrolling; at the minimum size the empty state scrolls.
    [AvaloniaTheory]
    [InlineData(1400, 820, false)]
    [InlineData(900, 560, true)]
    public void TemplateCards_FitCanvasPane(int width, int height, bool bringIntoView)
    {
        using var session = VisualSession.Open(_output, new Size(width, height));
        int templates = PipelineTemplateLibrary.Templates.Count(t => t.OnStartScreen);
        session.RenderUntil(() => session.TemplateCards().Count == templates, "template cards laid out");

        session.TemplateCardsOutsideCanvas(bringIntoView).Should().BeEmpty("every template card lies inside the canvas pane");
    }

    [AvaloniaFact]
    public void Start_screen_shows_four_cards_in_a_row_and_nothing_but_its_words()
    {
        using var session = VisualSession.Open(_output);
        session.RenderUntil(() => session.TemplateCards().Count == 4, "template cards laid out");
        List<Button> cards = session.TemplateCards();
        var bounds = cards.Select(card => session.BoundsInWindow(card)).ToList();
        _output.WriteLine($"cards={string.Join(" | ", bounds)}");

        bounds.Select(card => card.Y).Distinct().Should().ContainSingle("the four cards stand in one row");
        bounds.Select(card => card.Size).Distinct().Should().ContainSingle("the cards are one size");
        bounds.Zip(bounds.Skip(1), (left, right) => right.X - left.Right).Should().OnlyContain(gap => gap == 14);

        var colours = cards.Select(card => (Border: ColourOf(card.BorderBrush), Mark: ColourOf(card.GetVisualDescendants().OfType<Rectangle>().Single().Fill))).ToList();
        colours.Select(card => card.Border).Should().Equal(Theme("MwMolten"), Theme("MwIronDark"), Theme("MwIronDark"), Theme("MwIronDark"));
        colours.Select(card => card.Mark).Should().Equal(Theme("MwMoltenHi"), Theme("MwLime"), Theme("MwPurple"), Theme("MwMag"));

        session.ShownText(session.ById<Control>("EmptyState")).Take(3).Should().Equal(
            "Build your pipeline", "from raw ore.", "> start from a template below, or drag operations from the library onto the canvas.");
        session.ShownText(session.ById<Control>("EmptyState")).Should().HaveCount(3 + cards.Sum(card => session.ShownText(card).Count), "the headline, its sentence and the cards are all there is");
    }

    [AvaloniaTheory]
    [InlineData(1400, 820)]
    [InlineData(900, 560)]
    public void Every_word_of_a_card_stands_inside_it(int width, int height)
    {
        using var session = VisualSession.Open(_output, new Size(width, height));
        session.RenderUntil(() => session.TemplateCards().Count == 4, "template cards laid out");
        foreach (Button card in session.TemplateCards())
        {
            PixelRect bounds = session.BoundsInWindow(card);
            session.TextCutOffBy(card, bounds).Should().BeEmpty();
            card.GetVisualDescendants().OfType<TextBlock>().Select(text => session.BoundsInWindow(text).Bottom)
                .Should().OnlyContain(bottom => bottom < bounds.Bottom, "{0} has room for its text", card.Tag);
        }
    }

    private static Color ColourOf(IBrush? brush) => brush.Should().BeAssignableTo<ISolidColorBrush>().Subject.Color;

    private static Color Theme(string key) => ColourOf(ThemeHelper.GetBrush(key, "#000000"));

    // The canvas hint sits behind the empty state's text; it shows only once there are stations to drag.
    [AvaloniaTheory]
    [InlineData(1400, 820)]
    [InlineData(900, 560)]
    public void Canvas_hint_shows_only_once_the_canvas_has_stations(int width, int height)
    {
        using var session = VisualSession.Open(_output, new Size(width, height));
        session.RenderUntil(() => session.TemplateCards().Count == PipelineTemplateLibrary.Templates.Count(t => t.OnStartScreen), "template cards laid out");
        TextBlock hint = session.ById<TextBlock>("CanvasHint");
        _output.WriteLine($"empty: hint visible={hint.IsEffectivelyVisible}");
        hint.IsEffectivelyVisible.Should().BeFalse("the hint does not show through the empty state");

        session.LoadTemplate(WithoutPage);
        PixelRect pane = session.BoundsInWindow(session.Window.GetVisualDescendants().OfType<CanvasView>().Single());
        _output.WriteLine($"loaded: nodes={session.ViewModel.Editor.Nodes.Count} hint visible={hint.IsEffectivelyVisible} hint={session.BoundsInWindow(hint)} pane={pane}");
        hint.IsEffectivelyVisible.Should().BeTrue("the hint shows once the canvas has stations");
    }

    // With stations the hint shows every word inside the canvas pane: one line at the default size, wrapped when narrow.
    [AvaloniaTheory]
    [InlineData(1400, 820, true)]
    [InlineData(900, 560, false)]
    public void Canvas_hint_shows_every_word_inside_the_canvas_pane(int width, int height, bool oneLine)
    {
        using var session = VisualSession.Open(_output, new Size(width, height));
        session.LoadTemplate(WithoutPage);
        TextBlock hint = session.ById<TextBlock>("CanvasHint");
        session.RenderUntil(() => hint.IsEffectivelyVisible, "the hint shows with stations");
        PixelRect pane = session.BoundsInWindow(session.Window.GetVisualDescendants().OfType<CanvasView>().Single());
        PixelRect bounds = session.BoundsInWindow(hint);
        int lines = hint.TextLayout.TextLines.Count;
        int laidOut = hint.TextLayout.TextLines.Sum(line => line.Length);
        bool collapsed = hint.TextLayout.TextLines.Any(line => line.HasCollapsed);
        _output.WriteLine($"hint={bounds} pane={pane} lines={lines} laid-out width={hint.TextLayout.Width:F1} box width={hint.Bounds.Width:F1} chars={laidOut}/{hint.Text!.Length} collapsed={collapsed}");

        pane.Contains(bounds).Should().BeTrue("the hint lies inside the canvas pane");
        hint.TextLayout.Width.Should().BeLessThanOrEqualTo(hint.Bounds.Width + 0.5, "no word runs past the hint's own box");
        collapsed.Should().BeFalse("no line of the hint is trimmed");
        laidOut.Should().BeGreaterThanOrEqualTo(hint.Text.Length, "every character of the hint is laid out (the last line also counts its paragraph end)");
        if (oneLine)
        {
            lines.Should().Be(1, "the hint stays on one line where the pane has room");
        }
    }

    // The empty state's scrolling must not take the wheel from the editor once a pipeline is open.
    [AvaloniaFact]
    public void Wheel_zooms_the_editor_once_a_template_is_loaded()
    {
        using var session = VisualSession.Open(_output);
        session.LoadTemplate(VisualSession.WebExportTemplate);
        NodifyEditor canvas = session.Window.GetVisualDescendants().OfType<NodifyEditor>()
            .Single(editor => string.Equals(editor.Name, "Editor", StringComparison.Ordinal));
        double before = canvas.ViewportZoom;

        session.Window.MouseWheel(session.CentreOf(canvas), new Vector(0, 1), RawInputModifiers.None);
        session.RenderUntil(() => canvas.ViewportZoom != before, "the wheel zooms the editor");
        _output.WriteLine($"zoom before={before} after={canvas.ViewportZoom}");
    }
}
