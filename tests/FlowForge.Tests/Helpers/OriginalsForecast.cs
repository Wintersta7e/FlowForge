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
/// deletes, replaces and leaves alone. Paths are resolved, so a file two paths lead to is one original.
/// </summary>
internal sealed partial record OriginalsForecast(
    ExecutionResult Dry,
    ExecutionResult Live,
    IReadOnlyDictionary<string, string> Said,
    IReadOnlySet<string> Gone,
    IReadOnlySet<string> Changed,
    IReadOnlyList<string> Broken)
{
    public const string Delete = "delete";
    public const string Keep = "keep";
    public const string Replace = "replace";

    /// <summary>Deleted or kept, but not replaced.</summary>
    public const string Undecided = "undecided";

    /// <summary>Replaced or kept, but not deleted.</summary>
    public const string MayBeReplaced = "may be replaced";

    /// <summary>Deleted, replaced or kept.</summary>
    public const string Anything = "anything";

    /// <summary>Runs the pipeline dry, with every file under <paramref name="trapped"/> closed to readers, then for real. One that reads dates opens photos, so nothing can be closed to it.</summary>
    public static async Task<OriginalsForecast> CompareAsync(PipelineGraph graph, string stagingRoot, string? trapped = null, NodeRegistry? registry = null, bool readDates = false)
    {
        var runner = new PipelineRunner(registry ?? NodeRegistry.CreateDefault(NullLoggerFactory.Instance), NullLogger<PipelineRunner>.Instance, stagingRoot: stagingRoot);
        ExecutionResult dry;
        using (trapped is null ? null : ContentOpenTrap.Arm(Directory.GetFiles(trapped, "*", SearchOption.AllDirectories)))
        {
            dry = await runner.RunAsync(graph, dryRun: true, readDates, progress: null, CancellationToken.None);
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

        // Everything around, not only what the pipeline reads: what it replaces is judged by what was there.
        string[] folders = [.. graph.Nodes.Where(n => n.Config.ContainsKey("path")).Select(n => n.Config["path"].GetString()!).Where(Directory.Exists).Distinct(StringComparer.Ordinal)];
        StringComparison spelling = CaseSensitivityProbe.IsCaseSensitive(Path.GetDirectoryName(stagingRoot)!) ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var before = folders.SelectMany(f => Directory.GetFiles(f, "*", SearchOption.AllDirectories)).Concat(originals).Select(PathGuard.ResolvePath)
            .Distinct(StringComparer.FromComparison(spelling)).ToDictionary(path => path, File.ReadAllBytes, StringComparer.FromComparison(spelling));
        ExecutionResult live = await runner.RunAsync(graph);
        var gone = originals.Where(o => !File.Exists(o)).ToHashSet(StringComparer.Ordinal);
        var changed = originals.Where(o => !gone.Contains(o) && !File.ReadAllBytes(o).SequenceEqual(before[o])).ToHashSet(StringComparer.Ordinal);
        return new OriginalsForecast(
            dry,
            live,
            said,
            gone,
            changed,
            [.. LostResults(graph, live, before, [.. gone, .. changed], spelling), .. SavedAfterAll(dry, live), .. LeftBehind(folders), .. ReplacedInsteadOfFound(live, before), .. WrongAboutDestinations(dry, live, before)]);
    }

    /// <summary>Every way in which the dry run and the real run contradict each other.</summary>
    public IReadOnlyList<string> Contradictions()
    {
        var found = new List<string>(Broken);
        found.AddRange(Gone.Where(g => !Said.ContainsKey(g)).Select(g => $"'{g}' is gone and the dry run said nothing"));
        foreach ((string original, string said) in Said)
        {
            string became = Gone.Contains(original) ? Delete : Changed.Contains(original) ? Replace : Keep;
            string[] allowed = said switch
            {
                Undecided => [Delete, Keep],
                MayBeReplaced => [Replace, Keep],
                Anything => [Delete, Replace, Keep],
                _ => [said],
            };
            if (!allowed.Contains(became, StringComparer.Ordinal))
            {
                found.Add($"'{original}' was announced as '{said}' and the real run made it '{became}'");
            }
        }

        AddCount(found, Dry.OriginalsToDelete, Delete);
        AddCount(found, Dry.OriginalsUndecided, Undecided, Anything);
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
                string verdict = match.Groups["verdict"].Value switch
                {
                    "would delete original" => Delete,
                    "would keep original" => Keep,
                    "would replace original" => Replace,
                    _ => match.Groups["open"].Value switch
                    {
                        "may be deleted or kept" => Undecided,
                        "may be replaced or kept" => MayBeReplaced,
                        "may be deleted, replaced or kept" => Anything,
                        _ => throw new InvalidOperationException($"No rule for '{line}'."),
                    },
                };
                yield return (PathGuard.ResolvePath(job.OriginalPath), verdict);
            }
        }
    }

    /// <summary>
    /// An original that was deleted or replaced must have been delivered, each of its deliveries must be where the run says,
    /// with its bytes where no step rewrote them, and none may have failed or found its file already there.
    /// </summary>
    private static IEnumerable<string> LostResults(PipelineGraph graph, ExecutionResult live, Dictionary<string, byte[]> before, IReadOnlyList<string> gone, StringComparison spelling)
    {
        bool picturesRewritten = graph.Nodes.Any(n => n.TypeKey.StartsWith("Image", StringComparison.Ordinal) || n.TypeKey is "MetadataRemove");
        foreach (string original in gone)
        {
            FileJob[] jobs = [.. live.Jobs.Where(j => PathGuard.ResolvePath(j.OriginalPath).Equals(original, spelling))];
            FileJob[] delivered = [.. jobs.Where(j => j.Status == FileJobStatus.Succeeded)];
            if (delivered.Length == 0 || jobs.Any(j => j.Status == FileJobStatus.Failed || j.AlreadyThere))
            {
                yield return $"'{original}' is gone although a branch of it was not delivered by this run";
            }

            foreach (FileJob job in delivered)
            {
                bool rewritten = picturesRewritten && !string.Equals(Path.GetExtension(original), ".txt", StringComparison.OrdinalIgnoreCase);
                if (!File.Exists(job.CurrentPath) || (!rewritten && !File.ReadAllBytes(job.CurrentPath).SequenceEqual(before[original])))
                {
                    yield return $"'{original}' is gone and its result is not at '{job.CurrentPath}'";
                }
            }
        }
    }

    /// <summary>A file the dry run is sure cannot be saved must not be saved.</summary>
    private static IEnumerable<string> SavedAfterAll(ExecutionResult dry, ExecutionResult live)
    {
        foreach (IGrouping<string, FileJob> jobs in dry.Jobs.GroupBy(j => j.OriginalPath, StringComparer.Ordinal))
        {
            int possible = jobs.Count(j => j.Status != FileJobStatus.Failed || j.PreviewMarker == PreviewMarker.Unresolved);
            int saved = live.Jobs.Count(j => j.Status == FileJobStatus.Succeeded && string.Equals(j.OriginalPath, jobs.Key, StringComparison.Ordinal));
            if (saved > possible)
            {
                yield return $"'{jobs.Key}' was saved {saved} times and the dry run left room for {possible}";
            }
        }
    }

    /// <summary>The second names of files that traded names must be gone after the run.</summary>
    private static IEnumerable<string> LeftBehind(string[] folders) =>
        folders.SelectMany(f => Directory.GetFiles(f, "*.kept", SearchOption.AllDirectories)).Select(path => $"'{path}' was left behind");

    /// <summary>
    /// A file is replaced only when none of the names a clash could have given the new one held it before, other than
    /// the new file's own original and the names other files of the run have.
    /// </summary>
    private static IEnumerable<string> ReplacedInsteadOfFound(ExecutionResult live, Dictionary<string, byte[]> before)
    {
        foreach (FileJob job in live.Jobs.Where(j => j.Status == FileJobStatus.Succeeded))
        {
            string target = PathGuard.ResolvePath(job.CurrentPath);
            if (!before.ContainsKey(target) || PathGuard.IsSameFile(job.OriginalPath, target) || !File.Exists(target))
            {
                continue;
            }

            byte[] saved = File.ReadAllBytes(target);
            for (int number = 1; number < 10; number++)
            {
                string beside = Path.Combine(Path.GetDirectoryName(target)!, $"{Path.GetFileNameWithoutExtension(target)}_{number}{Path.GetExtension(target)}");
                if (before.TryGetValue(beside, out byte[]? bytes) && bytes.SequenceEqual(saved)
                    && !PathGuard.MayBeSameFile(job.OriginalPath, beside)
                    && !live.Jobs.Any(other => other != job && string.Equals(PathGuard.ResolvePath(other.CurrentPath), beside, StringComparison.OrdinalIgnoreCase)))
                {
                    yield return $"'{target}' was replaced although '{beside}' already held the same";
                }
            }
        }
    }

    /// <summary>
    /// A file the dry run left no doubt about must be saved where it said, over another file only when it said so. No
    /// file is replaced unannounced, unless the dry run could not know its name, or whether a filter drops it, and marked it
    /// as unresolved. The number of files written is the one it gave, or less where it said that some are compared first.
    /// </summary>
    private static IEnumerable<string> WrongAboutDestinations(ExecutionResult dry, ExecutionResult live, Dictionary<string, byte[]> before)
    {
        foreach (FileJob job in dry.Jobs.Where(j => j is { Status: FileJobStatus.Succeeded, PreviewMarker: null, MayFailAtRun: false }))
        {
            bool replaces = job.PreviewClaim is ClaimKind.Replace or ClaimKind.ReplaceWithBackup;
            if (replaces != before.ContainsKey(PathGuard.ResolvePath(job.CurrentPath)))
            {
                yield return $"'{job.CurrentPath}' was announced as {job.PreviewClaim} and {(replaces ? "nothing was" : "a file was already")} there";
            }

            if (!live.Jobs.Any(j => j.Status == FileJobStatus.Succeeded && string.Equals(j.OriginalPath, job.OriginalPath, StringComparison.Ordinal)
                && string.Equals(j.CurrentPath, job.CurrentPath, StringComparison.Ordinal)))
            {
                yield return $"'{job.CurrentPath}' was announced as {job.PreviewClaim} and not saved";
            }
        }

        foreach (FileJob job in live.Jobs.Where(j => j.Status == FileJobStatus.Succeeded && before.ContainsKey(PathGuard.ResolvePath(j.CurrentPath))))
        {
            FileJob[] foretold = [.. dry.Jobs.Where(j => j.OutputNumber == job.OutputNumber && string.Equals(j.OriginalPath, job.OriginalPath, StringComparison.Ordinal))];
            FileJob[] sameName = [.. foretold.Where(j => IsNameOrBeside(j.CurrentPath, job.CurrentPath))];
            bool announced = sameName.Any(j => j.PreviewClaim is ClaimKind.Replace or ClaimKind.ReplaceWithBackup or ClaimKind.MayReplace or ClaimKind.MayReplaceWithBackup);
            bool nameUnknown = sameName.Length == 0 && foretold.Any(j => j.PreviewMarker == PreviewMarker.Unresolved);
            bool maybeDropped = dry.Jobs.Any(j => j is { OutputNumber: null, PreviewMarker: PreviewMarker.Unresolved } && string.Equals(j.OriginalPath, job.OriginalPath, StringComparison.Ordinal));
            if (!announced && !nameUnknown && !maybeDropped)
            {
                yield return $"'{job.CurrentPath}' was replaced and the dry run said {string.Join(", ", foretold.Select(j => $"{j.PreviewClaim} at '{j.CurrentPath}' ({j.Status}, {j.PreviewMarker})"))}";
            }
        }

        if (dry.Jobs.Any(j => j.PreviewMarker == PreviewMarker.Unresolved || j.MayFailAtRun))
        {
            yield break;
        }

        bool fewer = dry.Jobs.Any(j => j.PreviewClaim is { } claim && claim.IsComparedAtRun());
        bool mayNotOpen = dry.Jobs.Any(j => j.ContentRewrittenAtRun);
        if (live.Succeeded > dry.Succeeded || (live.Succeeded < dry.Succeeded && !fewer && !mayNotOpen))
        {
            yield return $"the dry run counts {dry.Succeeded} files to write and the real run wrote {live.Succeeded}";
        }
    }

    /// <summary>Whether a path is <paramref name="wanted"/> or a <c>_n</c> name a clash could have given instead.</summary>
    private static bool IsNameOrBeside(string path, string wanted)
    {
        string stem = Path.GetFileNameWithoutExtension(path);
        string beside = Path.GetFileNameWithoutExtension(wanted) + "_";
        return string.Equals(path, wanted, StringComparison.Ordinal)
            || (string.Equals(Path.GetDirectoryName(path), Path.GetDirectoryName(wanted), StringComparison.Ordinal)
                && string.Equals(Path.GetExtension(path), Path.GetExtension(wanted), StringComparison.Ordinal)
                && stem.StartsWith(beside, StringComparison.Ordinal) && stem[beside.Length..].All(char.IsAsciiDigit));
    }

    private void AddCount(List<string> found, int counted, params string[] verdicts)
    {
        int said = Said.Values.Count(verdicts.Contains);
        if (counted != said)
        {
            found.Add($"the result counts {counted} originals to {verdicts[0]} and the files' logs name {said}");
        }
    }

    [GeneratedRegex("^Move: (?<verdict>(would (delete|keep|replace) )?original) '(?<name>.+?)'( (?<open>may be [a-z, ]+))?.* \\[dry-run\\]$", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex DryRunLine();
}
