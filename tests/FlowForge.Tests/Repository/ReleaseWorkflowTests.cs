using System.Text.RegularExpressions;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Repository;

/// <summary>
/// A release can hardly be taken back, so its workflow may publish only what passed the tests and every check of
/// <c>scripts/release.sh</c>, and it never deletes a release: people must be able to get the sources for at least a year.
/// </summary>
public partial class ReleaseWorkflowTests
{
    private readonly ITestOutputHelper _output;

    public ReleaseWorkflowTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public async Task Only_a_pushed_version_tag_starts_a_release()
    {
        string[] lines = await ReadWorkflowAsync("release.yml");
        int start = Array.IndexOf(lines, "on:");
        lines.Skip(start + 1).TakeWhile(line => line.StartsWith(' ')).Should().Equal("  push:", "    tags: ['v*']");
    }

    [Fact]
    public async Task Nothing_is_published_before_every_other_job_passed()
    {
        IReadOnlyList<Job> jobs = await ReadJobsAsync();
        _output.WriteLine($"[release] jobs: {string.Join(", ", jobs.Select(job => $"{job.Name}({string.Join('+', job.Needs)})"))}");

        Job publish = jobs.Should().ContainSingle(job => job.Has("gh release create")).Subject;
        jobs.Where(job => job.Has("contents: write")).Should().Equal([publish], "no other job may write to the repository");
        Before(publish, jobs).Should().BeEquivalentTo(jobs.Where(job => job != publish).Select(job => job.Name));

        Job tests = jobs.Should().ContainSingle(job => job.Has("uses: ./.github/workflows/ci.yml"), "a release passes the tests every change passes").Subject;
        Job build = jobs.Should().ContainSingle(job => job.Has("scripts/release.sh build")).Subject;
        Before(build, jobs).Should().Contain(tests.Name);

        string[] systems = jobs.Where(job => job.Has("scripts/release.sh check"))
            .Select(job => job.Lines.Single(line => line.TrimStart().StartsWith("runs-on:", StringComparison.Ordinal)).Split(':')[1].Trim()).ToArray();
        systems.Should().BeEquivalentTo(["ubuntu-latest", "windows-latest"], "each download is started on its own system");
    }

    [Fact]
    public async Task No_release_is_ever_deleted()
    {
        string text = string.Join('\n', await ReadWorkflowAsync("release.yml"));
        text.Should().NotContainAny("release delete", "--cleanup-tag");
    }

    [Fact]
    public async Task Tests_can_be_started_by_the_release_workflow() =>
        (await ReadWorkflowAsync("ci.yml")).Should().Contain("  workflow_call:");

    // Every job that must have passed before this one starts.
    private static HashSet<string> Before(Job job, IReadOnlyList<Job> jobs)
    {
        var before = new HashSet<string>(StringComparer.Ordinal);
        var open = new Queue<string>(job.Needs);
        while (open.TryDequeue(out string? name))
        {
            if (before.Add(name))
            {
                jobs.Single(other => string.Equals(other.Name, name, StringComparison.Ordinal)).Needs.ToList().ForEach(open.Enqueue);
            }
        }

        return before;
    }

    private static async Task<IReadOnlyList<Job>> ReadJobsAsync()
    {
        string[] lines = await ReadWorkflowAsync("release.yml");
        List<Job> jobs = [];
        foreach (string line in lines.Skip(Array.IndexOf(lines, "jobs:") + 1))
        {
            Match name = JobName().Match(line);
            if (name.Success)
            {
                jobs.Add(new Job(name.Groups["name"].Value, []));
            }
            else if (jobs.Count > 0 && !line.TrimStart().StartsWith('#'))
            {
                jobs[^1].Lines.Add(line);
            }
        }

        return jobs;
    }

    private static async Task<string[]> ReadWorkflowAsync(string file) =>
        await File.ReadAllLinesAsync(RepoRoot.Combine(".github", "workflows", file));

    [GeneratedRegex("^  (?<name>[a-z-]+):$", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex JobName();

    private sealed record Job(string Name, List<string> Lines)
    {
        public IReadOnlyList<string> Needs => Lines.Select(line => line.Trim()).Where(line => line.StartsWith("needs: ", StringComparison.Ordinal))
            .Select(line => line["needs: ".Length..]).ToList();

        public bool Has(string text) => Lines.Exists(line => line.Contains(text, StringComparison.Ordinal));
    }
}
