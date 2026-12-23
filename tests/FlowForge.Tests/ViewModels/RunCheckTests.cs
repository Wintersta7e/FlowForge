using Avalonia.Headless.XUnit;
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
