using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Base;

namespace FlowForge.Core.Execution;

/// <summary>
/// The destinations one run has claimed, and the one rule that decides where each job's file goes.
/// Claims are made one at a time in the order the run hands jobs to outputs, so a run never replaces its
/// own output and the names it picks do not depend on how many deliveries run at once.
/// </summary>
public sealed class DestinationRegistry
{
    private const int MaxSuffix = 10_000;

    private readonly HashSet<string> _claimed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Every path a claim returned, resolved through links once, keyed ignoring case. Each key keeps every
    /// spelling claimed, since on a case-sensitive disk two spellings are two files. A moved original found
    /// here is never deleted; every claim is made before the first delivery, so the set is complete before
    /// any original can be.
    /// </summary>
    private readonly Dictionary<string, List<string>> _claimedTargets = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Dry run only: folders where a job with an unresolved preview claimed a destination.</summary>
    private readonly HashSet<string> _unresolvedFolders = new(StringComparer.OrdinalIgnoreCase);

    private readonly Lock _gate = new();

    internal DestinationRegistry()
    {
    }

    /// <summary>
    /// Claims <paramref name="destinationPath"/>, or the first free <c>_n</c> name beside it when this run
    /// already claimed it. Throws <see cref="IOException"/> when the destination exists and
    /// <paramref name="overwrite"/> is off, and <see cref="InvalidOperationException"/> when the path
    /// runs through a link below <paramref name="outputRoot"/>.
    /// </summary>
    public DestinationClaim Claim(string outputRoot, string destinationPath, bool overwrite, string? backupSuffix)
    {
        ArgumentNullException.ThrowIfNull(outputRoot);
        ArgumentNullException.ThrowIfNull(destinationPath);

        lock (_gate)
        {
            // Checked before anything is created: a folder created under a linked folder lands outside the output.
            RefuseLinkedComponents(outputRoot, destinationPath);

            DestinationClaim claim = Decide(destinationPath, overwrite, backupSuffix);
            string[] paths = claim.BackupPath is null ? [claim.Path] : [claim.Path, claim.BackupPath];

            // Resolved before anything is recorded, so a path that cannot be resolved refuses the whole claim.
            string[] targets = paths.Select(PathGuard.ResolvePath).ToArray();
            foreach (string path in paths)
            {
                Add(path);
            }

            foreach (string target in targets)
            {
                AddTarget(target);
            }

            return claim;
        }
    }

    /// <summary>
    /// After a dry-run claim: a claim in a folder where an unresolved preview claimed earlier is unresolved too,
    /// since the real name of that earlier file, and so the suffixes after it, are unknown.
    /// </summary>
    internal void MarkDryRunClaim(FileJob job, DestinationClaim claim)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(claim.Path)) ?? string.Empty;
        lock (_gate)
        {
            if (_unresolvedFolders.Contains(folder))
            {
                job.PreviewMarker = PreviewMarker.Unresolved;
            }
            else if (job.PreviewMarker == PreviewMarker.Unresolved)
            {
                _unresolvedFolders.Add(folder);
            }
        }
    }

    /// <summary>
    /// False when <paramref name="original"/> no longer resolves to <paramref name="resolvedAtDiscovery"/> (a link
    /// on its path changed during the run), when its links cannot be resolved, or when a claim of this run names
    /// it: a doubtful delete is skipped rather than made. One lookup, then a same-file check only on a hit.
    /// </summary>
    internal bool MayDelete(string original, string? resolvedAtDiscovery)
    {
        string? resolved = PathGuard.TryResolvePath(original);
        if (resolved is null || !string.Equals(resolved, resolvedAtDiscovery, StringComparison.Ordinal))
        {
            return false;
        }

        lock (_gate)
        {
            return !(_claimedTargets.TryGetValue(resolved, out List<string>? spellings)
                && spellings.Exists(target => PathGuard.MayBeSameFile(original, target)));
        }
    }

    /// <summary>A dangling link counts as present.</summary>
    private static bool IsAbsent(string path) =>
        !File.Exists(path) && !Directory.Exists(path) && new FileInfo(path).LinkTarget == null;

    /// <summary>
    /// Refuses the destination when it, or any existing folder between the output folder and it, is a
    /// link. The output folder itself may be a link. Only attributes are read, so a dry run reports the
    /// same refusal.
    /// </summary>
    private static void RefuseLinkedComponents(string outputRoot, string destinationPath)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputRoot));
        string current = root;
        foreach (string component in Path.GetRelativePath(root, Path.GetFullPath(destinationPath)).Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, component);
            if (!RefuseLink(current))
            {
                return;
            }
        }
    }

    /// <summary>
    /// Throws when the entry at <paramref name="path"/> is a link; returns whether an entry exists there.
    /// </summary>
    private static bool RefuseLink(string path)
    {
        var directory = new DirectoryInfo(path);
        FileSystemInfo entry = directory.Exists ? directory : new FileInfo(path);
        if (entry.Exists && PathGuard.IsLink(entry))
        {
            throw new InvalidOperationException($"FolderOutput: '{path}' is a link; refusing to deliver through it.");
        }

        return entry.Exists;
    }

    /// <summary>Where the job's file goes and how, with nothing recorded yet.</summary>
    private DestinationClaim Decide(string destinationPath, bool overwrite, string? backupSuffix)
    {
        if (IsClaimed(destinationPath))
        {
            string candidate = FirstFreeCandidate(destinationPath)
                ?? throw new IOException($"'{destinationPath}' is already delivered in this run, and no free name was found after 10,000 tries.");
            return new DestinationClaim(candidate, ClaimKind.New, BackupPath: null);
        }

        if (!IsAbsent(destinationPath))
        {
            if (!overwrite)
            {
                throw new IOException($"'{destinationPath}' already exists and 'overwrite' is off.");
            }

            if (backupSuffix is null)
            {
                return new DestinationClaim(destinationPath, ClaimKind.Replace, BackupPath: null);
            }

            string backupPath = destinationPath + backupSuffix;
            if (IsClaimed(backupPath))
            {
                throw new IOException($"'{destinationPath}' cannot be backed up to '{backupPath}': this run already delivers a file there.");
            }

            // An earlier run's backup may hold the only copy of the user's file, so it is never replaced.
            if (!IsAbsent(backupPath))
            {
                backupPath = FirstFreeCandidate(backupPath)
                    ?? throw new IOException($"'{destinationPath}' cannot be backed up: no free backup name was found after 10,000 tries.");
            }

            return new DestinationClaim(destinationPath, ClaimKind.ReplaceWithBackup, backupPath);
        }

        return new DestinationClaim(destinationPath, ClaimKind.New, BackupPath: null);
    }

    private void AddTarget(string target)
    {
        if (!_claimedTargets.TryGetValue(target, out List<string>? spellings))
        {
            spellings = [];
            _claimedTargets[target] = spellings;
        }

        if (!spellings.Contains(target, StringComparer.Ordinal))
        {
            spellings.Add(target);
        }
    }

    /// <summary>The first <c>_n</c> name beside the path that is neither claimed nor on disk, or null when none is free.</summary>
    private string? FirstFreeCandidate(string destinationPath)
    {
        string directory = Path.GetDirectoryName(destinationPath) ?? string.Empty;
        string nameWithoutExtension = Path.GetFileNameWithoutExtension(destinationPath);
        string extension = Path.GetExtension(destinationPath);
        for (int suffix = 1; suffix <= MaxSuffix; suffix++)
        {
            string candidate = Path.Combine(directory, $"{nameWithoutExtension}_{suffix}{extension}");
            if (!IsClaimed(candidate) && IsAbsent(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private bool IsClaimed(string path) => _claimed.Contains(Path.GetFullPath(path));

    private void Add(string path) => _claimed.Add(Path.GetFullPath(path));
}
