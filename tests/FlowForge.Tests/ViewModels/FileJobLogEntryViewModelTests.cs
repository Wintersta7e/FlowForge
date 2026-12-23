using FluentAssertions;
using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FlowForge.UI.ViewModels;

namespace FlowForge.Tests.ViewModels;

/// <summary>
/// What a row says about one file. Its paths are short but never wrong, and its reason and marker come from what the
/// run recorded about the file, not from the text of its log.
/// </summary>
public class FileJobLogEntryViewModelTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "rows");

    [Fact]
    public void A_file_already_there_and_a_dropped_one_give_different_reasons()
    {
        RunFolders folders = Folders(["in"], ["out"]);
        FileJob there = Job(At("in", "a.jpg"), At("out", "a.jpg"), FileJobStatus.Skipped);
        there.AlreadyThere = true;
        FileJob dropped = Job(At("in", "b.jpg"), destination: null, FileJobStatus.Skipped);

        // A log that says otherwise changes nothing.
        there.NodeLog.Add("Filter: dropped");
        dropped.NodeLog.Add("FolderOutput: 'b.jpg' is already there with the same content; nothing written");

        var thereRow = new FileJobLogEntryViewModel(there, folders, DateTime.Now);
        var droppedRow = new FileJobLogEntryViewModel(dropped, folders, DateTime.Now);

        thereRow.Reason.Should().Be("already there with the same content");
        thereRow.DestinationText.Should().Be(Path.Combine("out", "a.jpg"));
        droppedRow.Reason.Should().Be("dropped by a filter");
        droppedRow.DestinationText.Should().BeNull();
    }

    [Fact]
    public void A_failed_file_shows_its_error_and_the_destination_it_was_meant_for()
    {
        FileJob job = Job(At("in", "a.jpg"), At("out", "a.jpg"), FileJobStatus.Failed);
        job.ErrorMessage = "the disk is full";

        var row = new FileJobLogEntryViewModel(job, Folders(["in"], ["out"]), DateTime.Now);

        row.Reason.Should().Be("the disk is full");
        row.DestinationText.Should().Be(Path.Combine("out", "a.jpg"));
        row.Details.Should().Be(string.Join(Environment.NewLine, $"From: {At("in", "a.jpg")}", $"To: {At("out", "a.jpg")}"));
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData(null, ClaimKind.New, null)]
    [InlineData(PreviewMarker.CheckedAtRun, ClaimKind.ComparedAtRun, "checked at the run")]
    [InlineData(PreviewMarker.Unresolved, null, "name decided at the run")]
    [InlineData(null, ClaimKind.Replace, "replaces a file")]
    [InlineData(null, ClaimKind.ReplaceWithBackup, "replaces a file, keeps a backup")]
    [InlineData(PreviewMarker.Unresolved, ClaimKind.Replace, "replaces a file, name decided at the run")]
    [InlineData(PreviewMarker.CheckedAtRun, ClaimKind.MayReplace, "may replace a file, checked at the run")]
    [InlineData(PreviewMarker.Unresolved, ClaimKind.MayReplaceWithBackup, "may replace a file, keeps a backup, name decided at the run")]
    public void A_marker_says_what_the_run_replaces_and_what_only_it_can_tell(PreviewMarker? marker, ClaimKind? claim, string? expected)
    {
        FileJob job = Job(At("in", "a.jpg"), At("out", "a.jpg"), FileJobStatus.Succeeded);
        job.PreviewMarker = marker;
        job.PreviewClaim = claim;

        new FileJobLogEntryViewModel(job, Folders(["in"], ["out"]), DateTime.Now).Marker.Should().Be(expected);
    }

    [Fact]
    public void Nested_folders_show_the_longer_source_and_the_output_the_file_lies_in()
    {
        RunFolders folders = Folders(["in", Path.Combine("in", "trip")], ["out", Path.Combine("out", "web")]);

        var row = new FileJobLogEntryViewModel(Job(At("in", "trip", "a.jpg"), At("out", "web", "2024", "a.jpg"), FileJobStatus.Succeeded), folders, DateTime.Now);

        row.SourceText.Should().Be(Path.Combine("trip", "a.jpg"));
        row.DestinationText.Should().Be(Path.Combine("web", "2024", "a.jpg"));
    }

    [Fact]
    public void Files_outside_every_folder_show_their_name()
    {
        var row = new FileJobLogEntryViewModel(Job(At("in-other", "a.jpg"), At("out-other", "a.jpg"), FileJobStatus.Succeeded), Folders(["in"], ["out"]), DateTime.Now);

        row.SourceText.Should().Be("a.jpg", "a folder whose name only begins like the input folder's is another folder");
        row.DestinationText.Should().Be("a.jpg");
    }

    [Fact]
    public void Relative_folders_and_a_drives_root_are_shown_right()
    {
        string root = Path.GetPathRoot(Root)!;
        RunFolders folders = Folders([Path.Combine(".", "input")], [root]);

        var row = new FileJobLogEntryViewModel(Job(Path.Combine(".", "input", "a.jpg"), Path.Combine(root, "a.jpg"), FileJobStatus.Succeeded), folders, DateTime.Now);

        row.SourceText.Should().Be("a.jpg");
        row.DestinationText.Should().Be(Path.Combine(root, "a.jpg"), "a drive's root has no name of its own");
        row.Details.Should().StartWith($"From: {Path.GetFullPath(Path.Combine("input", "a.jpg"))}", "the tooltip has the full path");
    }

    private static string At(params string[] parts) => Path.Combine([Root, .. parts]);

    // Names below the test's root; a rooted or dotted one is taken as it is.
    private static RunFolders Folders(string[] inputs, string[] outputs)
    {
        static string Whole(string folder) => folder.StartsWith('.') ? folder : Path.Combine(Root, folder);
        return RunFolders.Of(new PipelineGraph
        {
            Nodes = [.. inputs.Select(folder => Node("FolderInput", Whole(folder))), .. outputs.Select(folder => Node("FolderOutput", Whole(folder)))],
        });
    }

    private static NodeDefinition Node(string typeKey, string path) => PipelineBuilder.Node(typeKey, new { path });

    private static FileJob Job(string original, string? destination, FileJobStatus status) =>
        new() { OriginalPath = original, CurrentPath = destination ?? original, DestinationPath = destination, Status = status };
}
