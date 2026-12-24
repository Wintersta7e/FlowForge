using Avalonia.Headless.XUnit;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FlowForge.Tests.Visual;
using FlowForge.UI.ViewModels;
using FluentAssertions;

namespace FlowForge.Tests.ViewModels;

[Collection(VisualCollection.Name)]
public sealed class RunCheckTests
{
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_opened_file_with_values_no_step_can_use_is_refused_and_left_as_it_is(bool dryRun)
    {
        using MainWindowFixture fixture = await MainWindowFixture.CreateAsync();
        MainWindowViewModel vm = fixture.ViewModel;
        string file = Path.Combine(fixture.Temp.Path, "refused.ffpipe");
        await PipelineSerializer.SaveAsync(
            PipelineBuilder.New()
                .AddSource("FolderInput", new { path = fixture.Temp.Path })
                .AddTransform("ImageResize", new { width = 50, mode = "exact" })
                .AddTransform("ImageConvert", new { format = "bmp" })
                .AddOutput("FolderOutput", new { path = fixture.Temp.OutputPath })
                .Build(),
            file);
        byte[] before = await File.ReadAllBytesAsync(file);
        await vm.OpenRecentCommand.ExecuteAsync(file);

        await (dryRun ? vm.DryRunCommand : vm.RunCommand).ExecuteAsync(null);

        fixture.RunnersAskedFor.Should().Be(0);
        vm.ExecutionLog.ErrorEntries.Select(entry => entry.Reason).Should().BeEquivalentTo(
            "Image Resize: 'exact' is not a way to resize. Pick max, min, crop, pad or stretch under Resize Mode ('mode' in the pipeline file).",
            "Image Convert: 'bmp' is not a format it can write. Pick jpg, jpeg, png, webp or tiff under Target Format ('format' in the pipeline file).");
        vm.Editor.Nodes[1].Config["mode"].GetString().Should().Be("exact");
        vm.Editor.Nodes[2].Config["format"].GetString().Should().Be("bmp");
        (await File.ReadAllBytesAsync(file)).Should().Equal(before);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Nothing_starts_while_folders_are_missing_and_each_is_named(bool dryRun)
    {
        using MainWindowFixture fixture = await MainWindowFixture.CreateAsync();
        MainWindowViewModel vm = fixture.ViewModel;
        await vm.LoadTemplateCommand.ExecuteAsync(VisualSession.WebExportTemplate);

        await (dryRun ? vm.DryRunCommand : vm.RunCommand).ExecuteAsync(null);

        fixture.RunnersAskedFor.Should().Be(0, "a refused run never reaches the runner");
        vm.ExecutionLog.IsRunning.Should().BeFalse();
        vm.ExecutionLog.IsErrorsTabSelected.Should().BeTrue();
        vm.ExecutionLog.ErrorCount.Should().Be(2, "the source folder and the destination folder are both missing");
    }
}
