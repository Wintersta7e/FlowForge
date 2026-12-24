using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Tests.Helpers;
using FluentAssertions;

namespace FlowForge.Tests.Execution;

public class LineageCounterTests
{
    [Fact]
    public void Branch_keeps_the_discovery_open_until_every_branch_ends()
    {
        var lineages = new LineageCounter(new DestinationRegistry(dryRun: true), dryRun: true);
        var job = new FileJob { OriginalPath = Path.GetFullPath("a.txt") };
        var clone = new FileJob { OriginalPath = job.OriginalPath };

        lineages.AddOriginal(job);
        lineages.Branch(job, clone);

        lineages.Complete(clone).CompletesDiscovery.Should().BeFalse();
        lineages.Complete(job).CompletesDiscovery.Should().BeTrue();
    }

    [Fact]
    public async Task Job_that_ends_twice_does_not_end_another_branch()
    {
        using var dir = new TempDirectory();
        (LineageCounter lineages, FileJob job) = await MovedJobAsync(dir);
        FileJob undelivered = new() { OriginalPath = job.OriginalPath };
        lineages.Branch(job, undelivered);

        BranchEnd first = lineages.Complete(job);
        BranchEnd again = lineages.Complete(job);

        first.Should().Be(BranchEnd.Open);
        again.Should().Be(BranchEnd.Open, "the other branch is still open");
        lineages.Complete(undelivered).MovedOriginals.Should().Equal(job.OriginalPath);
    }

    /// <summary>The original stays, so its result does not take its place: no run saves a file under its name.</summary>
    [Fact]
    public async Task Dry_run_result_that_cannot_take_its_originals_place_is_not_said_to_be_saved_there()
    {
        using var dir = new TempDirectory();
        string path = Path.Combine(dir.Path, "a.png");
        await File.WriteAllTextAsync(path, "x");
        var lineages = new LineageCounter(new DestinationRegistry(dryRun: true), dryRun: true);
        var job = new FileJob { OriginalPath = path, CurrentPath = path, KeepsOriginal = KeepReason.Claimed };
        var failed = new FileJob { OriginalPath = path, Status = FileJobStatus.Failed };
        lineages.AddOriginal(job);
        lineages.Branch(job, failed);
        lineages.Complete(failed);
        var claim = new DestinationClaim(path, ClaimKind.MayReplace, BackupPath: null);

        new InputReplacements([new Delivery(job, new RefusingOutputNode(), claim)], lineages).Settle(_ => { });

        job.KeepsOriginal.Should().Be(KeepReason.NotReplaced);
    }

    [Fact]
    public async Task Failure_of_the_first_branch_to_end_keeps_the_original_when_the_last_succeeds()
    {
        using var dir = new TempDirectory();
        (LineageCounter lineages, FileJob job) = await MovedJobAsync(dir);
        FileJob failed = new() { OriginalPath = job.OriginalPath, Status = FileJobStatus.Failed };
        lineages.Branch(job, failed);

        lineages.Complete(failed);

        lineages.Complete(job).Should().Be(BranchEnd.Complete, "the count is done and nothing may be deleted");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Job_returned_in_place_of_the_given_one_deletes_the_original_only_when_it_names_the_same_file(bool sameFile)
    {
        using var dir = new TempDirectory();
        (LineageCounter lineages, FileJob job) = await MovedJobAsync(dir);
        FileJob returned = new() { OriginalPath = sameFile ? job.OriginalPath : Path.Combine(dir.Path, "other.txt") };

        lineages.Replace(job, returned);
        BranchEnd end = lineages.Complete(returned);

        end.CompletesDiscovery.Should().BeTrue();
        end.MovedOriginals.Should().Equal(sameFile ? [job.OriginalPath] : []);
    }

    [Fact]
    public async Task Job_returned_for_two_inputs_keeps_both_originals()
    {
        using var dir = new TempDirectory();
        (LineageCounter lineages, FileJob job) = await MovedJobAsync(dir);
        FileJob second = new() { OriginalPath = Path.Combine(dir.Path, "g.txt") };
        await File.WriteAllTextAsync(second.OriginalPath, "SECOND");
        lineages.AddOriginal(second);
        lineages.RecordMove(second);

        lineages.Replace(second, job);

        lineages.Complete(job).MovedOriginals.Should().BeEmpty();
        lineages.Complete(second).MovedOriginals.Should().BeEmpty();
    }

    [Fact]
    public async Task Original_stays_when_one_of_the_paths_that_led_to_it_leads_elsewhere_now()
    {
        using var dir = new TempDirectory();
        (LineageCounter lineages, FileJob job) = await MovedJobAsync(dir);
        string alias = Path.Combine(dir.Path, "alias");
        await LinkFactory.CreateDirectoryLinkAsync(alias, dir.Path);
        FileJob linked = new() { OriginalPath = Path.Combine(alias, "f.txt") };
        lineages.AddOriginal(linked);

        Directory.Delete(alias);
        await LinkFactory.CreateDirectoryLinkAsync(alias, dir.OutputPath);

        lineages.Complete(linked).Should().Be(BranchEnd.Complete, "the other discovery is still open");
        lineages.Complete(job).Should().Be(BranchEnd.Complete, "one path no longer leads to the file");
    }

    private static async Task<(LineageCounter Lineages, FileJob Job)> MovedJobAsync(TempDirectory dir)
    {
        var job = new FileJob { OriginalPath = Path.Combine(dir.Path, "f.txt") };
        await File.WriteAllTextAsync(job.OriginalPath, "ORIGINAL");
        var lineages = new LineageCounter(new DestinationRegistry());
        lineages.AddOriginal(job);
        lineages.RecordMove(job);
        return (lineages, job);
    }
}
