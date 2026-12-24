using FluentAssertions;
using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.UI.ViewModels;

namespace FlowForge.Tests.ViewModels;

/// <summary>The summary line, word for word: what a dry run would do, and what a run did.</summary>
public class RunSummaryTests
{
    [Fact]
    public void Dry_run_counts_photos_and_the_files_written()
    {
        ExecutionResult result = Result(files: 3, succeeded: 9, names: ["a.jpg", "B.JPG", "c.jfif"]);

        RunSummary.OfDryRun(result).Should().Be("Dry run: 3 photos, 9 files would be written");
    }

    [Fact]
    public void Pictures_no_step_can_open_are_photos_too()
    {
        RunSummary.OfDryRun(Result(files: 3, succeeded: 3, names: ["a.heic", "b.BMP", "c.gif"]))
            .Should().Be("Dry run: 3 photos, 3 files would be written");
    }

    [Fact]
    public void Inputs_that_are_not_all_pictures_are_files()
    {
        RunSummary.OfDryRun(Result(files: 2, succeeded: 2, names: ["a.jpg", "notes.txt"]))
            .Should().Be("Dry run: 2 files, 2 files would be written");
    }

    [Fact]
    public void One_of_each_is_singular()
    {
        ExecutionResult result = Result(files: 1, succeeded: 1, names: ["a.jpg"]);
        result.OriginalsToDelete = 1;
        result.Jobs[0].PreviewMarker = PreviewMarker.Unresolved;

        RunSummary.OfDryRun(result).Should().Be("Dry run: 1 photo, 1 file would be written, 1 original would be deleted, 1 name decided at the run");
    }

    [Fact]
    public void Dry_run_names_originals_failures_skips_and_what_only_the_run_can_tell()
    {
        ExecutionResult result = Result(files: 9, succeeded: 4, names: ["a.jpg", "b.jpg", "c.jpg", "d.jpg"]);
        result.OriginalsToDelete = 3;
        result.OriginalsUndecided = 2;
        result.Failed = 1;
        result.Skipped = 4;
        result.AlreadyThere = 3;
        result.Jobs[0].PreviewMarker = PreviewMarker.CheckedAtRun;
        result.Jobs[1].PreviewMarker = PreviewMarker.CheckedAtRun;
        result.Jobs[2].PreviewMarker = PreviewMarker.Unresolved;
        result.Jobs[3].PreviewMarker = PreviewMarker.Unresolved;

        RunSummary.OfDryRun(result).Should().Be(
            "Dry run: 9 photos, 4 files would be written, 3 originals would be deleted, 2 originals deleted or kept, decided at the run, "
            + "1 failed, 4 skipped, 3 of them already there, 2 checked at the run, 2 names decided at the run");
    }

    [Fact]
    public void Dry_run_counts_what_it_replaces_and_doubts_only_what_is_compared()
    {
        ExecutionResult result = Result(files: 4, succeeded: 4, names: ["a.jpg", "b.jpg", "c.jpg", "d.jpg"]);
        result.Jobs[0].PreviewClaim = ClaimKind.Replace;
        result.Jobs[1].PreviewClaim = ClaimKind.ReplaceWithBackup;
        result.Jobs[2].PreviewClaim = ClaimKind.New;
        RunSummary.OfDryRun(result).Should().Be("Dry run: 4 photos, 4 files would be written, 2 replace files, 1 with a backup");

        result.Jobs[3].PreviewClaim = ClaimKind.ComparedAtRun;
        RunSummary.OfDryRun(result).Should().Be("Dry run: 4 photos, up to 4 files would be written, 2 replace files, 1 with a backup");

        result.Jobs[3].PreviewClaim = ClaimKind.MayReplace;
        RunSummary.OfDryRun(result).Should().Be("Dry run: 4 photos, up to 4 files would be written, 2 replace files, 1 with a backup, 1 may replace a file");

        result.Jobs[2].PreviewClaim = ClaimKind.MayReplaceWithBackup;
        RunSummary.OfDryRun(result).Should().Be("Dry run: 4 photos, up to 4 files would be written, 2 replace files, 1 with a backup, up to 2 may replace files");
    }

    [Fact]
    public void Dry_run_counts_a_file_already_there_that_may_still_be_written()
    {
        // Its result is there under a name beside the one it asked for, and an earlier file may leave it that one.
        ExecutionResult result = Result(files: 2, succeeded: 1, names: ["a.txt", "b.txt"]);
        result.Skipped = 1;
        result.AlreadyThere = 1;
        result.Jobs[1].AlreadyThere = true;
        result.Jobs[1].PreviewClaim = ClaimKind.AlreadyThere;
        RunSummary.OfDryRun(result).Should().Be("Dry run: 2 files, 1 file would be written, 1 skipped, 1 of them already there");

        result.Jobs[1].PreviewClaim = ClaimKind.MayReplace;
        RunSummary.OfDryRun(result).Should().Be("Dry run: 2 files, up to 2 files would be written, 1 may replace a file, 1 skipped, 1 of them already there");
    }

    [Fact]
    public void Dry_run_that_read_no_dates_says_so_before_what_may_be_cut_off()
    {
        ExecutionResult result = Result(files: 2, succeeded: 2, names: ["a.jpg", "b.jpg"]);
        result.DatesNotRead = true;
        result.Jobs[0].PreviewClaim = ClaimKind.Replace;
        result.Jobs[1].PreviewMarker = PreviewMarker.Unresolved;

        RunSummary.OfDryRun(result).Should().Be("Dry run: 2 photos, 2 files would be written, dates taken not read, 1 replaces a file, 1 name decided at the run");
    }

    [Fact]
    public void Photos_without_a_date_taken_are_counted_in_both_lines()
    {
        ExecutionResult result = Result(files: 3, succeeded: 3, names: ["a.jpg", "b.jpg", "c.jpg"]);
        result.WithoutDateTaken = 2;

        RunSummary.OfDryRun(result).Should().Be("Dry run: 3 photos, 3 files would be written, 2 without a date taken");
        RunSummary.OfRun(result).Should().StartWith("Run complete: 3 files, 3 OK, 0 failed, 0 skipped, 2 without a date taken (");

        result.WithoutDateTaken = 0;
        RunSummary.OfDryRun(result).Should().NotContain("date taken");
        RunSummary.OfRun(result).Should().NotContain("date taken");
    }

    [Fact]
    public void Dry_run_without_files_says_so()
    {
        RunSummary.OfDryRun(new ExecutionResult { IsDryRun = true }).Should().Be("Dry run: no files found");
    }

    [Fact]
    public void Run_tells_files_already_there_from_dropped_ones()
    {
        ExecutionResult result = Result(files: 4, succeeded: 1, names: []);
        result.Skipped = 3;
        result.AlreadyThere = 2;

        RunSummary.OfRun(result).Should().StartWith("Run complete: 4 files, 1 OK, 0 failed, 3 skipped, 2 of them already there (");
    }

    private static ExecutionResult Result(int files, int succeeded, string[] names) => new()
    {
        TotalFiles = files,
        Succeeded = succeeded,
        Jobs = names.Select(name => new FileJob { OriginalPath = Path.Combine("in", name), Status = FileJobStatus.Succeeded }).ToList(),
    };
}
