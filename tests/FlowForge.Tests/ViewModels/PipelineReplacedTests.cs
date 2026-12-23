using Avalonia.Headless.XUnit;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FlowForge.Tests.Visual;
using FlowForge.UI.ViewModels;
using FluentAssertions;

namespace FlowForge.Tests.ViewModels;

[Collection(VisualCollection.Name)]
public sealed class PipelineReplacedTests
{
    [AvaloniaTheory]
    [InlineData("New")]
    [InlineData("Open")]
    [InlineData("Open recent")]
    [InlineData("Template")]
    public async Task Another_pipeline_takes_the_results_of_the_one_before_with_it(string command)
    {
        using MainWindowFixture fixture = await MainWindowFixture.CreateAsync();
        MainWindowViewModel vm = fixture.ViewModel;
        string other = await SaveOtherAsync(fixture);
        ShowResults(vm);

        await ReplaceAsync(vm, command, other);

        vm.ExecutionLog.Summary.Should().BeNull();
        vm.ExecutionLog.IsPreviewShown.Should().BeFalse();
        vm.ExecutionLog.ErrorEntries.Should().BeEmpty();
    }

    [AvaloniaFact]
    public async Task A_file_that_cannot_be_opened_leaves_the_pipeline_and_its_results()
    {
        using MainWindowFixture fixture = await MainWindowFixture.CreateAsync();
        MainWindowViewModel vm = fixture.ViewModel;
        ShowResults(vm);
        fixture.Temp.CreateFiles("broken.ffpipe");
        fixture.Dialogs.OpenFileResult = Path.Combine(fixture.Temp.Path, "broken.ffpipe");

        await vm.OpenCommand.ExecuteAsync(null);

        vm.ExecutionLog.Summary.Should().StartWith("Failed to open");
        vm.ExecutionLog.ErrorEntries.Should().ContainSingle();
    }

    [AvaloniaFact]
    public async Task Editing_and_undoing_keep_the_results()
    {
        using MainWindowFixture fixture = await MainWindowFixture.CreateAsync();
        MainWindowViewModel vm = fixture.ViewModel;
        ShowResults(vm);

        vm.Editor.AddNode("FolderInput", default, vm.Registry);
        vm.UndoCommand.Execute(null);

        vm.ExecutionLog.Summary.Should().Be("results");
        vm.ExecutionLog.ErrorEntries.Should().ContainSingle();
    }

    private static void ShowResults(MainWindowViewModel vm)
    {
        vm.ExecutionLog.RecordRunError("a line of the job before");
        vm.ExecutionLog.FinishPreview("results");
    }

    private static async Task<string> SaveOtherAsync(MainWindowFixture fixture)
    {
        string other = Path.Combine(fixture.Temp.Path, "other.ffpipe");
        await PipelineSerializer.SaveAsync(PipelineBuilder.New().AddSource("FolderInput", new { path = fixture.Temp.Path }).Build(), other);
        fixture.Dialogs.OpenFileResult = other;
        return other;
    }

    private static Task ReplaceAsync(MainWindowViewModel vm, string command, string other) => command switch
    {
        "New" => vm.NewCommand.ExecuteAsync(null),
        "Open" => vm.OpenCommand.ExecuteAsync(null),
        "Open recent" => vm.OpenRecentCommand.ExecuteAsync(other),
        _ => vm.LoadTemplateCommand.ExecuteAsync(VisualSession.WebExportTemplate),
    };
}
