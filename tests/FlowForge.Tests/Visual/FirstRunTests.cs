using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FlowForge.Tests.Helpers;
using FlowForge.UI.ViewModels;
using FluentAssertions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Visual;

/// <summary>
/// The way a new user goes, with the mouse and the keyboard only: start screen, card, two folders, DRY RUN, IGNITE,
/// and IGNITE once more. The view models are read, never called.
/// </summary>
[Collection(VisualCollection.Name)]
public sealed class FirstRunTests
{
    private static readonly TimeSpan RunDeadline = TimeSpan.FromSeconds(60);

    private static readonly string[] Versions = ["full", "web", "thumbs"];

    private readonly ITestOutputHelper _output;

    public FirstRunTests(ITestOutputHelper output) => _output = output;

    [AvaloniaFact]
    public void Three_photos_become_nine_files_once()
    {
        using var session = VisualSession.Open(_output);
        string photos = Path.Combine(session.Temp.Path, "photos");
        string export = Path.Combine(session.Temp.Path, "export");
        TestFileFactory.CreatePhoto(Path.Combine(photos, "harbour.jpg"), 2400, 1600, seed: 1);
        TestFileFactory.CreatePhoto(Path.Combine(photos, "lighthouse.jpg"), 1000, 1500, seed: 2);
        TestFileFactory.CreateTestPng(Path.Combine(photos, "stamp.png"), 300, 200);
        string[] names = ["harbour.jpg", "lighthouse.jpg", "stamp.png"];
        var originals = TreeSnapshot.Take(photos);

        session.RenderUntil(() => session.TemplateCards().Count > 0, "the start screen");
        session.Click(session.TemplateCards().Single(card => session.ShownText(card).Contains("Several versions", StringComparer.Ordinal)));
        session.RenderUntil(() => Boxes(session, "To").Any(), "the page");
        Answer(session, "From", photos);
        Answer(session, "To", export);

        Start(session, "PageDryRun", "Dry run");
        Summary(session).Should().Be("Dry run: 3 photos, 9 files would be written, 6 checked at the run");
        ShouldList(session.ViewModel.ExecutionLog.Entries, names, reason: null);
        Directory.Exists(export).Should().BeFalse("a dry run writes nothing");

        Start(session, "PageIgnite", "Run complete");
        Summary(session).Should().StartWith("Run complete: 3 files, 9 OK, 0 failed, 0 skipped (");
        ShouldList(session.ViewModel.ExecutionLog.Entries, names, reason: null);
        Directory.GetFiles(export, "*", SearchOption.AllDirectories).Should().HaveCount(9);
        foreach (string name in names)
        {
            File.ReadAllBytes(Path.Combine(export, "full", name)).Should().Equal(File.ReadAllBytes(Path.Combine(photos, name)));
        }

        string[] sizes = [.. Versions.SelectMany(version => names.Select(name => $"{version}: {SizeOf(Path.Combine(export, version, name))}"))];
        _output.WriteLine($"[first run] {string.Join(" | ", sizes)}");
        sizes.Should().Equal(
            "full: 2400x1600", "full: 1000x1500", "full: 300x200",
            "web: 2048x1365", "web: 1000x1500", "web: 300x200",
            "thumbs: 400x267", "thumbs: 267x400", "thumbs: 300x200");
        var written = TreeSnapshot.Take(export);

        Start(session, "PageIgnite", "Run complete: 3 files, 0 OK");
        Summary(session).Should().StartWith("Run complete: 3 files, 0 OK, 0 failed, 9 skipped, 9 of them already there (");
        session.ViewModel.ExecutionLog.Entries.Should().BeEmpty();
        ShouldList(session.ViewModel.ExecutionLog.WarningEntries, names, "already there with the same content");
        session.Click(session.Window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.IsEffectivelyVisible && text.Text is "Skipped"));
        session.RenderUntil(() => session.ShownText(session.Window).Contains("already there with the same content", StringComparer.Ordinal), "the rows of the files already there");
        TreeSnapshot.AssertUnchanged(written, TreeSnapshot.Take(export), _output, "results after the second run");
        TreeSnapshot.AssertUnchanged(originals, TreeSnapshot.Take(photos), _output, "originals after both runs");
    }

    // One row per photo and version, photo by photo.
    private static void ShouldList(IEnumerable<FileJobLogEntryViewModel> rows, string[] names, string? reason) =>
        rows.Select(row => (row.SourceText, row.DestinationText, row.Reason)).Should().Equal(
            names.SelectMany(name => Versions.Select(version => (name, (string?)Path.Combine(version, name), reason))));

    private static string SizeOf(string picture)
    {
        SixLabors.ImageSharp.ImageInfo info = SixLabors.ImageSharp.Image.Identify(picture);
        return $"{info.Width}x{info.Height}";
    }

    private static string? Summary(VisualSession session) => session.ById<TextBlock>("RunSummary").Text;

    private static IEnumerable<TextBox> Boxes(VisualSession session, string label) => session.Window.GetVisualDescendants().OfType<TextBox>()
        .Where(box => box.IsEffectivelyVisible && box.Bounds.Width > 0 && string.Equals(AutomationProperties.GetName(box), label, StringComparison.Ordinal));

    private static void Answer(VisualSession session, string label, string text)
    {
        TextBox box = Boxes(session, label).Single();
        session.Click(box);
        session.Press("Ctrl+A");
        session.Window.KeyTextInput(text);
        session.Pump();
        box.Text.Should().Be(text);
    }

    private static void Start(VisualSession session, string button, string summary)
    {
        session.Click(session.ById<Button>(button));
        session.RenderUntil(
            () => !session.ViewModel.ExecutionLog.IsRunning && Summary(session)?.StartsWith(summary, StringComparison.Ordinal) == true,
            RunDeadline,
            $"a summary that starts with '{summary}'");
    }
}
