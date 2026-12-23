using System.Diagnostics;
using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Execution;

public class DestinationRegistryTests
{
    private readonly ITestOutputHelper _output;

    public DestinationRegistryTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public async Task Moved_original_that_a_claim_names_is_never_deleted()
    {
        using var dir = new TempDirectory();
        string input = CreateFolder(dir, "in");
        string alias = Path.Combine(dir.Path, "alias");
        await LinkFactory.CreateDirectoryLinkAsync(alias, input);
        string replaced = Path.Combine(input, "replaced.txt");
        string backedUp = Path.Combine(input, "replaced.txt.bak");
        string aliased = Path.Combine(input, "aliased.txt");
        string free = Path.Combine(input, "free.txt");
        string[] originals = [replaced, backedUp, aliased, free];
        foreach (string original in originals)
        {
            await File.WriteAllTextAsync(original, Path.GetFileName(original));
        }

        var registry = new DestinationRegistry();
        var lineages = new LineageCounter(registry);
        FileJob[] jobs = [.. originals.Select(original => new FileJob { OriginalPath = original })];
        foreach (FileJob job in jobs)
        {
            lineages.AddOriginal(job);
            lineages.RecordMove(job);
        }

        string otherContent = Path.Combine(dir.Path, "other.txt");
        await File.WriteAllTextAsync(otherContent, "ANOTHER JOB'S CONTENT");
        var other = new FileJob { OriginalPath = otherContent, ContentPath = otherContent };

        // Other jobs' claims: one replaces an original, one names another through a linked folder. The backup takes
        // a new name rather than the original already called .bak, so that one stays free to go.
        (await registry.ClaimAsync(other, input, replaced, overwrite: true, backupSuffix: ".bak")).BackupPath.Should().Be(Path.Combine(input, "replaced.txt_1.bak"));
        (await registry.ClaimAsync(other, alias, Path.Combine(alias, "aliased.txt"), overwrite: true, backupSuffix: null)).Kind.Should().Be(ClaimKind.Replace);

        var deleted = jobs.SelectMany(job => lineages.Complete(job).MovedOriginals).ToList();

        _output.WriteLine($"[registry] deleted={string.Join(", ", deleted.Select(Path.GetFileName))}");
        deleted.Should().Equal(backedUp, free);
    }

    [Fact]
    public async Task Moved_original_whose_links_cannot_be_resolved_is_kept()
    {
        using var dir = new TempDirectory();
        string input = CreateFolder(dir, "in");
        string loop = Path.Combine(input, "loop.txt");
        LinkFactory.CreateFileSymlink(loop, loop);
        var registry = new DestinationRegistry();
        var lineages = new LineageCounter(registry);
        var job = new FileJob { OriginalPath = loop };
        lineages.AddOriginal(job);
        lineages.RecordMove(job);
        await registry.ClaimAsync(job, dir.OutputPath, Path.Combine(dir.OutputPath, "other.txt"), overwrite: false, backupSuffix: null);

        IReadOnlyList<string> deleted = lineages.Complete(job).MovedOriginals;

        _output.WriteLine($"[registry] deleted={deleted.Count}");
        deleted.Should().BeEmpty();
    }

    [Fact]
    public async Task Ten_thousand_in_place_claims_and_completions_take_seconds()
    {
        const int count = 10_000;
        using var dir = new TempDirectory();
        string input = CreateFolder(dir, "in");
        string[] originals = Enumerable.Range(0, count).Select(i => Path.Combine(input, $"f{i:00000}.txt")).ToArray();
        foreach (string original in originals)
        {
            await File.WriteAllTextAsync(original, "x");
        }

        var registry = new DestinationRegistry();
        var lineages = new LineageCounter(registry);
        FileJob[] jobs = [.. originals.Select(original => new FileJob { OriginalPath = original, ContentPath = original })];
        var stopwatch = Stopwatch.StartNew();
        foreach (FileJob job in jobs)
        {
            lineages.AddOriginal(job);
        }

        foreach (FileJob job in jobs)
        {
            (await registry.ClaimAsync(job, input, job.OriginalPath, overwrite: true, backupSuffix: null)).Kind.Should().Be(ClaimKind.AlreadyThere);
            lineages.RecordMove(job);
        }

        int deleted = jobs.Sum(job => lineages.Complete(job).MovedOriginals.Count);
        stopwatch.Stop();

        _output.WriteLine($"[registry] originals={count} deleted={deleted} seconds={stopwatch.Elapsed.TotalSeconds:F2}");
        deleted.Should().Be(0);
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(30));
    }

    private static string CreateFolder(TempDirectory dir, string name)
    {
        string path = Path.Combine(dir.Path, name);
        Directory.CreateDirectory(path);
        return path;
    }
}
