using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FlowForge.UI.ViewModels;
using FlowForge.UI.Views;
using FluentAssertions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Visual;

/// <summary>The Filter's form in the inspector of the real window, filled in with mouse and keyboard.</summary>
[Collection(VisualCollection.Name)]
public sealed class FilterFormTests
{
    private const string Filled = """
        [{"field":"extension","operator":"equals","value":".jpg"},{"field":"size","operator":"greaterthan","value":"10MB"},{"field":"modifiedAt","operator":"greaterthan","value":"2026-05-01"}]
        """;

    private const string Wrong = """
        [{"field":"size","operator":"greaterthan","value":"10 apples"},{"field":"createdAt","operator":"lessthan","value":"01.05.2026"},{"field":"width","operator":"greaterthan","value":"4000","unit":"px"}]
        """;

    private static readonly TimeSpan RunDeadline = TimeSpan.FromSeconds(60);

    private readonly ITestOutputHelper _output;

    public FilterFormTests(ITestOutputHelper output) => _output = output;

    [AvaloniaFact]
    public async Task Empty_form_is_filled_in_with_the_keyboard_and_decides_which_files_a_run_writes()
    {
        using var session = VisualSession.Open(_output);
        MainWindowViewModel vm = session.ViewModel;
        PipelineNodeViewModel filter = await OpenAsync(session, null, null);

        Shown(session).Should().Equal("No conditions yet. Add one to say which files to keep.", "+ Add a condition");
        vm.IsDirty.Should().BeFalse();
        Capture(session, VisualFrames.FilterEmpty);

        AddButton(session).Focus(NavigationMethod.Tab);
        session.Press("Enter");
        session.RenderUntil(() => HasFocus(session, "Condition 1: what to look at"), "the new row has the focus");
        filter.Config["conditions"].GetRawText().Should().Be("""[{"field":"extension","operator":"equals","value":""}]""");
        session.Press("Tab");
        session.Press("Tab");
        session.Window.KeyTextInput(".png");
        session.Pump();

        filter.Config["conditions"].GetRawText().Should().Be("""[{"field":"extension","operator":"equals","value":".png"}]""");
        await vm.RunCommand.ExecuteAsync(null);
        await vm.ExecutionLog.EndRunAsync();
        session.RenderUntil(() => !vm.ExecutionLog.IsRunning, RunDeadline, "the run ended");
        Directory.GetFiles(session.Temp.OutputPath).Select(Path.GetFileName).Should().Equal("b.png");
    }

    [AvaloniaFact]
    public async Task Filled_form_shows_plain_words_and_leaves_the_file_as_it_is()
    {
        using var session = VisualSession.Open(_output);
        MainWindowViewModel vm = session.ViewModel;
        PipelineNodeViewModel filter = await OpenAsync(session, "all", Filled);

        Boxes(session).Select(ShownIn).Should().Equal("File ending", "is", "Size", "larger than", "Changed", "from");
        Values(session).Select(box => box.Text).Should().Equal(".jpg", "10MB", "2026-05-01");
        Shown(session).Should().Contain("A date means midnight UTC at the start of that day. Files that do not match are skipped and stay where they are.");
        Row(session, 0).Message.Should().BeNull();
        ShouldFit(session);
        Capture(session, VisualFrames.FilterFilled);

        vm.IsDirty.Should().BeFalse("showing conditions is no edit");
        vm.Editor.UndoRedo.CanUndo.Should().BeFalse();
        JsonElement.DeepEquals(filter.Config["conditions"], JsonSerializer.Deserialize<JsonElement>(Filled)).Should().BeTrue();
    }

    [AvaloniaFact]
    public async Task Wrong_values_stay_as_typed_mark_the_station_and_stop_a_run()
    {
        using var session = VisualSession.Open(_output);
        MainWindowViewModel vm = session.ViewModel;
        PipelineNodeViewModel filter = await OpenAsync(session, "any", Wrong);

        Boxes(session).Select(ShownIn).Should().Equal("Size", "larger than", "Created", "before", "width", "larger than");
        List<string> shown = Shown(session);
        shown.Should().Contain("This is not a size. Write a number with KB, MB or GB, such as 10MB.")
            .And.Contain("This is not a date. Write year-month-day, such as 2026-05-01.")
            .And.Contain("FlowForge cannot look at \"width\". Pick something from the list.");
        Values(session).Select(box => box.Classes.Contains("error")).Should().Equal(true, true, false);
        AutomationProperties.GetHelpText(Boxes(session)[4]).Should().StartWith("FlowForge cannot look at");
        AutomationProperties.GetItemStatus(Boxes(session)[4]).Should().Be("width");
        filter.ValidationMessage.Should().Contain("condition 1").And.Contain("10 apples");
        ShouldFit(session);
        Capture(session, VisualFrames.FilterWrongValues);

        await vm.RunCommand.ExecuteAsync(null);
        Directory.GetFiles(session.Temp.OutputPath).Should().BeEmpty("the run was refused");
        vm.ExecutionLog.ErrorEntries.Should().Contain(entry => entry.Reason!.Contains("10 apples", StringComparison.Ordinal));
        JsonElement.DeepEquals(filter.Config["conditions"], JsonSerializer.Deserialize<JsonElement>(Wrong)).Should().BeTrue();

        await vm.SaveCommand.ExecuteAsync(null);
        PipelineGraph saved = await PipelineSerializer.LoadAsync(session.Dialogs.OpenFileResult!);
        JsonElement.DeepEquals(saved.Nodes[1].Config["conditions"], JsonSerializer.Deserialize<JsonElement>(Wrong)).Should().BeTrue("saving keeps what the form cannot read");

        // Putting the unknown word right keeps its value and what else the file says about it.
        Pick(session, Boxes(session)[4], "Size");
        filter.Config["conditions"][2].GetRawText().Should().Be("""{"field":"size","operator":"greaterthan","value":"4000","unit":"px"}""");
        ShownIn(Boxes(session)[5]).Should().Be("larger than", "the comparison stays, and stays in sight");
        Boxes(session)[4].Classes.Should().NotContain("offList");
        Row(session, 2).Message.Should().BeNull();
    }

    [AvaloniaFact]
    public async Task Every_box_and_button_has_a_name_and_Tab_reaches_it()
    {
        using var session = VisualSession.Open(_output);
        await OpenAsync(session, "all", Filled);
        ComboBox match = Inspector(session).OfType<ComboBox>().First();
        match.Focus(NavigationMethod.Tab);
        var reached = new List<string?> { FocusedName(session) };
        for (int i = 0; i < 13; i++)
        {
            session.Press("Tab");
            session.Pump();
            reached.Add(FocusedName(session));
        }

        IEnumerable<string> expected = Enumerable.Range(1, 3).SelectMany(n => new[]
        {
            $"Condition {n}: what to look at", $"Condition {n}: how to compare", $"Condition {n}: value", $"Remove condition {n}",
        });
        reached.Should().Equal(["How many must be true", .. expected, "Add a condition"]);
        Form(session).GetVisualDescendants().OfType<Border>().Where(row => row.Classes.Contains("condition"))
            .Select(AutomationProperties.GetName).Should().Equal("Condition 1", "Condition 2", "Condition 3");
    }

    [AvaloniaFact]
    public async Task Focus_goes_to_the_next_row_after_a_removal()
    {
        using var session = VisualSession.Open(_output);
        PipelineNodeViewModel filter = await OpenAsync(session, "all", Filled);

        foreach ((string remove, string focus, string? value) in new[]
        {
            ("Remove condition 2", "Condition 2: what to look at", "2026-05-01"),
            ("Remove condition 2", "Condition 1: what to look at", ".jpg"),
            ("Remove condition 1", "Add a condition", (string?)null),
        })
        {
            session.ButtonNamed(remove).Focus(NavigationMethod.Tab);
            session.Press("Space");
            session.RenderUntil(() => HasFocus(session, focus), $"'{focus}' focused after '{remove}'");
            ((Focused(session) as ComboBox)?.DataContext as FilterRowViewModel)?.Value.Should().Be(value);
        }

        filter.Config["conditions"].GetRawText().Should().Be("[]");
    }

    [AvaloniaFact]
    public async Task Each_edit_is_one_undo_step_and_typing_is_joined()
    {
        using var session = VisualSession.Open(_output);
        MainWindowViewModel vm = session.ViewModel;
        PipelineNodeViewModel filter = await OpenAsync(session, "all", Filled);
        var states = new List<string>();
        void Keep() => states.Add(filter.Config["conditions"].GetRawText());

        Keep();
        session.Click(AddButton(session));
        session.RenderUntil(() => Values(session).Count == 4, "the new row");
        Keep();
        Type(session, 3, ".pn", "g");
        Keep();
        Type(session, 0, "x", "y");
        Keep();
        Pick(session, Boxes(session)[6], "File name");
        Keep();
        Pick(session, Boxes(session)[7], "contains");
        Keep();
        session.Click(session.ButtonNamed("Remove condition 2"));
        session.RenderUntil(() => Values(session).Count == 3, "the row gone");
        Keep();
        session.Click(session.ButtonNamed("Remove condition 1"));
        session.RenderUntil(() => Values(session).Count == 2, "the next row gone");

        states.Should().OnlyHaveUniqueItems();
        for (int i = states.Count - 1; i >= 0; i--)
        {
            session.Press("Ctrl+Z");
            session.Pump();
            filter.Config["conditions"].GetRawText().Should().Be(states[i], "undo {0} takes back one edit", states.Count - i);
        }

        vm.IsDirty.Should().BeFalse();
        session.RenderUntil(session.InspectorReady, "the form shown again");
        Values(session).Select(box => box.Text).Should().Equal(".jpg", "10MB", "2026-05-01");
    }

    [AvaloniaFact]
    public async Task Ctrl_Z_in_a_value_takes_all_its_typing_back()
    {
        using var session = VisualSession.Open(_output);
        PipelineNodeViewModel filter = await OpenAsync(session, "all", Filled);
        string before = filter.Config["conditions"].GetRawText();
        Type(session, 1, "1", "2", "3");
        filter.Config["conditions"].GetRawText().Should().NotBe(before);

        session.Press("Ctrl+Z");
        session.Pump();

        filter.Config["conditions"].GetRawText().Should().Be(before);
        session.RenderUntil(session.InspectorReady, "the form shown again");
        Values(session)[1].Text.Should().Be("10MB");
    }

    [AvaloniaFact]
    public async Task Choosing_any_asks_for_a_condition()
    {
        using var session = VisualSession.Open(_output);
        PipelineNodeViewModel filter = await OpenAsync(session, null, "[]");
        filter.ValidationMessage.Should().BeNull("an empty list passes everything");

        Pick(session, Inspector(session).OfType<ComboBox>().Single(), "any");

        filter.Config["match"].GetString().Should().Be("any");
        Shown(session).Should().Contain("Add a condition, or choose \"all\".");
        filter.ValidationMessage.Should().Contain("Add a condition, or choose \"all\".");
    }

    /// <summary>The wheel scrolls the inspector; it never picks another entry of a closed list behind the user's back.</summary>
    [AvaloniaFact]
    public async Task Wheel_over_a_focused_list_box_changes_nothing()
    {
        using var session = VisualSession.Open(_output);
        PipelineNodeViewModel filter = await OpenAsync(session, "any", Filled);
        string before = SettingText.Of(filter.Config);

        foreach (ComboBox box in Inspector(session).OfType<ComboBox>())
        {
            box.Focus(NavigationMethod.Tab);
            session.Pump();
            session.Window.MouseWheel(session.CentreOf(box), new Vector(0, -1), RawInputModifiers.None);
            session.Pump();
        }

        SettingText.Of(filter.Config).Should().Be(before);
    }

    // Opens a pipeline with one Filter and shows its settings.
    private static async Task<PipelineNodeViewModel> OpenAsync(VisualSession session, string? match, string? conditions)
    {
        string input = Path.Combine(session.Temp.Path, "photos");
        Directory.CreateDirectory(input);
        foreach (string name in new[] { "a.jpg", "b.png", "c.txt" })
        {
            await File.WriteAllTextAsync(Path.Combine(input, name), name);
        }

        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = input })
            .AddTransform("Filter", new { })
            .AddOutput("FolderOutput", new { path = session.Temp.OutputPath })
            .Build();
        if (match is not null)
        {
            graph.Nodes[1].Config["match"] = JsonSerializer.SerializeToElement(match);
        }

        if (conditions is not null)
        {
            graph.Nodes[1].Config["conditions"] = JsonSerializer.Deserialize<JsonElement>(conditions);
        }

        string path = Path.Combine(session.Temp.Path, "filter.ffpipe");
        await PipelineSerializer.SaveAsync(graph, path);
        session.Dialogs.OpenFileResult = path;
        await session.ViewModel.OpenCommand.ExecuteAsync(null);

        EditorViewModel editor = session.ViewModel.Editor;
        PipelineNodeViewModel filter = editor.Nodes[1];
        session.Pump();
        session.RenderUntil(() => session.Stations().Count == 3 && session.StationsInsideCanvas(), "the stations in view");
        session.Click(session.WaitForStation(filter));
        session.RenderUntil(() => ReferenceEquals(editor.SelectedNode, filter) && session.InspectorReady(), "the Filter's fields shown");
        session.Pump();
        return filter;
    }

    private static IEnumerable<Avalonia.Visual> Inspector(VisualSession session) => session.InspectorCards().SelectMany(card => card.GetVisualDescendants());

    private static FilterFormView Form(VisualSession session) => Inspector(session).OfType<FilterFormView>().Single();

    private static List<ComboBox> Boxes(VisualSession session) => Form(session).GetVisualDescendants().OfType<ComboBox>().ToList();

    private static List<TextBox> Values(VisualSession session) => Form(session).GetVisualDescendants().OfType<TextBox>()
        .Where(box => box.FindAncestorOfType<ComboBox>() is null).ToList();

    private static FilterRowViewModel Row(VisualSession session, int index) => (FilterRowViewModel)Values(session)[index].DataContext!;

    private static Button AddButton(VisualSession session) => session.ButtonNamed("Add a condition");

    // The sentences and buttons of the form, without what stands inside its boxes.
    private static List<string> Shown(VisualSession session) => Form(session).GetVisualDescendants().OfType<TextBlock>()
        .Where(text => text.IsEffectivelyVisible && text.FindAncestorOfType<ComboBox>() is null && text.FindAncestorOfType<TextBox>() is null)
        .Select(text => text.Text ?? string.Empty).ToList();

    private static string? ShownIn(ComboBox box) => box.SelectionBoxItem as string ?? box.PlaceholderText;

    private static Control? Focused(VisualSession session) => session.Window.FocusManager?.GetFocusedElement() as Control;

    private static string? FocusedName(VisualSession session) => Focused(session) is { } control ? AutomationProperties.GetName(control) : null;

    private static bool HasFocus(VisualSession session, string name) => string.Equals(FocusedName(session), name, StringComparison.Ordinal);

    private static void Capture(VisualSession session, string frame)
    {
        session.Window.MouseMove(session.OpenCanvasPoint(), RawInputModifiers.None);
        session.Pump();
        session.Capture(frame).Dispose();
    }

    private static void Type(VisualSession session, int row, params string[] texts)
    {
        TextBox box = Values(session)[row];
        session.Click(box);
        foreach (string text in texts)
        {
            session.Window.KeyTextInput(text);
            session.Pump();
        }

        box.IsFocused.Should().BeTrue("the box keeps the focus through the edits it sends");
    }

    private static void Pick(VisualSession session, ComboBox box, string option)
    {
        session.Click(box);
        ComboBoxItem? Find() => box.GetRealizedContainers().OfType<ComboBoxItem>()
            .SingleOrDefault(item => string.Equals(item.Content as string, option, StringComparison.Ordinal) && item.Bounds.Width > 0);
        session.RenderUntil(() => box.IsDropDownOpen && Find() is not null, $"option '{option}' shown");
        session.Click(Find()!);
        session.Pump();
    }

    // Everything lies inside its card, the card inside the inspector, and no word in a list box is cut, the longest one included.
    private void ShouldFit(VisualSession session)
    {
        FilterFormView form = Form(session);
        PixelRect card = session.BoundsInWindow(form.FindAncestorOfType<ContentPresenter>()!);
        ScrollViewer pane = form.FindAncestorOfType<ScrollViewer>()!;
        pane.Extent.Width.Should().BeLessThanOrEqualTo(pane.Viewport.Width, "nothing scrolls sideways");
        foreach (Control part in form.GetVisualDescendants().OfType<Control>().Where(part => part is ComboBox or TextBox or Button or TextBlock && part.IsEffectivelyVisible && part.Bounds.Width > 0))
        {
            card.Contains(session.BoundsInWindow(part)).Should().BeTrue("{0} stays inside its card", part.GetType().Name);
        }

        foreach (ComboBox box in Boxes(session))
        {
            // The list box draws its word left of the arrow, which has a column of its own.
            Grid columns = box.GetVisualDescendants().OfType<Grid>().First(grid => grid.ColumnDefinitions.Count == 2);
            double room = columns.ColumnDefinitions[0].ActualWidth - box.Padding.Left - box.Padding.Right;
            double widest = box.ItemsSource!.Cast<string>().Max(word =>
            {
                using var layout = new TextLayout(word, new(box.FontFamily, box.FontStyle, box.FontWeight), box.FontSize, box.Foreground);
                return layout.Width;
            });
            _output.WriteLine($"[filter] {AutomationProperties.GetName(box)}: box={box.Bounds.Width} room={room} widest={widest}");
            widest.Should().BeLessThanOrEqualTo(room, "every word of the list is shown whole");
        }
    }
}
