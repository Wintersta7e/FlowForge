using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FlowForge.UI.UndoRedo.Commands;
using FlowForge.UI.ViewModels;
using FlowForge.UI.Views;
using FluentAssertions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Visual;

/// <summary>
/// The toolbar: Undo and Redo enabled only while the history has a step to take, with a
/// tooltip naming that step, and drawn dimmed rather than filled while disabled; the open
/// file's folder and name with its full path on hover; and the build's version.
/// </summary>
[Collection(VisualCollection.Name)]
public sealed class ToolbarTests
{
    private const int ColourTolerance = 8;
    private const string DocumentSlotId = "ToolbarDocumentPath";
    private const string HelpButtonName = "Keyboard Shortcuts";
    private const string LongFolder = "pictures-from-the-old-camera-that-nobody-has-sorted-yet";

    private readonly ITestOutputHelper _output;

    public ToolbarTests(ITestOutputHelper output) => _output = output;

    [AvaloniaFact]
    public void UndoRedo_FollowHistory()
    {
        using var session = VisualSession.Open(_output);
        EditorViewModel editor = session.ViewModel.Editor;
        Button undo = session.ButtonNamed("Undo");
        Button redo = session.ButtonNamed("Redo");

        PrintState("fresh", undo, redo);
        undo.IsEffectivelyEnabled.Should().BeFalse("a fresh session has nothing to undo");
        redo.IsEffectivelyEnabled.Should().BeFalse("a fresh session has nothing to redo");

        var definition = new NodeDefinition { TypeKey = "RenamePattern", Position = new CanvasPosition(120, 80) };
        var add = new AddNodeCommand(editor.Nodes, new PipelineNodeViewModel(definition, session.ViewModel.Registry));
        editor.UndoRedo.Execute(add);
        session.RenderUntil(() => undo.IsEffectivelyEnabled, "Undo enabled after an edit");
        PrintState("edited", undo, redo);
        (ToolTip.GetTip(undo) as string).Should().Contain(add.Description);
        redo.IsEffectivelyEnabled.Should().BeFalse("nothing has been undone");

        session.Click(undo);
        session.RenderUntil(() => redo.IsEffectivelyEnabled, "Redo enabled after Undo");
        PrintState("undone", undo, redo);
        editor.Nodes.Should().BeEmpty();
        (ToolTip.GetTip(redo) as string).Should().Contain(add.Description);
        undo.IsEffectivelyEnabled.Should().BeFalse("the only edit has been undone");
    }

    [AvaloniaFact]
    public void DisabledUndo_LooksIdleWithADimmedIcon()
    {
        using var session = VisualSession.Open(_output);
        Button undo = session.ButtonNamed("Undo");
        Button save = session.ButtonNamed("Save");
        session.RenderUntil(() => !undo.IsEffectivelyEnabled && save.IsEffectivelyEnabled, "Undo disabled, Save enabled");
        using WriteableBitmap frame = session.Capture(VisualFrames.ToolbarUndoDisabled);

        (PixelRect undoBand, Color undoBackground, Color undoIcon) = Paint(session, frame, undo);
        (PixelRect saveBand, Color saveBackground, Color saveIcon) = Paint(session, frame, save);
        _output.WriteLine($"tolerance={ColourTolerance} undo band={undoBand} background={undoBackground} icon-brightest={undoIcon}");
        _output.WriteLine($"save band={saveBand} background={saveBackground} icon-brightest={saveIcon}");

        WithinTolerance(undoBackground, saveBackground).Should().BeTrue("a disabled toolbar button keeps the idle button's background");
        Brightness(undoIcon).Should().BeLessThan(Brightness(saveIcon), "a disabled toolbar button dims its icon");
    }

    // The mark is drawn again in the view, since the app reads no SVG, so it is held to the icon's 32 px picture. Two
    // renderers never agree on every edge pixel, so the mean is compared, and the pixels that are clearly another colour.
    [AvaloniaFact]
    public void Mark_is_the_picture_of_the_app_icon()
    {
        using var session = VisualSession.Open(_output);
        List<Color> icon = IconFile.Read(RepoRoot.Combine("src", "FlowForge.UI", "Assets", "icon.ico"))
            .Single(picture => picture.ListedSize == 32).BitmapPixels();
        PixelRect bounds = session.BoundsInWindow(session.ById<Canvas>("ToolbarMark"));
        session.Pump();
        using WriteableBitmap frame = session.Window.CaptureRenderedFrame()!;
        List<Color> mark = session.Pixels(frame, bounds);

        bounds.Size.Should().Be(new PixelSize(32, 32), "the drawing's edges lie on whole pixels at that size only");
        var differences = icon.Zip(mark).Where(pair => pair.First.A == 255)
            .Select(pair => Math.Abs(pair.First.R - pair.Second.R) + Math.Abs(pair.First.G - pair.Second.G) + Math.Abs(pair.First.B - pair.Second.B))
            .ToList();
        int other = differences.Count(difference => difference > 90);
        _output.WriteLine($"bounds={bounds} compared={differences.Count} mean={differences.Average():0.00} largest={differences.Max()} other-colour={other}");

        differences.Should().HaveCountGreaterThan(800);
        differences.Average().Should().BeLessThan(8);
        other.Should().BeLessThan(10);
    }

    [AvaloniaFact]
    public void VersionLabel_ShowsInToolbar()
    {
        using var session = VisualSession.Open(_output);
        ToolbarView toolbar = session.Window.GetVisualDescendants().OfType<ToolbarView>().Single();
        string label = session.ViewModel.VersionLabel;

        var shown = toolbar.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.IsEffectivelyVisible && string.Equals(t.Text, label, StringComparison.Ordinal))
            .ToList();
        bool bound = shown.Count == 1 && BindingOperations.GetBindingExpressionBase(shown[0], TextBlock.TextProperty) is not null;
        _output.WriteLine($"label='{label}' matches={shown.Count} bound={bound} toolbar=[{string.Join(" | ", session.ShownText(toolbar))}]");

        shown.Should().ContainSingle("the toolbar shows the version label once");
        bound.Should().BeTrue("the label follows the build's version rather than a fixed number");
    }

    [AvaloniaFact]
    public void PathSlot_FitsAndShowsFullPath()
    {
        using var session = VisualSession.Open(_output);
        MainWindowViewModel vm = session.ViewModel;
        Button help = session.ButtonNamed(HelpButtonName);
        Control slot = session.ById<Control>(DocumentSlotId);

        PrintSlot("untitled", session, slot);
        session.ShownText(slot).Should().Equal(["untitled.ffpipe"], "an untitled pipeline shows the default name and no folder");
        vm.DocumentFolder.Should().BeEmpty();
        ToolTip.GetTip(slot).Should().Be("untitled.ffpipe", "a narrow toolbar trims this name too");
        vm.UnsavedFileName = "several-versions.ffpipe";
        ToolTip.GetTip(slot).Should().Be("several-versions.ffpipe");
        vm.UnsavedFileName = "untitled.ffpipe";

        string name = string.Concat(Enumerable.Repeat("long-file-name-", 8))[..113] + ".ffpipe";
        string path = Path.Combine(session.Temp.Path, name);
        vm.CurrentFilePath = path;
        session.RenderUntil(() => session.ShownText(slot).Contains(name, StringComparer.Ordinal), "the open file's name in the slot");

        PrintSlot($"open name-length={name.Length}", session, slot);
        session.ShownText(slot).Should().BeEquivalentTo($"/{Path.GetFileName(session.Temp.Path)}/", name);
        (ToolTip.GetTip(slot) as string).Should().Be(path, "hovering the slot shows the full path");
        session.InsideClient(HelpButtonName, help).Should().BeTrue("a long file name is trimmed, not pushing the toolbar off screen");
        TextBlock sourceCount = session.ById<TextBlock>("ToolbarSourceCount");
        sourceCount.IsEffectivelyVisible.Should().BeTrue("the live counts show at the default size");

        var minimum = new Size(session.Window.MinWidth, session.Window.MinHeight);
        session.Window.Width = minimum.Width;
        session.Window.Height = minimum.Height;
        session.RenderUntil(() => session.Window.ClientSize == minimum, "the window at its minimum size");

        PrintSlot($"open at {minimum}", session, slot);
        (ToolTip.GetTip(slot) as string).Should().Be(path);
        session.InsideClient(HelpButtonName, help).Should().BeTrue("the shortcuts button stays on screen at the window's minimum size");
        sourceCount.IsEffectivelyVisible.Should().BeFalse("the live counts give way to the run controls in a narrow window");
    }

    [AvaloniaTheory]
    [InlineData(LongFolder, "old.ffpipe")]
    [InlineData(LongFolder, "photos-of-the-summer-by-the-lake-sorted-by-day-and-then-by-hour.ffpipe")]
    [InlineData("jobs", "photos-of-the-summer-by-the-lake-sorted-by-day-and-then-by-hour.ffpipe")]
    [InlineData("jobs", "old.ffpipe")]
    [InlineData(null, "untitled.ffpipe")]
    public void Path_gives_way_folder_first_and_stays_clear_of_the_icons(string? folder, string name)
    {
        using var session = VisualSession.Open(_output);
        MainWindowViewModel vm = session.ViewModel;
        Control slot = session.ById<Control>(DocumentSlotId);
        Button firstIcon = session.ButtonNamed("New Pipeline");
        Button help = session.ButtonNamed(HelpButtonName);
        vm.CurrentFilePath = folder is null ? null : Path.Combine(session.Temp.Path, folder, name);
        vm.Editor.AddNode("Filter", new Point(80, 160), vm.Registry);

        // From the smallest window up, both sides of every width at which something in the bar gives way.
        foreach (int width in new[] { 900, 950, 1000, 1049, 1050, 1100, 1150, 1199, 1200, 1300, 1400 })
        {
            session.Window.Width = width;
            session.RenderUntil(() => (int)session.Window.ClientSize.Width == width, $"the window {width} wide");
            foreach ((bool running, bool demo) in new[] { (false, false), (true, false), (false, true) })
            {
                vm.ExecutionLog.IsRunning = running;
                vm.IsDemoMode = demo;
                session.Pump();
                PixelRect icons = session.BoundsInWindow(firstIcon);
                var texts = slot.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).ToList();
                TextBlock shownName = texts.Single(text => string.Equals(text.Text, name, StringComparison.Ordinal));
                TextBlock mark = texts.Single(text => string.Equals(text.Text, " *", StringComparison.Ordinal));
                TextBlock? shownFolder = texts.SingleOrDefault(text => text.Text!.StartsWith('/'));
                string state = $"{width} px, running={running}, demo={demo}: folder='{(shownFolder is null ? null : Drawn(shownFolder))}' name='{Drawn(shownName)}'";
                _output.WriteLine($"{state} at {session.BoundsInWindow(shownName)}, mark at {session.BoundsInWindow(mark)}, icons from {icons.X}");

                texts.Should().OnlyContain(text => session.BoundsInWindow(text).Right <= icons.X, state);
                texts.Should().OnlyContain(text => string.IsNullOrWhiteSpace(Drawn(text)) || text.TextLayout.Width <= text.Bounds.Width + 1, "what is left of a text is drawn whole; {0}", state);
                session.InsideClient(HelpButtonName, help).Should().BeTrue(state);
                Drawn(mark).Should().Be(" *", state);
                session.BoundsInWindow(mark).X.Should().BeGreaterThanOrEqualTo(session.BoundsInWindow(shownName).Right - 1, state);
                Drawn(shownName).Length.Should().BeGreaterThanOrEqualTo(Math.Min(name.Length, 12), state);
                if (!string.Equals(Drawn(shownName), name, StringComparison.Ordinal))
                {
                    Drawn(shownName).Should().EndWith("\u2026", state);
                    (shownFolder is null ? string.Empty : Drawn(shownFolder)).Length.Should().BeLessThanOrEqualTo(1, "the folder goes before a letter of the name does; {0}", state);
                }
                else if (shownFolder is not null && Drawn(shownFolder).Length > 1)
                {
                    Drawn(shownFolder).Should().EndWith("/", state);
                }
            }

            vm.IsDemoMode = false;
            if (width is 900 or 1100 && string.Equals(folder, LongFolder, StringComparison.Ordinal) && name.Length < 12)
            {
                session.Pump();
                session.Capture(width == 900 ? VisualFrames.MinToolbarLongPath : VisualFrames.ToolbarLongPath).Dispose();
            }
        }

        ToolTip.GetTip(slot).Should().Be(vm.CurrentFilePath ?? name);
        vm.UndoCommand.Execute(null);
        session.Pump();
        session.ShownText(slot).Should().NotContain(" *", "nothing is unsaved any more");
    }

    // What is left of a text after it was shortened.
    private static string Drawn(TextBlock text) =>
        string.Concat(text.TextLayout.TextLines.SelectMany(line => line.TextRuns).Select(run => run.Text.ToString()));

    // The left padding of a toolbar button, clear of its icon, and the brightest pixel of its icon.
    private static (PixelRect Band, Color Background, Color Icon) Paint(VisualSession session, WriteableBitmap frame, Button button)
    {
        PixelRect bounds = session.BoundsInWindow(button);
        var band = new PixelRect(bounds.X + 2, bounds.Y + 4, 4, bounds.Height - 8);
        PathIcon icon = button.GetVisualDescendants().OfType<PathIcon>().Single();
        Color brightest = session.Pixels(frame, session.BoundsInWindow(icon)).MaxBy(Brightness);
        return (band, session.MeanColour(frame, band), brightest);
    }

    private static int Brightness(Color colour) => colour.R + colour.G + colour.B;

    private static bool WithinTolerance(Color actual, Color expected) =>
        Math.Abs(actual.R - expected.R) <= ColourTolerance
        && Math.Abs(actual.G - expected.G) <= ColourTolerance
        && Math.Abs(actual.B - expected.B) <= ColourTolerance;

    private void PrintState(string state, Button undo, Button redo) =>
        _output.WriteLine(
            $"{state}: undo enabled={undo.IsEffectivelyEnabled} tip='{ToolTip.GetTip(undo)}' " +
            $"redo enabled={redo.IsEffectivelyEnabled} tip='{ToolTip.GetTip(redo)}'");

    private void PrintSlot(string state, VisualSession session, Control slot) =>
        _output.WriteLine(
            $"{state}: slot=[{string.Join(" | ", session.ShownText(slot))}] bounds={session.BoundsInWindow(slot)} " +
            $"tip='{ToolTip.GetTip(slot)}' folder='{session.ViewModel.DocumentFolder}' name='{session.ViewModel.DocumentName}'");
}
