using System.Text.Json;
using Avalonia.Headless.XUnit;
using FlowForge.Core.Execution;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FlowForge.Tests.Visual;
using FlowForge.UI.UndoRedo.Commands;
using FlowForge.UI.ViewModels;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlowForge.Tests.ViewModels;

[Collection(VisualCollection.Name)]
public sealed class JobPageViewModelTests
{
    private const string Versions = "photo-versions";

    private static readonly string Photos = Path.GetFullPath("photos");
    private static readonly string Export = Path.GetFullPath("export");

    [AvaloniaFact]
    public async Task A_folder_answer_reaches_every_output_and_is_one_undo_step()
    {
        using MainWindowFixture fixture = await OpenAsync(Versions);
        MainWindowViewModel vm = fixture.ViewModel;
        PageQuestionViewModel to = Question(vm, "To");

        foreach (string typed in new[] { Export[..^1], Export, Export + Path.DirectorySeparatorChar })
        {
            to.Text = typed;
        }

        OutputPaths(vm).Should().Equal(Path.Combine(Export, "full"), Path.Combine(Export, "web"), Path.Combine(Export, "thumbs"));
        to.Text.Should().Be(Export + Path.DirectorySeparatorChar, "the box keeps what was typed");

        vm.UndoCommand.Execute(null);

        OutputPaths(vm).Should().Equal(string.Empty, string.Empty, string.Empty);
        to.Text.Should().BeEmpty();
        vm.UndoCommand.CanExecute(null).Should().BeFalse("typing one answer is one step");

        vm.RedoCommand.Execute(null);
        to.Text.Should().Be(Export);
    }

    [AvaloniaFact]
    public async Task An_emptied_folder_answer_leaves_no_folder_beside_the_program()
    {
        using MainWindowFixture fixture = await OpenAsync(Versions);
        PageQuestionViewModel to = Question(fixture.ViewModel, "To");
        to.Text = Export;

        to.Text = " ";

        OutputPaths(fixture.ViewModel).Should().AllBe(string.Empty);
        to.Text.Should().Be(" ");
    }

    [AvaloniaFact]
    public async Task A_number_answer_sets_both_sides_and_wrong_text_is_kept_out()
    {
        using MainWindowFixture fixture = await OpenAsync(Versions);
        MainWindowViewModel vm = fixture.ViewModel;
        PageQuestionViewModel web = Question(vm, "Web size");
        web.Text.Should().Be("2048");

        web.Text = "1600";
        web.Text = "1600x";

        PipelineNodeViewModel resize = vm.Editor.Nodes.First(IsType("ImageResize"));
        resize.Config["width"].GetInt32().Should().Be(1600);
        resize.Config["height"].GetInt32().Should().Be(1600);
        web.Text.Should().Be("1600x");
        web.Problem.Should().Be("Whole numbers only. It stays 1600.");
        vm.JobPage.WrittenFolders[1].What.Should().Be("at most 1600 px, quality 80");

        web.Text = string.Empty;
        web.Text = "x";

        web.Problem.Should().Be("Whole numbers only. It stays empty.");
    }

    [AvaloniaFact]
    public async Task Text_refused_in_the_inspector_does_not_wait_behind_the_page()
    {
        using MainWindowFixture fixture = await OpenAsync(Versions);
        MainWindowViewModel vm = fixture.ViewModel;
        vm.EditStepsCommand.Execute(null);
        vm.Editor.SelectedNode = vm.Editor.Nodes.First(IsType("ImageResize"));
        ConfigFieldViewModel width = vm.Properties.Fields.Single(field => string.Equals(field.Key, "width", StringComparison.Ordinal));
        width.Value = "12x";
        vm.UndoCommand.CanExecute(null).Should().BeTrue();

        vm.BackToPageCommand.Execute(null);

        width.Value.Should().Be("2048");
        width.HasError.Should().BeFalse();
        vm.UndoCommand.CanExecute(null).Should().BeFalse("there is nothing on the page to undo");
    }

    [AvaloniaFact]
    public async Task Different_answers_in_the_steps_are_shown_and_never_overwritten()
    {
        using MainWindowFixture fixture = await OpenAsync(Versions);
        MainWindowViewModel vm = fixture.ViewModel;
        PageQuestionViewModel to = Question(vm, "To");
        to.Text = Export;
        string elsewhere = Path.GetFullPath("elsewhere");
        EditOnCanvas(vm, vm.Editor.Nodes.Last(IsType("FolderOutput")), "path", elsewhere);
        string[] before = OutputPaths(vm);

        to.IsSetSeparately.Should().BeTrue();
        to.CanAnswer.Should().BeFalse();
        to.Text = "typed anyway";
        fixture.Dialogs.OpenFolderResult = Photos;
        await to.BrowseCommand.ExecuteAsync(null);
        fixture.Dialogs.SaveFileResult = Path.Combine(fixture.Temp.Path, "job.ffpipe");
        await vm.SaveCommand.ExecuteAsync(null);

        OutputPaths(vm).Should().Equal(before);
        before[2].Should().Be(elsewhere);
        PipelineGraph saved = await PipelineSerializer.LoadAsync(fixture.Dialogs.SaveFileResult);
        saved.Nodes.Where(node => string.Equals(node.TypeKey, "FolderOutput", StringComparison.Ordinal)).Select(node => node.Config["path"].GetString()).Should().Equal(before);
    }

    [AvaloniaFact]
    public async Task An_edit_on_the_canvas_shows_in_the_box()
    {
        using MainWindowFixture fixture = await OpenAsync(VisualSession.WebExportTemplate);
        MainWindowViewModel vm = fixture.ViewModel;

        EditOnCanvas(vm, vm.Editor.Nodes.Single(IsType("ImageResize")), "width", 640);

        Question(vm, "Width").Text.Should().Be("640");
        vm.JobPage.WrittenFolders.Single().What.Should().Be("at most 640 px wide, converted to webp, without the location and camera data stored in the photo");
    }

    [AvaloniaFact]
    public async Task The_note_follows_the_output_mode()
    {
        using MainWindowFixture fixture = await OpenAsync(Versions);
        MainWindowViewModel vm = fixture.ViewModel;
        vm.JobPage.Note.Should().Be("DRY RUN lists the files first and writes nothing. Your originals are not changed.");

        EditOnCanvas(vm, vm.Editor.Nodes.Last(IsType("FolderOutput")), "mode", "move");

        vm.JobPage.Note.Should().Contain("IGNITE deletes an original").And.NotContain("not changed");
    }

    [AvaloniaFact]
    public async Task Answers_wait_while_a_run_is_going()
    {
        using MainWindowFixture fixture = await OpenAsync(Versions);
        MainWindowViewModel vm = fixture.ViewModel;
        PageQuestionViewModel from = Question(vm, "From");
        fixture.Dialogs.OpenFolderResult = Photos;

        vm.ExecutionLog.IsRunning = true;
        await from.BrowseCommand.ExecuteAsync(null);
        from.CanAnswer.Should().BeFalse();
        from.Text.Should().BeEmpty();

        vm.ExecutionLog.IsRunning = false;
        await from.BrowseCommand.ExecuteAsync(null);
        from.Text.Should().Be(Photos);
    }

    [AvaloniaFact]
    public async Task Text_the_pipeline_never_took_stops_a_run_and_goes_with_the_page()
    {
        using MainWindowFixture fixture = await OpenAsync(Versions);
        MainWindowViewModel vm = fixture.ViewModel;
        Question(vm, "From").Text = fixture.Temp.Path;
        Question(vm, "To").Text = fixture.Temp.OutputPath;
        PageQuestionViewModel web = Question(vm, "Web size");
        web.Text = "big";

        await vm.RunCommand.ExecuteAsync(null);

        fixture.RunnersAskedFor.Should().Be(0, "the box shows a size the pipeline does not hold");
        vm.JobPage.FirstProblem.Should().BeSameAs(web);
        vm.EditStepsCommand.Execute(null);
        vm.BackToPageCommand.Execute(null);
        web.Text.Should().Be("2048");
    }

    [AvaloniaFact]
    public async Task A_refusal_no_question_asks_about_leads_to_its_station()
    {
        using MainWindowFixture fixture = await OpenAsync(Versions);
        MainWindowViewModel vm = fixture.ViewModel;
        Question(vm, "From").Text = fixture.Temp.Path;
        Question(vm, "To").Text = fixture.Temp.OutputPath;
        PipelineNodeViewModel compress = vm.Editor.Nodes.Single(IsType("ImageCompress"));
        EditOnCanvas(vm, compress, "quality", 500);

        await vm.DryRunCommand.ExecuteAsync(null);

        fixture.RunnersAskedFor.Should().Be(0);
        vm.IsPageOpen.Should().BeFalse();
        vm.Editor.SelectedNode.Should().BeSameAs(compress);
        vm.ExecutionLog.ErrorEntries.Should().ContainSingle().Which.Reason.Should().StartWith("Image Compress: 'quality' must be between 1 and 100");
        compress.ValidationMessage.Should().Contain("'quality' must be between 1 and 100");
    }

    [AvaloniaFact]
    public async Task Refusals_read_as_the_page_asks_and_the_rest_as_their_station_says()
    {
        using MainWindowFixture fixture = await OpenAsync(Versions);
        MainWindowViewModel vm = fixture.ViewModel;
        Question(vm, "Thumbnail size").Text = "0";
        EditOnCanvas(vm, vm.Editor.Nodes.Single(IsType("ImageCompress")), "quality", 500);

        await vm.DryRunCommand.ExecuteAsync(null);

        vm.IsPageOpen.Should().BeTrue("a question of the page can be answered first");
        string?[] rows = vm.ExecutionLog.ErrorEntries.Select(row => row.Reason).ToArray();
        rows.Should().HaveCount(4).And.Contain(["From: Choose the folder to read from.", "To: Choose the folder to save to.", "Thumbnail size: Write a size in pixels, from 1 to 32768."]);
        rows.Should().ContainSingle(row => row!.StartsWith("Image Compress: 'quality'", StringComparison.Ordinal));
        vm.ExecutionLog.ErrorCount.Should().Be(4);
        vm.ExecutionLog.Summary.Should().Be($"Execution failed: {string.Join(Environment.NewLine, rows)}");

        vm.EditStepsCommand.Execute(null);
        await vm.DryRunCommand.ExecuteAsync(null);

        vm.ExecutionLog.ErrorEntries.Select(row => row.Reason).Should().OnlyContain(reason => reason!.StartsWith("Folder ", StringComparison.Ordinal) || reason.StartsWith("Image ", StringComparison.Ordinal), "the canvas shows stations");
    }

    [AvaloniaFact]
    public async Task Pages_open_with_templates_and_files_that_have_one()
    {
        using MainWindowFixture fixture = await OpenAsync(Versions);
        MainWindowViewModel vm = fixture.ViewModel;
        vm.IsPageOpen.Should().BeTrue();
        string saved = Path.Combine(fixture.Temp.Path, "job.ffpipe");
        await PipelineSerializer.SaveAsync(vm.Editor.BuildGraph(), saved);

        await vm.NewCommand.ExecuteAsync(null);
        vm.IsPageOpen.Should().BeFalse();
        vm.BackToPageCommand.CanExecute(null).Should().BeFalse();

        await vm.OpenRecentCommand.ExecuteAsync(saved);
        vm.IsPageOpen.Should().BeTrue();

        await vm.LoadTemplateCommand.ExecuteAsync("bulk-image-compress");
        vm.IsPageOpen.Should().BeFalse("this template has no page");
    }

    [AvaloniaFact]
    public async Task Only_the_station_that_changed_is_checked_again()
    {
        var registry = NodeRegistry.CreateDefault(NullLoggerFactory.Instance);
        using MainWindowFixture fixture = await OpenAsync(Versions);
        EditorViewModel editor = fixture.ViewModel.Editor;
        IReadOnlyList<GraphIssue> before = editor.SettingRefusals();

        Question(fixture.ViewModel, "From").Text = Photos;
        IReadOnlyList<GraphIssue> after = editor.SettingRefusals();

        before.Should().HaveCount(4);
        after.Should().HaveCount(3);
        after.Should().OnlyContain(issue => before.Any(old => ReferenceEquals(old, issue)), "a kept finding is the same object, a new check makes a new one");
        NodeConfigCheck.Check(editor.BuildGraph(), registry).Should().Equal(after);
    }

    /// <summary>
    /// Reading a network folder that does not answer holds up the window, so page and canvas read folders only when a run
    /// is started, and while the refusal that came of it is on show.
    /// </summary>
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Edits_ask_the_disk_only_while_a_refusal_of_the_folders_is_on_show(bool onPage)
    {
        using MainWindowFixture fixture = await OpenAsync("photo-import-by-date");
        MainWindowViewModel vm = fixture.ViewModel;
        int asked = 0;
        vm.Editor.FolderCheck = (graph, registry) =>
        {
            asked++;
            return FolderPatternCheck.Check(graph, registry);
        };
        string folder = Directory.CreateDirectory(Path.Combine(fixture.Temp.Path, "in")).FullName;
        PipelineNodeViewModel input = vm.Editor.Nodes.Single(n => n.TypeKey is "FolderInput");
        PipelineNodeViewModel output = vm.Editor.Nodes.Single(n => n.TypeKey is "FolderOutput");
        Set(input, "path", folder);
        Set(input, "recursive", true);
        Set(output, "path", folder);
        Set(vm.Editor.Nodes.First(n => n.TypeKey is "RenamePattern"), "pattern", "new/{name}{ext}");
        if (!onPage)
        {
            vm.EditStepsCommand.Execute(null);
        }

        vm.IsPageOpen.Should().Be(onPage);
        asked.Should().Be(0, "no run was started");
        output.ValidationMessage.Should().BeNull();

        await vm.RunCommand.ExecuteAsync(null);
        asked.Should().Be(1);
        fixture.RunnersAskedFor.Should().Be(0);
        output.ValidationMessage.Should().StartWith("The results go into the input folder");
        (vm.JobPage.FirstProblem is not null).Should().Be(onPage);

        Set(input, "filter", "*.txt");
        asked.Should().Be(2, "the refusal is on show");
        output.ValidationMessage.Should().NotBeNull();

        Set(output, "path", Path.Combine(fixture.Temp.Path, "out"));
        asked.Should().Be(3);
        output.ValidationMessage.Should().BeNull();
        vm.JobPage.FirstProblem.Should().BeNull();

        Set(output, "path", folder);
        asked.Should().Be(3, "the refusal had gone");

        void Set(PipelineNodeViewModel node, string key, object value) =>
            vm.Editor.UndoRedo.Execute(new ChangeConfigCommand(
                node.Config, key, node.Config.TryGetValue(key, out JsonElement old) ? old : default, JsonSerializer.SerializeToElement(value), node.Config.ContainsKey(key), key));
    }

    private static async Task<MainWindowFixture> OpenAsync(string template)
    {
        MainWindowFixture fixture = await MainWindowFixture.CreateAsync();
        await fixture.ViewModel.LoadTemplateCommand.ExecuteAsync(template);
        return fixture;
    }

    private static PageQuestionViewModel Question(MainWindowViewModel vm, string label) =>
        vm.JobPage.Questions.Single(question => string.Equals(question.Label, label, StringComparison.Ordinal));

    private static string[] OutputPaths(MainWindowViewModel vm) => vm.Editor.Nodes
        .Where(node => string.Equals(node.TypeKey, "FolderOutput", StringComparison.Ordinal))
        .Select(node => node.Config["path"].GetString()!)
        .ToArray();

    private static Func<PipelineNodeViewModel, bool> IsType(string typeKey) => node => string.Equals(node.TypeKey, typeKey, StringComparison.Ordinal);

    // As the inspector does it: the setting changes, and the change goes into the history.
    private static void EditOnCanvas(MainWindowViewModel vm, PipelineNodeViewModel node, string key, object value)
    {
        bool existed = node.Config.TryGetValue(key, out JsonElement before);
        vm.Editor.UndoRedo.Execute(new FlowForge.UI.UndoRedo.Commands.ChangeConfigCommand(
            node.Config, key, before, JsonSerializer.SerializeToElement(value), existed, $"Change {key}"));
    }
}
