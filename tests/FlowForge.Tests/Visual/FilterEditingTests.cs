using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FlowForge.UI.ViewModels;
using FluentAssertions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Visual;

/// <summary>
/// A list the Filter's form has no rows for, typed anew into the inspector of the real window: what the box shows,
/// what the pipeline holds meanwhile, and which files a run lets through.
/// </summary>
[Collection(VisualCollection.Name)]
public sealed class FilterEditingTests
{
    private const string NoRows = """["extension equals .jpg"]""";
    private const string OnlyPng = """[{"field":"extension","operator":"equals","value":".png"}]""";

    private static readonly TimeSpan RunDeadline = TimeSpan.FromSeconds(60);

    private readonly ITestOutputHelper _output;

    public FilterEditingTests(ITestOutputHelper output) => _output = output;

    // The file is one an older build saved: its conditions are text that holds the list.
    [AvaloniaFact]
    public async Task Conditions_typed_in_the_inspector_decide_which_files_a_run_writes()
    {
        using var session = VisualSession.Open(_output);
        MainWindowViewModel vm = session.ViewModel;
        string path = await OpenFilterFileAsync(session, NoRows);
        PipelineNodeViewModel filter = SelectFilter(session);
        TextBox box = ConditionsBox(session);

        box.Text.Should().Be(NoRows);
        vm.IsDirty.Should().BeFalse("showing a setting changes nothing");
        vm.Editor.UndoRedo.CanUndo.Should().BeFalse();
        string held = filter.Config["conditions"].GetRawText();

        session.Click(box);
        box.SelectAll();
        string half = OnlyPng[..^2];
        Type(session, half[..^5]);
        foreach (char key in half[^5..])
        {
            Type(session, key.ToString());
        }

        box.Text.Should().Be(half, "nothing takes away what is being typed");
        filter.Config["conditions"].GetRawText().Should().Be(held, "half a list is not a list");
        vm.IsDirty.Should().BeFalse("the pipeline has not changed");
        ConditionsField(vm).HasError.Should().BeTrue();
        List<string> shown = session.ShownText(ConditionsCard(session));
        _output.WriteLine($"[filter] refused: {string.Join(" | ", shown)}");
        shown.Should().Contain(text => text.Contains("The pipeline keeps", StringComparison.Ordinal));
        CaptureRefused(session);

        Type(session, "}]");

        box.IsFocused.Should().BeTrue();
        ConditionsField(vm).HasError.Should().BeFalse();
        filter.Config["conditions"].ValueKind.Should().Be(JsonValueKind.Array, "the pipeline holds the list the node reads");
        await vm.RunCommand.ExecuteAsync(null);
        session.RenderUntil(() => !vm.ExecutionLog.IsRunning, RunDeadline, "the run ended");

        string[] written = Directory.GetFiles(session.Temp.OutputPath).Select(file => Path.GetFileName(file)!).ToArray();
        _output.WriteLine($"[filter] written={string.Join(", ", written)} summary={vm.ExecutionLog.Summary}");
        written.Should().Equal("b.png");

        await vm.SaveCommand.ExecuteAsync(null);
        PipelineGraph saved = await PipelineSerializer.LoadAsync(path);
        saved.Nodes[1].Config["conditions"].ValueKind.Should().Be(JsonValueKind.Array);
        await vm.OpenCommand.ExecuteAsync(null);
        SelectFilter(session);
        ConditionsField(vm).Form!.Rows.Single().Value.Should().Be(".png", "a list of conditions has rows when it is opened");
    }

    [AvaloniaTheory]
    [InlineData("keys")]
    [InlineData("toolbar")]
    public async Task Undo_after_half_typed_conditions_brings_back_the_last_good_ones(string way)
    {
        using var session = VisualSession.Open(_output);
        MainWindowViewModel vm = session.ViewModel;
        await OpenFilterFileAsync(session, NoRows);
        PipelineNodeViewModel filter = SelectFilter(session);
        TextBox box = ConditionsBox(session);
        session.Click(box);
        box.SelectAll();
        Type(session, OnlyPng);
        box.SelectAll();
        Type(session, "[{");
        vm.UndoCommand.CanExecute(null).Should().BeTrue();

        Undo(session, way);

        ConditionsBox(session).Text.Should().Be(OnlyPng);
        ConditionsField(vm).HasError.Should().BeFalse();
        filter.Config["conditions"].GetRawText().Should().Be(OnlyPng);

        Undo(session, "toolbar");

        ConditionsBox(session).Text.Should().Be(NoRows);
        vm.IsDirty.Should().BeFalse("both steps are undone");
    }

    private static void CaptureRefused(VisualSession session)
    {
        // Off the field, whose tooltip would cover the message.
        session.Window.MouseMove(session.OpenCanvasPoint(), RawInputModifiers.None);
        session.Pump();
        using WriteableBitmap frame = session.Capture(VisualFrames.FilterRefused);
    }

    private static void Undo(VisualSession session, string way)
    {
        if (string.Equals(way, "keys", StringComparison.Ordinal))
        {
            session.Press("Ctrl+Z");
        }
        else
        {
            session.ViewModel.UndoCommand.CanExecute(null).Should().BeTrue();
            session.ViewModel.UndoCommand.Execute(null);
        }

        session.Pump();
        session.RenderUntil(session.InspectorReady, "the inspector shown");
    }

    private static async Task<string> OpenFilterFileAsync(VisualSession session, string conditions)
    {
        string input = Path.Combine(session.Temp.Path, "photos");
        Directory.CreateDirectory(input);
        foreach (string name in new[] { "a.jpg", "b.png", "c.txt" })
        {
            await File.WriteAllTextAsync(Path.Combine(input, name), name);
        }

        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = input })
            .AddTransform("Filter", new { conditions })
            .AddOutput("FolderOutput", new { path = session.Temp.OutputPath })
            .Build();
        string path = Path.Combine(session.Temp.Path, "filter.ffpipe");
        await PipelineSerializer.SaveAsync(graph, path);
        session.Dialogs.OpenFileResult = path;
        await session.ViewModel.OpenCommand.ExecuteAsync(null);
        return path;
    }

    private static PipelineNodeViewModel SelectFilter(VisualSession session)
    {
        EditorViewModel editor = session.ViewModel.Editor;
        PipelineNodeViewModel filter = editor.Nodes.Single(node => string.Equals(node.TypeKey, "Filter", StringComparison.Ordinal));
        session.RenderUntil(() => session.Stations().Count == 3 && session.StationsInsideCanvas(), "the stations in view");
        session.Click(session.WaitForStation(filter));
        session.RenderUntil(() => ReferenceEquals(editor.SelectedNode, filter) && session.InspectorReady(), "the Filter's fields shown");
        return filter;
    }

    private static void Type(VisualSession session, string text)
    {
        session.Window.KeyTextInput(text);
        session.Pump();
    }

    private static ConfigFieldViewModel ConditionsField(MainWindowViewModel vm) =>
        vm.Properties.Fields.Single(field => string.Equals(field.Key, "conditions", StringComparison.Ordinal));

    private static ContentPresenter ConditionsCard(VisualSession session) => session.InspectorCards()
        .Single(card => ReferenceEquals(card.DataContext, ConditionsField(session.ViewModel)));

    private static TextBox ConditionsBox(VisualSession session) =>
        ConditionsCard(session).GetVisualDescendants().OfType<TextBox>().Single();
}
