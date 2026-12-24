using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using FlowForge.Tests.Helpers;
using FlowForge.UI.ViewModels;
using FlowForge.UI.Views;
using FluentAssertions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Visual;

/// <summary>A run whose working copies may not fit on their drive says so in the window, not only in the log file.</summary>
[Collection(VisualCollection.Name)]
public sealed class RoomWarningTests
{
    private static readonly Size Smallest = new(900, 560);
    private static readonly TimeSpan RunDeadline = TimeSpan.FromSeconds(60);

    private readonly ITestOutputHelper _output;

    public RoomWarningTests(ITestOutputHelper output) => _output = output;

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Too_little_room_is_said_during_and_after_the_run(bool onPage)
    {
        using var gate = new RunGate();
        using var session = VisualSession.Open(_output, Smallest, gate, freeSpace: _ =>
        {
            // The run stops at the next line it logs, after it has reported the missing room.
            gate.Arm();
            return 0;
        });
        MainWindowViewModel vm = session.ViewModel;
        OpenVersions(session);
        vm.IsPageOpen = onPage;

        vm.RunCommand.Execute(null);
        session.RenderUntil(() => gate.IsHolding && vm.ExecutionLog.RoomWarning is not null, RunDeadline, "the run held after the warning");
        vm.ExecutionLog.IsRunning.Should().BeTrue();
        ShouldShowWarning(session);

        gate.Release();
        session.RenderUntil(() => !vm.ExecutionLog.IsRunning, RunDeadline, "the run ended");
        vm.ExecutionLog.Summary.Should().StartWith("Run complete");
        session.Pump();
        ShouldShowWarning(session);
        if (!onPage)
        {
            return;
        }

        using (WriteableBitmap frame = session.Capture(VisualFrames.RoomWarning))
        {
            frame.PixelSize.Width.Should().Be(900);
        }

        PixelRect page = session.BoundsInWindow(session.Window.GetVisualDescendants().OfType<JobPageView>().Single());
        foreach (string id in new[] { "PageDryRun", "PageIgnite" })
        {
            page.Contains(session.BoundsInWindow(session.ById<Button>(id))).Should().BeTrue("{0} stays in reach", id);
        }

        // A dry run copies nothing, so it takes the warning of the run before away and brings none of its own.
        vm.DryRunCommand.Execute(null);
        session.RenderUntil(() => vm.ExecutionLog.IsPreviewShown && !vm.ExecutionLog.IsRunning, RunDeadline, "the dry run ended");
        session.Pump();
        vm.ExecutionLog.RoomWarning.Should().BeNull();
        session.ById<TextBlock>("RoomWarning").IsEffectivelyVisible.Should().BeFalse();
    }

    [AvaloniaFact]
    public void Enough_room_says_nothing_and_another_pipeline_clears_the_warning()
    {
        long free = 0;
        using var session = VisualSession.Open(_output, freeSpace: _ => free);
        MainWindowViewModel vm = session.ViewModel;
        OpenVersions(session);

        Run(session);
        vm.ExecutionLog.RoomWarning.Should().NotBeNull();
        vm.NewCommand.Execute(null);
        vm.ExecutionLog.RoomWarning.Should().BeNull("another pipeline takes the place of the one it was about");

        free = long.MaxValue;
        OpenVersions(session);
        Run(session);
        vm.ExecutionLog.RoomWarning.Should().BeNull();
    }

    private static void Run(VisualSession session)
    {
        ExecutionLogViewModel log = session.ViewModel.ExecutionLog;
        session.ViewModel.RunCommand.Execute(null);
        session.RenderUntil(() => !log.IsRunning && log.Summary is not null, RunDeadline, "the run ended");
        log.Summary.Should().StartWith("Run complete");
        session.Pump();
    }

    private void ShouldShowWarning(VisualSession session)
    {
        TextBlock warning = session.ById<TextBlock>("RoomWarning");
        _output.WriteLine($"[room] '{warning.Text}' lines={warning.TextLayout.TextLines.Count}");
        warning.Text.Should().StartWith("This run may need up to ").And.Contain($"'{session.Temp.StagingRoot}'").And.EndWith("fails and is not saved.");
        session.InsideClient("RoomWarning", warning).Should().BeTrue();
        warning.TextLayout.TextLines.Should().NotContain(line => line.HasCollapsed, "the sentence is there in full");
        warning.TextLayout.Height.Should().BeLessThanOrEqualTo(warning.Bounds.Height + 0.5, "every line has room");
    }

    private static void OpenVersions(VisualSession session)
    {
        string input = Path.Combine(session.Temp.Path, "photos");
        TestFileFactory.CreateTestImage(Path.Combine(Directory.CreateDirectory(input).FullName, "holiday.jpg"), 60, 40);
        session.ViewModel.LoadTemplateCommand.Execute("photo-versions");
        session.RenderUntil(() => session.ViewModel.IsPageOpen && Boxes(session, "To").Any(box => box.Bounds.Width > 0), "the page");
        Type(session, "From", input);
        Type(session, "To", Path.Combine(session.Temp.Path, "export"));
    }

    private static IEnumerable<TextBox> Boxes(VisualSession session, string label) => session.Window.GetVisualDescendants().OfType<TextBox>()
        .Where(box => box.IsEffectivelyVisible && string.Equals(AutomationProperties.GetName(box), label, StringComparison.Ordinal));

    private static void Type(VisualSession session, string label, string text)
    {
        TextBox box = Boxes(session, label).Single();
        box.Focus();
        box.SelectAll();
        session.Window.KeyTextInput(text);
        session.Pump();
        box.Text.Should().Be(text);
    }
}
