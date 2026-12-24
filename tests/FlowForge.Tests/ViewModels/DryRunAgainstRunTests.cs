using Avalonia.Headless.XUnit;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FlowForge.Tests.Visual;
using FlowForge.UI.ViewModels;
using FluentAssertions;
using Xunit.Abstractions;

namespace FlowForge.Tests.ViewModels;

/// <summary>What the dry run says about files already at the destination, held against what the run after it does to them.</summary>
[Collection(VisualCollection.Name)]
public sealed class DryRunAgainstRunTests
{
    private const string AtTheRun = "checked at the run";
    private const string Replaces = "replaces a file";
    private const string ReplacesWithBackup = "replaces a file, keeps a backup";
    private const string MayReplace = "may replace a file, checked at the run";
    private const string MayReplaceWithBackup = "may replace a file, keeps a backup, checked at the run";

    private const string MayReplaceUnderAnotherName = "may replace a file, name decided at the run";
    private const string MayReplaceUnderAnotherNameWithBackup = "may replace a file, keeps a backup, name decided at the run";

    private readonly ITestOutputHelper _output;

    public DryRunAgainstRunTests(ITestOutputHelper output) => _output = output;

    // The new file holds "one". A file of another size is known to differ; one of the same size has to be read.
    [AvaloniaTheory]
    [InlineData(null, false, false, "1 file would be written", null, "1 OK, 0 failed, 0 skipped")]
    [InlineData("one", false, false, "up to 1 file would be written, 1 checked at the run", AtTheRun, "0 OK, 0 failed, 1 skipped, 1 of them already there")]
    [InlineData("one", true, false, "up to 1 file would be written, 1 may replace a file, 1 checked at the run", MayReplace, "0 OK, 0 failed, 1 skipped, 1 of them already there")]
    [InlineData("one", true, true, "up to 1 file would be written, 1 may replace a file, 1 checked at the run", MayReplaceWithBackup, "0 OK, 0 failed, 1 skipped, 1 of them already there")]
    [InlineData("two", false, false, "up to 1 file would be written, 1 checked at the run", AtTheRun, "0 OK, 1 failed, 0 skipped")]
    [InlineData("two", true, false, "up to 1 file would be written, 1 may replace a file, 1 checked at the run", MayReplace, "1 OK, 0 failed, 0 skipped")]
    [InlineData("two", true, true, "up to 1 file would be written, 1 may replace a file, 1 checked at the run", MayReplaceWithBackup, "1 OK, 0 failed, 0 skipped")]
    [InlineData("longer", true, false, "1 file would be written, 1 replaces a file", Replaces, "1 OK, 0 failed, 0 skipped")]
    [InlineData("longer", true, true, "1 file would be written, 1 replaces a file, 1 with a backup", ReplacesWithBackup, "1 OK, 0 failed, 0 skipped")]
    public async Task A_file_at_the_destination(string? there, bool overwrite, bool backup, string said, string? marker, string ran)
    {
        using MainWindowFixture fixture = await MainWindowFixture.CreateAsync();
        ExecutionLogViewModel log = fixture.ViewModel.ExecutionLog;
        string input = Path.Combine(fixture.Temp.Path, "in");
        string destination = Path.Combine(fixture.Temp.OutputPath, "a.txt");
        Directory.CreateDirectory(input);
        await File.WriteAllTextAsync(Path.Combine(input, "a.txt"), "one");
        if (there is not null)
        {
            await File.WriteAllTextAsync(destination, there);
        }

        Load(fixture, PipelineBuilder.New()
            .AddSource("FolderInput", new { path = input })
            .AddOutput("FolderOutput", new { path = fixture.Temp.OutputPath, overwrite, enableBackup = backup }));

        await fixture.ViewModel.DryRunCommand.ExecuteAsync(null);
        _output.WriteLine($"{log.Summary} | {log.Entries.Single().Marker}");
        log.Summary.Should().Be($"Dry run: 1 file, {said}");
        log.Entries.Single().Marker.Should().Be(marker);

        await fixture.ViewModel.RunCommand.ExecuteAsync(null);
        _output.WriteLine(log.Summary);
        log.Summary.Should().StartWith($"Run complete: 1 files, {ran} (");
        log.Entries.Concat(log.ErrorEntries).Concat(log.WarningEntries).Should().OnlyContain(row => row.Marker == null, "a run has nothing left to foretell");
        bool replaced = there is not null && log.Succeeded == 1;
        (await File.ReadAllTextAsync(destination)).Should().Be(replaced || there is null ? "one" : there);
        File.Exists(destination + ".bak").Should().Be(backup && replaced);
    }

    [AvaloniaFact]
    public async Task Pictures_opened_at_the_run_are_no_reason_for_doubt_about_the_count()
    {
        using MainWindowFixture fixture = await MainWindowFixture.CreateAsync();
        ExecutionLogViewModel log = fixture.ViewModel.ExecutionLog;
        string input = Path.Combine(fixture.Temp.Path, "in");
        TestFileFactory.CreateTestImages(input, "a.jpg", "b.jpg");
        PipelineBuilder resized = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = input })
            .AddTransform("ImageResize", new { width = 16 })
            .AddOutput("FolderOutput", new { path = fixture.Temp.OutputPath });
        Load(fixture, resized);

        await fixture.ViewModel.DryRunCommand.ExecuteAsync(null);
        log.Summary.Should().Be("Dry run: 2 photos, 2 files would be written, 2 checked at the run");

        await fixture.ViewModel.RunCommand.ExecuteAsync(null);
        log.Succeeded.Should().Be(2);

        // The same pictures again: now each of them meets a file it has to be compared with.
        await fixture.ViewModel.DryRunCommand.ExecuteAsync(null);
        log.Summary.Should().Be("Dry run: 2 photos, up to 2 files would be written, 2 checked at the run");

        await fixture.ViewModel.RunCommand.ExecuteAsync(null);
        log.Succeeded.Should().Be(0);
    }

    [AvaloniaFact]
    public async Task An_edited_copy_beside_the_original_is_named_before_it_is_replaced()
    {
        using MainWindowFixture fixture = await MainWindowFixture.CreateAsync();
        ExecutionLogViewModel log = fixture.ViewModel.ExecutionLog;
        string photos = Path.Combine(fixture.Temp.Path, "photos");
        Directory.CreateDirectory(photos);
        await File.WriteAllTextAsync(Path.Combine(photos, "a.txt"), "original");
        await File.WriteAllTextAsync(Path.Combine(photos, "a-edited.txt"), "hours of work");
        Load(fixture, PipelineBuilder.New()
            .AddSource("FolderInput", new { path = photos, filter = "a.txt" })
            .AddTransform("RenameAddAffix", new { suffix = "-edited" })
            .AddOutput("FolderOutput", new { path = photos, overwrite = true }));

        await fixture.ViewModel.DryRunCommand.ExecuteAsync(null);

        FileJobLogEntryViewModel row = log.Entries.Should().ContainSingle().Subject;
        row.DestinationText.Should().Be(Path.Combine("photos", "a-edited.txt"));
        row.Marker.Should().Be(Replaces);
        log.Summary.Should().Be("Dry run: 1 file, 1 file would be written, 1 replaces a file");
        (await File.ReadAllTextAsync(Path.Combine(photos, "a-edited.txt"))).Should().Be("hours of work");

        await fixture.ViewModel.RunCommand.ExecuteAsync(null);
        (await File.ReadAllTextAsync(Path.Combine(photos, "a-edited.txt"))).Should().Be("original");
    }

    /// <summary>The same with a filter: the edited copy is then a file of the run, and one that stays.</summary>
    [AvaloniaFact]
    public async Task An_edited_copy_the_run_leaves_out_is_not_replaced()
    {
        using MainWindowFixture fixture = await MainWindowFixture.CreateAsync();
        ExecutionLogViewModel log = fixture.ViewModel.ExecutionLog;
        string photos = Path.Combine(fixture.Temp.Path, "photos");
        Directory.CreateDirectory(photos);
        await File.WriteAllTextAsync(Path.Combine(photos, "a.txt"), "original");
        await File.WriteAllTextAsync(Path.Combine(photos, "a-edited.txt"), "hours of work");
        Load(fixture, PipelineBuilder.New()
            .AddSource("FolderInput", new { path = photos })
            .AddTransform("Filter", new { conditions = new[] { new { field = "filename", @operator = "equals", value = "a.txt" } } })
            .AddTransform("RenameAddAffix", new { suffix = "-edited" })
            .AddOutput("FolderOutput", new { path = photos, overwrite = true }));

        await fixture.ViewModel.DryRunCommand.ExecuteAsync(null);
        log.Summary.Should().Be("Dry run: 2 files, 0 files would be written, 1 failed, 1 skipped");

        await fixture.ViewModel.RunCommand.ExecuteAsync(null);
        log.Failed.Should().Be(1);
        (await File.ReadAllTextAsync(Path.Combine(photos, "a-edited.txt"))).Should().Be("hours of work");
        (await File.ReadAllTextAsync(Path.Combine(photos, "a.txt"))).Should().Be("original");
    }

    [AvaloniaFact]
    public async Task Some_of_the_compared_files_are_replaced_and_no_more_than_foretold()
    {
        using MainWindowFixture fixture = await MainWindowFixture.CreateAsync();
        ExecutionLogViewModel log = fixture.ViewModel.ExecutionLog;
        string input = Path.Combine(fixture.Temp.Path, "in");
        Directory.CreateDirectory(input);
        foreach ((string name, string there) in new[] { ("a.txt", "one"), ("b.txt", "two"), ("c.txt", "longer") })
        {
            await File.WriteAllTextAsync(Path.Combine(input, name), "one");
            await File.WriteAllTextAsync(Path.Combine(fixture.Temp.OutputPath, name), there);
        }

        Load(fixture, PipelineBuilder.New()
            .AddSource("FolderInput", new { path = input })
            .AddOutput("FolderOutput", new { path = fixture.Temp.OutputPath, overwrite = true }));

        await fixture.ViewModel.DryRunCommand.ExecuteAsync(null);
        log.Summary.Should().Be("Dry run: 3 files, up to 3 files would be written, 1 replaces a file, up to 2 may replace files, 2 checked at the run");
        log.Entries.Select(row => row.Marker).Should().Equal(MayReplace, MayReplace, Replaces);

        await fixture.ViewModel.RunCommand.ExecuteAsync(null);
        log.Summary.Should().StartWith("Run complete: 3 files, 2 OK, 0 failed, 1 skipped, 1 of them already there (");
    }

    // The first output compares the file there and may leave its name to the second one, which may replace it.
    [AvaloniaTheory]
    [InlineData("two", false, MayReplaceUnderAnotherName)]
    [InlineData("two", true, MayReplaceUnderAnotherNameWithBackup)]
    [InlineData("one", false, MayReplaceUnderAnotherName)]
    [InlineData("one", true, MayReplaceUnderAnotherNameWithBackup)]
    public async Task A_file_replaced_only_when_an_earlier_one_leaves_its_name_is_named(string there, bool backup, string marker)
    {
        using MainWindowFixture fixture = await MainWindowFixture.CreateAsync();
        ExecutionLogViewModel log = fixture.ViewModel.ExecutionLog;
        string input = Path.Combine(fixture.Temp.Path, "in");
        string destination = Path.Combine(fixture.Temp.OutputPath, "a.txt");
        string beside = Path.Combine(fixture.Temp.OutputPath, "a_1.txt");
        Directory.CreateDirectory(input);
        await File.WriteAllTextAsync(Path.Combine(input, "a.txt"), "one");
        await File.WriteAllTextAsync(destination, there);
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = input })
            .AddOutput("FolderOutput", new { path = fixture.Temp.OutputPath })
            .Build();
        NodeDefinition second = PipelineBuilder.Node("FolderOutput", new { path = fixture.Temp.OutputPath, overwrite = true, enableBackup = backup });
        graph.Nodes.Add(second);
        graph.Connections.Add(new Connection { FromNode = graph.Nodes[0].Id, ToNode = second.Id });
        fixture.ViewModel.Editor.LoadGraph(graph, fixture.ViewModel.Registry).Should().Be(0);

        await fixture.ViewModel.DryRunCommand.ExecuteAsync(null);
        _output.WriteLine($"{log.Summary} | {string.Join(" | ", log.Entries.Select(row => $"{row.DestinationText}: {row.Marker}"))}");
        log.Entries.Select(row => row.Marker).Should().Equal(AtTheRun, marker);
        log.Entries[1].DestinationText.Should().EndWith("a_1.txt");
        log.Summary.Should().Be("Dry run: 1 file, up to 2 files would be written, 1 may replace a file, 1 checked at the run, 1 name decided at the run");

        await fixture.ViewModel.RunCommand.ExecuteAsync(null);
        _output.WriteLine(log.Summary);
        bool replaced = !string.Equals(there, "one", StringComparison.Ordinal);
        log.Succeeded.Should().Be(1);
        (await File.ReadAllTextAsync(destination)).Should().Be("one");
        File.Exists(beside).Should().Be(!replaced, "the second output takes the name beside only when the first one keeps the name");
        File.Exists(destination + ".bak").Should().Be(backup && replaced);
    }

    private static void Load(MainWindowFixture fixture, PipelineBuilder pipeline) =>
        fixture.ViewModel.Editor.LoadGraph(pipeline.Build(), fixture.ViewModel.Registry).Should().Be(0);
}
