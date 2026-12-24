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

        Job publish = jobs.Should().ContainSingle(job => job.Has("release create")).Subject;
        publish.Lines.Should().ContainSingle(line => line.Contains("release create", StringComparison.Ordinal))
            .Which.Should().Contain(" downloads/* ", "all files go into one release at once").And.Contain(" --verify-tag ");
        Before(publish, jobs).Should().BeEquivalentTo(jobs.Where(job => job != publish).Select(job => job.Name));
        jobs.Should().NotContain(job => job.Lines.Exists(line => line.TrimStart().StartsWith("if:", StringComparison.Ordinal)), "no job may run after a failed one");

        Job tests = jobs.Should().ContainSingle(job => job.Has("uses: ./.github/workflows/ci.yml"), "a release passes the tests every change passes").Subject;
        Job build = jobs.Should().ContainSingle(job => job.Has("scripts/release.sh build")).Subject;
        Before(build, jobs).Should().Contain(tests.Name);

        string[] systems = jobs.Where(job => job.Has("scripts/release.sh check"))
            .Select(job => job.Lines.Single(line => line.TrimStart().StartsWith("runs-on:", StringComparison.Ordinal)).Split(':')[1].Trim()).ToArray();
        systems.Should().BeEquivalentTo(["ubuntu-latest", "windows-latest"], "each download is started on its own system");
    }

    [Fact]
    public async Task Only_the_job_that_publishes_may_write_and_it_runs_no_code_of_others()
    {
        string[] workflow = await ReadWorkflowAsync("release.yml");
        workflow.TakeWhile(line => !string.Equals(line, "jobs:", StringComparison.Ordinal))
            .Should().ContainInConsecutiveOrder("permissions:", "  contents: read", "");

        IReadOnlyList<Job> jobs = await ReadJobsAsync();
        Job publish = jobs.Should().ContainSingle(job => job.Has("release create")).Subject;
        workflow.Should().ContainSingle(line => line.Contains(": write", StringComparison.Ordinal) || line.Contains("write-all", StringComparison.Ordinal))
            .Which.Should().Be("      contents: write");
        publish.Lines.Should().Contain("      contents: write").And.Contain("          persist-credentials: false");
        jobs.Where(job => job.Has("github.token") || job.Has("secrets.")).Should().Equal(publish);

        publish.Has("dotnet").Should().BeFalse("the code of packages runs in a build");
        publish.Lines.Where(line => line.Contains("scripts/", StringComparison.Ordinal))
            .Should().Equal("      - run: bash scripts/release.sh compare downloads \"$SUMS\"", "      - run: bash scripts/release.sh notes \"$GITHUB_REF_NAME\" notes.md");
    }

    [Fact]
    public async Task Every_job_gets_the_files_that_were_built()
    {
        IReadOnlyList<Job> jobs = await ReadJobsAsync();
        Job build = jobs.Should().ContainSingle(job => job.Has("scripts/release.sh build")).Subject;
        build.Lines.Should().Contain("      cache: release-${{ github.run_id }}-${{ github.run_attempt }}")
            .And.Contain("          key: release-${{ github.run_id }}-${{ github.run_attempt }}", "each try of each run has its own files")
            .And.Contain("      sums: ${{ steps.sums.outputs.sums }}");
        InOrder(build, "scripts/release.sh check downloads", "scripts/release.sh sums downloads", "actions/cache/save@");

        var takers = jobs.Where(job => job.Has("actions/cache/restore@")).ToList();
        takers.Should().HaveCount(2, "one job checks the files and one publishes them");
        takers.Should().OnlyContain(job => job.Needs.Contains(build.Name), "a job reads the outputs of the jobs it names only");
        foreach (Job job in takers)
        {
            job.Lines.Should().Contain("          key: ${{ needs.build.outputs.cache }}").And.Contain("          SUMS: ${{ needs.build.outputs.sums }}")
                .And.Contain("          fail-on-cache-miss: true", $"{job.Name} must not go on without files");
            job.Has("restore-keys").Should().BeFalse("the files of another run are not wanted");
            InOrder(job, "actions/cache/restore@", "scripts/release.sh compare downloads \"$SUMS\"", job.Has("release create") ? "release create" : "scripts/release.sh check downloads");
        }

        jobs.Where(job => job.Has("windows-latest") && job.Has("actions/cache/")).Should().NotBeEmpty()
            .And.OnlyContain(job => job.Has("enableCrossOsArchive: true"), "Windows finds nothing of Linux without it");
    }

    [Fact]
    public async Task No_workflow_hands_files_over_as_an_artifact()
    {
        foreach (string file in Directory.GetFiles(RepoRoot.Combine(".github", "workflows")))
        {
            (await File.ReadAllTextAsync(file)).Should().NotContain("-artifact@", Path.GetFileName(file));
        }
    }

    [Fact]
    public async Task No_release_and_no_tag_is_ever_changed_or_deleted()
    {
        string text = string.Join('\n', await ReadWorkflowAsync("release.yml"));
        text.Should().NotContainAny("release delete", "release edit", "release upload", "--clobber", "--cleanup-tag", "--method", "-X ", "git/refs", "git push");
    }

    [Fact]
    public async Task A_second_run_for_a_tag_waits_and_stops_before_a_second_release()
    {
        string[] workflow = await ReadWorkflowAsync("release.yml");
        workflow.Should().ContainInConsecutiveOrder("concurrency:", "  group: release-${{ github.ref }}");
        string.Join('\n', workflow).Should().NotContain("cancel-in-progress: true");

        Job publish = (await ReadJobsAsync()).Should().ContainSingle(job => job.Has("release create")).Subject;
        // GitHub finds a tag with a message of its own only by its full name.
        InOrder(publish, ".tag_name == env.GITHUB_REF_NAME", "exit 1", "/commits/refs/tags/$GITHUB_REF_NAME", "$(git rev-parse HEAD)", "exit 1", "release create");

        // A run stopped in the middle leaves a draft that no run touches, so the message must say what a person can do.
        publish.Lines.Should().ContainSingle(line => line.Contains("has a release or a draft already", StringComparison.Ordinal))
            .Which.Should().Contain("delete it by hand").And.Contain("run the failed job again");
    }

    // An apostrophe ends the quotes in the text of a trap and inside MSBuild.
    [Fact]
    public async Task Scripts_work_in_folders_with_an_apostrophe()
    {
        foreach (string file in Directory.GetFiles(RepoRoot.Combine("scripts"), "*.sh"))
        {
            string[] lines = await File.ReadAllLinesAsync(file);
            lines.Should().NotContain(line => line.TrimStart().StartsWith("trap \"", StringComparison.Ordinal), Path.GetFileName(file));
            lines.Should().NotContain(line => line.Contains("dotnet publish", StringComparison.Ordinal) && line.Contains("$work", StringComparison.Ordinal), "publishing fails there");
        }
    }

    [Fact]
    public async Task Tests_can_be_started_by_the_release_workflow() =>
        (await ReadWorkflowAsync("ci.yml")).Should().Contain("  workflow_call:");

    // Each text stands in the job after the one before it.
    private static void InOrder(Job job, params string[] texts)
    {
        int line = -1;
        foreach (string text in texts)
        {
            line = job.Lines.FindIndex(line + 1, other => other.Contains(text, StringComparison.Ordinal));
            line.Should().BePositive($"{job.Name} has '{text}' in its place: {string.Join(" -> ", texts)}");
        }
    }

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
            .SelectMany(line => line["needs: ".Length..].Trim('[', ']').Split(", ")).ToList();

        public bool Has(string text) => Lines.Exists(line => line.Contains(text, StringComparison.Ordinal));
    }
}
