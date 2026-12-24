using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.VisualTree;
using FlowForge.Tests.Helpers;
using FlowForge.UI.ViewModels;
using FlowForge.UI.Views;
using FluentAssertions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Visual;

/// <summary>A list box says which value a file holds when that value is not on its list, and leaves it alone until another is picked.</summary>
[Collection(VisualCollection.Name)]
public sealed class OffListSelectTests
{
    private const string Page = $$"""
        { "title": "Small pictures", "description": "Makes smaller copies.", "questions": [
          { "label": "From", "targets": [ { "node": "{{PageShapes.Input}}", "key": "path" } ] },
          { "label": "To", "targets": [ { "node": "{{PageShapes.Output}}", "key": "path" } ] },
          { "label": "How to fit", "targets": [ { "node": "{{PageShapes.Resize}}", "key": "mode" } ] } ] }
        """;

    private readonly ITestOutputHelper _output;

    public OffListSelectTests(ITestOutputHelper output) => _output = output;

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Value_that_is_not_on_the_list_is_shown_and_kept_until_another_is_picked(bool onPage)
    {
        using var session = VisualSession.Open(_output);
        MainWindowViewModel vm = session.ViewModel;
        ComboBox box = await ShowAsync(session, "\"exact\"", onPage);

        ShownIn(box).Should().Be("exact (not available)");
        AutomationProperties.GetItemStatus(box).Should().Be("exact (not available)", "a screen reader hears it too");
        Application.Current!.TryGetResource("ForgeWarning", ThemeVariant.Dark, out object? warning).Should().BeTrue();
        Note(box).Foreground.Should().BeSameAs(warning);
        ShouldBeUntouched(vm, "\"exact\"");
        session.Capture(onPage ? VisualFrames.OffListSelectPage : VisualFrames.OffListSelect).Dispose();

        Pick(session, box, "crop");
        ShownIn(Box(session, onPage)).Should().Be("crop");
        AutomationProperties.GetItemStatus(Box(session, onPage)).Should().BeNull();
        Box(session, onPage).Classes.Should().NotContain("offList");
        Mode(vm).Should().Be("\"crop\"");
        vm.IsDirty.Should().BeTrue();

        vm.UndoCommand.Execute(null);
        session.RenderUntil(() => string.Equals(ShownIn(Box(session, onPage)), "exact (not available)", StringComparison.Ordinal), "the old value marked again");
        ShouldBeUntouched(vm, "\"exact\"");

        vm.RedoCommand.Execute(null);
        session.RenderUntil(() => string.Equals(ShownIn(Box(session, onPage)), "crop", StringComparison.Ordinal), "the picked option again");
        AutomationProperties.GetItemStatus(Box(session, onPage)).Should().BeNull();
    }

    [AvaloniaTheory]
    [InlineData("\"MAX\"", "max")]
    [InlineData("null", "max")]
    [InlineData("\"\"", "")]
    [InlineData("5", "5 (not available)")]
    [InlineData("[ \"max\",\n  \"min\" ]", "[ \"max\", \"min\" ] (not available)")]
    public async Task Showing_a_value_changes_nothing_whatever_it_is(string mode, string shown)
    {
        foreach (bool onPage in new[] { false, true })
        {
            using var session = VisualSession.Open(_output);
            ComboBox box = await ShowAsync(session, mode, onPage);
            double height = box.Bounds.Height;

            ShownIn(box).Should().Be(shown);
            ShouldBeUntouched(session.ViewModel, mode);
            if (box.DataContext is PageQuestionViewModel question)
            {
                // What a list box may report while it is filled: nothing, and what it already shows.
                string? answer = question.Text;
                question.Choice = null;
                question.Choice = question.Choice;
                question.Text.Should().Be(answer);
                ShouldBeUntouched(session.ViewModel, mode);
            }

            Pick(session, box, "min");
            Mode(session.ViewModel).Should().Be("\"min\"");
            Box(session, onPage).Bounds.Height.Should().Be(height, "a value never stretches the box");
            session.ViewModel.UndoCommand.Execute(null);
            session.Pump();
            ShouldBeUntouched(session.ViewModel, mode);
        }
    }

    [AvaloniaFact]
    public async Task Long_value_is_shortened_and_its_mark_stays()
    {
        using var session = VisualSession.Open(_output, new Size(900, 560));
        ComboBox box = await ShowAsync(session, $"\"{string.Concat(Enumerable.Repeat("very-", 30))}long\"", onPage: false);

        TextBlock note = Note(box);
        string drawn = string.Concat(note.TextLayout.TextLines.SelectMany(line => line.TextRuns).Select(run => run.Text.ToString()));
        _output.WriteLine($"[select] drawn='{drawn}' note={session.BoundsInWindow(note)} box={session.BoundsInWindow(box)}");
        note.TextLayout.TextLines.Should().ContainSingle();
        drawn.Should().StartWith("very-").And.EndWith("(not available)");
        session.BoundsInWindow(box).Contains(session.BoundsInWindow(note)).Should().BeTrue();
    }

    private static void ShouldBeUntouched(MainWindowViewModel vm, string mode)
    {
        Mode(vm).Should().Be(OnOneLine(JsonSerializer.Deserialize<JsonElement>(mode)));
        vm.Editor.UndoRedo.CanUndo.Should().BeFalse("showing a value is no edit");
        vm.IsDirty.Should().BeFalse();
    }

    private static string Mode(MainWindowViewModel vm) => OnOneLine(Resize(vm).Config["mode"]);

    // Opening a file lays a list out anew.
    private static string OnOneLine(JsonElement value) => JsonSerializer.Serialize(value);

    private static PipelineNodeViewModel Resize(MainWindowViewModel vm) =>
        vm.Editor.Nodes.Single(node => string.Equals(node.TypeKey, "ImageResize", StringComparison.Ordinal));

    // Opens a file whose Resize step holds this mode, and shows the setting.
    private static async Task<ComboBox> ShowAsync(VisualSession session, string mode, bool onPage)
    {
        string path = Path.Combine(session.Temp.Path, "small.ffpipe");
        await File.WriteAllTextAsync(path, PageShapes.File(onPage ? Page : null).Replace("\"height\": 40", $"\"height\": 40, \"mode\": {mode}", StringComparison.Ordinal));
        session.Dialogs.OpenFileResult = path;
        await session.ViewModel.OpenCommand.ExecuteAsync(null);
        if (!onPage)
        {
            // Drawn once first: the stations stand where the file has them before they are fitted into view.
            session.Pump();
            session.RenderUntil(() => session.Stations().Count == 3 && session.StationsInsideCanvas(), "every station inside the canvas");
            session.Click(session.WaitForStation(Resize(session.ViewModel)));
            session.RenderUntil(() => session.ViewModel.Editor.SelectedNode is not null && session.InspectorReady(), "the settings shown");
        }

        session.RenderUntil(() => Boxes(session, onPage).Count == 1, "the list box");
        session.Pump();
        return Box(session, onPage);
    }

    private static ComboBox Box(VisualSession session, bool onPage) => Boxes(session, onPage).Single();

    private static List<ComboBox> Boxes(VisualSession session, bool onPage) =>
        session.Window.GetVisualDescendants().OfType<ComboBox>()
            .Where(box => box.IsEffectivelyVisible && box.Bounds.Width > 0 && box.FindAncestorOfType<JobPageView>() is not null == onPage)
            .ToList();

    // What stands in the closed box: the chosen option, or the text in its place.
    private static string ShownIn(ComboBox box) => box.SelectionBoxItem as string ?? (Note(box).IsEffectivelyVisible ? Note(box).Text : null) ?? string.Empty;

    private static TextBlock Note(ComboBox box) =>
        box.GetVisualDescendants().OfType<TextBlock>().Single(text => string.Equals(text.Name, "PlaceholderTextBlock", StringComparison.Ordinal));

    private static void Pick(VisualSession session, ComboBox box, string option)
    {
        session.Click(box);
        ComboBoxItem? Find() => box.GetRealizedContainers().OfType<ComboBoxItem>()
            .SingleOrDefault(item => string.Equals(item.Content as string, option, StringComparison.Ordinal) && item.Bounds.Width > 0);
        session.RenderUntil(() => box.IsDropDownOpen && Find() is not null, $"option '{option}' shown");
        box.GetRealizedContainers().OfType<ComboBoxItem>().Select(item => item.Content).Should().Equal(box.ItemsSource!.Cast<object>(), "the list offers what can be picked, and no more");
        session.Click(Find()!);
        session.Pump();
    }
}
