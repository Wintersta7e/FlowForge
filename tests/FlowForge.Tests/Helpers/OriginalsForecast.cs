using System.Text.RegularExpressions;
using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Base;
using FlowForge.Core.Pipeline;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlowForge.Tests.Helpers;

/// <summary>
/// What a dry run says about each original a move can reach, beside the originals a real run on the same files then
/// deletes. Paths are resolved, so a file two paths lead to is one original.
/// </summary>
internal sealed partial record OriginalsForecast(
    ExecutionResult Dry,
    ExecutionResult Live,
    IReadOnlyDictionary<string, string> Said,
    IReadOnlySet<string> Gone)
{
    public const string Delete = "delete";
    public const string Keep = "keep";
    public const string Undecided = "undecided";

    /// <summary>Runs the pipeline dry, with every file under <paramref name="trapped"/> closed to readers, then for real.</summary>
    public static async Task<OriginalsForecast> CompareAsync(PipelineGraph graph, string stagingRoot, string? trapped = null, NodeRegistry? registry = null)
    {
        var runner = new PipelineRunner(registry ?? NodeRegistry.CreateDefault(NullLoggerFactory.Instance), NullLogger<PipelineRunner>.Instance, stagingRoot: stagingRoot);
        ExecutionResult dry;
        using (trapped is null ? null : ContentOpenTrap.Arm(Directory.GetFiles(trapped, "*", SearchOption.AllDirectories)))
        {
            dry = await runner.RunAsync(graph, dryRun: true);
        }

        var said = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string original, string verdict) in dry.Jobs.SelectMany(VerdictsOf))
        {
            said.TryAdd(original, verdict).Should().BeTrue("a dry run speaks once about '{0}'", original);
        }

        // Two spellings of one path are one original, named the way the dry run named it.
        var originals = new List<string>(said.Keys);
        foreach (string path in dry.Jobs.Select(j => PathGuard.ResolvePath(j.OriginalPath)))
        {
            if (!originals.Exists(o => PathGuard.IsSameFile(o, path)))
            {
                originals.Add(path);
            }
        }

        ExecutionResult live = await runner.RunAsync(graph);
        return new OriginalsForecast(dry, live, said, originals.Where(o => !File.Exists(o)).ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>Every way in which the dry run and the real run contradict each other.</summary>
    public IReadOnlyList<string> Contradictions()
    {
        List<string> found =
        [
            .. Said.Where(s => Is(s.Value, Delete) && !Gone.Contains(s.Key)).Select(s => $"'{s.Key}' was to be deleted and is still there"),
            .. Said.Where(s => Is(s.Value, Keep) && Gone.Contains(s.Key)).Select(s => $"'{s.Key}' was to be kept and is gone"),
            .. Gone.Where(g => !Said.ContainsKey(g)).Select(g => $"'{g}' is gone and the dry run said nothing"),
        ];
        AddCount(found, Dry.OriginalsToDelete, Delete);
        AddCount(found, Dry.OriginalsUndecided, Undecided);
        if (Live.OriginalsToDelete + Live.OriginalsUndecided != 0)
        {
            found.Add("the real run counts originals only a dry run foresees");
        }

        return found;
    }

    public static bool Is(string said, string verdict) => string.Equals(said, verdict, StringComparison.Ordinal);

    private static IEnumerable<(string Original, string Verdict)> VerdictsOf(FileJob job)
    {
        foreach (string line in job.NodeLog)
        {
            Match match = DryRunLine().Match(line);
            if (match.Success)
            {
                match.Groups["name"].Value.Should().Be(Path.GetFileName(job.OriginalPath));
                string verdict = match.Groups["delete"].Success ? Delete : match.Groups["keep"].Success ? Keep : Undecided;
                yield return (PathGuard.ResolvePath(job.OriginalPath), verdict);
            }
        }
    }

    private void AddCount(List<string> found, int counted, string verdict)
    {
        int said = Said.Values.Count(v => Is(v, verdict));
        if (counted != said)
        {
            found.Add($"the result counts {counted} originals to {verdict} and the files' logs name {said}");
        }
    }

    [GeneratedRegex("^Move: ((?<delete>would delete original)|(?<keep>would keep original)|original) '(?<name>.+?)'.* \\[dry-run\\]$", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex DryRunLine();
}
