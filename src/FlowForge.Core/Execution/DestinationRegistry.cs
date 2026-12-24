using System.Collections.Concurrent;
using System.Globalization;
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
    /// Every path a claim returned, in its one form (<see cref="Folders"/>), keyed ignoring case, so two outputs that reach one
    /// folder by different paths see each other's claims. Each key keeps every spelling claimed, since on a
    /// case-sensitive disk two spellings are two files. A moved original found here is never deleted; every claim is
    /// made before the first delivery, so the set is complete before any original can be.
    /// </summary>
    private readonly Dictionary<string, List<(string Target, ClaimKind Kind)>> _claimedTargets = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Resolved: the folders the claimed files go to, but for output folders that are there. No file may take their names.</summary>
    private readonly HashSet<string> _claimedFolders = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Dry run only: folders where a job with an unresolved preview claims a destination. With one whose folder is part of
    /// its new name, <see cref="_unresolvedTrees"/> has the output folder: the real run may take it anywhere below.
    /// </summary>
    private readonly HashSet<string> _unresolvedFolders = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _unresolvedTrees = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Dry run only, resolved: names the real run may or may not claim, depending on what a comparison finds there or on
    /// whether the job that claims them gets that far.
    /// </summary>
    private readonly HashSet<string> _undecided = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Dry run only: like <see cref="_claimedFolders"/>, for claims the real run may not make.</summary>
    private readonly HashSet<string> _undecidedFolders = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The names found for jobs whose own name another file has, resolved. Another job may find its result there too.
    /// </summary>
    private readonly HashSet<string> _found = new(StringComparer.Ordinal);

    /// <summary>
    /// For each folder, the numbers of the <c>_n</c> names in it, by the name without the number. Read once: every claim
    /// is made before the first delivery, so the run adds nothing to it.
    /// </summary>
    private readonly ConcurrentDictionary<string, ILookup<string, int>> _numbered = new(StringComparer.Ordinal);

    private readonly Lock _gate = new();
    private readonly bool _dryRun;
    private readonly Func<string, Stream> _open;

    /// <param name="dryRun">True to compare sizes only: a dry run never opens a file.</param>
    /// <param name="openForComparing">Opens each of the two files a claim compares; the default reads them from disk.</param>
    internal DestinationRegistry(bool dryRun = false, Func<string, Stream>? openForComparing = null)
    {
        _dryRun = dryRun;
        _open = openForComparing ?? FileComparison.OpenForReading;
    }

    /// <summary>The one form of every path the run compares with another.</summary>
    internal FolderMap Folders { get; init; } = new();

    /// <summary>What is known of a file that exists where a job would go.</summary>
    private enum Existing
    {
        SameBytes,
        Different,

        /// <summary>Dry run only: the bytes would have to be read.</summary>
        Unknown,
    }

    /// <summary>
    /// Dry run only: true once a job ended before its output whose preview was unresolved. The real run may let it pass
    /// and claim any name, so no later claim is certain.
    /// </summary>
    internal bool MayMissJobs { get; set; }

    private enum NameState
    {
        Free,
        Claimed,

        /// <summary>Dry run only: an earlier job may or may not claim it.</summary>
        Undecided,
    }

    /// <summary>Dry run only: the folders whose existing files the run's outputs may replace.</summary>
    internal IReadOnlyList<string> ReplacedFolders { get; set; } = [];

    /// <summary>
    /// Claims <paramref name="destinationPath"/>, or a <c>_n</c> name beside it when this run already claimed it: the
    /// first one that is free or already holds the job's bytes. A destination that holds them is claimed as
    /// <see cref="ClaimKind.AlreadyThere"/>, whatever <paramref name="overwrite"/> says. When it holds something else and
    /// a <c>_n</c> name beside it holds them, that one is claimed: an earlier run saved them there, and what is at the
    /// destination may be all that is left of the file they clashed with. Throws <see cref="IOException"/>
    /// when the destination holds something else and <paramref name="overwrite"/> is off, or when it cannot be
    /// compared, and <see cref="InvalidOperationException"/> when the path runs through a link below
    /// <paramref name="outputRoot"/>. A file in the place of a folder the destination needs refuses it too. No lock is held while files are read.
    /// </summary>
    public async Task<DestinationClaim> ClaimAsync(
        FileJob job,
        string outputRoot,
        string destinationPath,
        bool overwrite,
        string? backupSuffix,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(outputRoot);
        ArgumentNullException.ThrowIfNull(destinationPath);

        // A job the real run may refuse before it gets here leaves the name to others.
        bool mayNotArrive = _dryRun && MarkUnresolvedFolder(job, outputRoot, destinationPath);
        if (!job.NameIsGuess)
        {
            return await ClaimNameAsync(job, outputRoot, destinationPath, overwrite, backupSuffix, mayNotArrive, ct).ConfigureAwait(false);
        }

        // Refused under every name.
        RefuseUnusableRoot(outputRoot);
        StateOfFolders(FoldersFor(outputRoot, Path.Combine(outputRoot, Path.GetFileName(destinationPath))));
        try
        {
            return await ClaimNameAsync(job, outputRoot, destinationPath, overwrite, backupSuffix, mayNotArrive, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            job.MayFailAtRun = true;
            job.NodeLog.Add($"Not decided yet: {ex.Message} The date the photo was taken may give another name. [dry-run]");
            return new DestinationClaim(destinationPath, IsAbsent(destinationPath) ? ClaimKind.New : ClaimKind.ComparedAtRun, BackupPath: null);
        }
    }

    private async Task<DestinationClaim> ClaimNameAsync(
        FileJob job,
        string outputRoot,
        string destinationPath,
        bool overwrite,
        string? backupSuffix,
        bool mayNotArrive,
        CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();

            // Checked before anything is created: a folder created under a linked folder lands outside the output.
            RefuseUnusableFolders(outputRoot, destinationPath);
            string[] folders = FoldersFor(outputRoot, destinationPath);
            NameState folderState = StateOfFolders(folders);

            Decision decision = await DecideAsync(job, destinationPath, overwrite, backupSuffix, ct).ConfigureAwait(false);
            decision = decision with { DependsOnOthers = decision.DependsOnOthers || folderState == NameState.Undecided };
            if (TryRecord(decision, folders, mayNotArrive))
            {
                if (_dryRun)
                {
                    MarkPreview(job, decision);
                }

                return decision.Claim;
            }

            // Another caller took the name while the files were read, so what was read no longer decides anything.
        }
    }

    /// <summary>
    /// <see cref="KeepReason.LeadsElsewhere"/> when <paramref name="original"/> no longer resolves to
    /// <paramref name="resolvedAtDiscovery"/> (a link on its path changed during the run) or its links cannot be
    /// resolved, <see cref="KeepReason.Claimed"/> when a claim of this run names it: a doubtful delete is skipped rather
    /// than made. Otherwise <see cref="KeepReason.None"/>. One lookup, then a same-file check only on a hit.
    /// </summary>
    internal KeepReason WhyKept(string original, string? resolvedAtDiscovery)
    {
        string? resolved = Folders.TryResolve(original);
        if (resolved is null || !string.Equals(resolved, resolvedAtDiscovery, StringComparison.Ordinal))
        {
            return KeepReason.LeadsElsewhere;
        }

        lock (_gate)
        {
            return ClaimsOn(original, resolved).Any() ? KeepReason.Claimed : KeepReason.None;
        }
    }

    /// <summary>Dry run only: whether the real run saves other bytes under the name of an original.</summary>
    internal Replacement ReplacementOf(string original, string resolved)
    {
        lock (_gate)
        {
            ClaimKind[] claims = [.. ClaimsOn(original, resolved)];
            if (claims.Any(kind => kind is ClaimKind.Replace or ClaimKind.ReplaceWithBackup))
            {
                return Replacement.Certain;
            }

            if (claims.Any(kind => kind.IsComparedAtRun()))
            {
                return Replacement.Possible;
            }
        }

        // A job whose name is unknown, or that this dry run lost on the way, may take any name in those folders.
        return (MayMissJobs || MayBeClaimedAtRun(resolved)) && ReplacedFolders.Any(folder => Folders.IsWithin(resolved, folder))
            ? Replacement.Possible
            : Replacement.None;
    }

    /// <summary>
    /// Dry run only: true when the real run may still claim the resolved path of an original, because a claim on it is
    /// undecided or a job of unknown name goes to its folder.
    /// </summary>
    internal bool MayBeClaimedAtRun(string resolved)
    {
        lock (_gate)
        {
            return _undecided.Contains(resolved) || IsUnresolved(Path.GetDirectoryName(resolved) ?? string.Empty);
        }
    }

    /// <summary>Dry run only: whether a job of unknown name may take one in <paramref name="folder"/>.</summary>
    private bool IsUnresolved(string folder)
    {
        if (_unresolvedFolders.Contains(folder))
        {
            return true;
        }

        for (string? current = folder; _unresolvedTrees.Count > 0 && !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
        {
            if (_unresolvedTrees.Contains(current))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A dangling link counts as present.</summary>
    private static bool IsAbsent(string path) =>
        !File.Exists(path) && !Directory.Exists(path) && new FileInfo(path).LinkTarget == null;

    /// <summary>
    /// Refuses the destination when it, or any existing folder between the output folder and it, is a
    /// link, or when a file is where one of its folders has to be. The output folder itself may be a link.
    /// Only attributes are read, so a dry run reports the same refusal.
    /// </summary>
    private static void RefuseUnusableFolders(string outputRoot, string destinationPath)
    {
        string root = RefuseUnusableRoot(outputRoot);
        string destination = Path.GetFullPath(destinationPath);
        string current = root;
        foreach (string component in Path.GetRelativePath(root, destination).Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, component);
            if (!RefuseLink(current))
            {
                return;
            }

            if (current.Length < destination.Length)
            {
                RefuseFileAsFolder(current);
            }
        }
    }

    /// <summary>Refuses an output folder that is, or lies below, a file; otherwise returns its full path.</summary>
    private static string RefuseUnusableRoot(string outputRoot)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputRoot));
        string existing = root;
        while (IsAbsent(existing) && Path.GetDirectoryName(existing) is { } parent)
        {
            existing = parent;
        }

        RefuseFileAsFolder(existing);
        return root;
    }

    private static void RefuseFileAsFolder(string path)
    {
        if (!Directory.Exists(path) && !IsAbsent(path))
        {
            throw new IOException(File.Exists(path)
                ? $"'{path}' is a file, so no folder can be made there."
                : $"'{path}' is a link that leads nowhere, so no folder can be made there.");
        }
    }

    /// <summary>
    /// The folders the destination needs, resolved: those between the output folder and it, and of the output folder and
    /// the folders above it the ones this run has to make.
    /// </summary>
    private string[] FoldersFor(string outputRoot, string destinationPath)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputRoot));
        var folders = new List<string>();
        for (string? missing = root; missing is not null && IsAbsent(missing); missing = Path.GetDirectoryName(missing))
        {
            folders.Add(Folders.Resolve(missing));
        }

        string below = Path.GetRelativePath(root, Path.GetDirectoryName(Path.GetFullPath(destinationPath)) ?? root);
        if (!string.Equals(below, ".", StringComparison.Ordinal))
        {
            string current = root;
            folders.AddRange(below.Split(Path.DirectorySeparatorChar).Select(component => Folders.Resolve(current = Path.Combine(current, component))));
        }

        return [.. folders];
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

    /// <summary>
    /// Undecided when an earlier job of a dry run may or may not save a file where one of the folders has to be. Throws
    /// <see cref="IOException"/> when one certainly does.
    /// </summary>
    private NameState StateOfFolders(string[] folders)
    {
        NameState state = NameState.Free;
        lock (_gate)
        {
            foreach (string folder in folders)
            {
                if (_claimedTargets.ContainsKey(folder) && !Directory.Exists(folder))
                {
                    throw new IOException($"'{folder}' is a file this run saves, so no folder can be made there.");
                }

                if (_undecided.Contains(folder))
                {
                    state = NameState.Undecided;
                }
            }
        }

        return state;
    }

    /// <summary>Where the job's file goes and how, with nothing recorded yet.</summary>
    private async Task<Decision> DecideAsync(FileJob job, string destinationPath, bool overwrite, string? backupSuffix, CancellationToken ct)
    {
        // A folder there is one this run makes, or that an earlier one made: the file gets the same number both times.
        NameState state = Directory.Exists(destinationPath) ? NameState.Claimed : StateOf(destinationPath);
        if (state == NameState.Claimed && IsFound(destinationPath)
            && await CompareAsync(job, destinationPath, ct).ConfigureAwait(false) == Existing.SameBytes)
        {
            return new Decision(new DestinationClaim(destinationPath, ClaimKind.AlreadyThere, BackupPath: null)) { Shared = true };
        }

        if (state != NameState.Free)
        {
            Decision beside = await FindNameBesideAsync(job, destinationPath, ct).ConfigureAwait(false)
                ?? throw new IOException($"'{destinationPath}' is already taken, and no free name was found after 10,000 tries.");
            if (state == NameState.Claimed)
            {
                return beside;
            }

            (ClaimKind? replaces, IEnumerable<string> names) = await ForeseeIfFreeAsync(job, destinationPath, overwrite, backupSuffix, ct).ConfigureAwait(false);
            return beside with { DependsOnOthers = true, ReplacesIfFree = replaces, Undecided = [.. beside.Undecided, .. names] };
        }

        if (IsAbsent(destinationPath))
        {
            return new Decision(new DestinationClaim(destinationPath, ClaimKind.New, BackupPath: null));
        }

        Existing existing = await CompareAsync(job, destinationPath, ct).ConfigureAwait(false);
        if (existing == Existing.SameBytes)
        {
            return new Decision(new DestinationClaim(destinationPath, ClaimKind.AlreadyThere, BackupPath: null));
        }

        (string? found, IReadOnlyList<string> possible) = await FindEarlierResultAsync(job, destinationPath, ct).ConfigureAwait(false);
        if (found is not null)
        {
            return new Decision(new DestinationClaim(found, ClaimKind.AlreadyThere, BackupPath: null)) { Found = true };
        }

        bool comparedAtRun = existing == Existing.Unknown || possible.Count > 0;
        NameState backupState = overwrite && backupSuffix is not null ? StateOf(destinationPath + backupSuffix) : NameState.Free;
        if (comparedAtRun && (!overwrite || backupState == NameState.Claimed))
        {
            // A real run claims a name only when its bytes are the same, so a later job may still get it.
            return new Decision(new DestinationClaim(destinationPath, ClaimKind.ComparedAtRun, BackupPath: null))
            {
                NeverReplaces = true,
                LeavesName = existing == Existing.Different,
                Undecided = existing == Existing.Unknown ? [destinationPath, .. possible] : possible,
            };
        }

        if (!overwrite)
        {
            throw new IOException($"'{destinationPath}' already exists and differs from the new file, and 'overwrite' is off.");
        }

        IReadOnlyList<string> backupNames = backupSuffix is null ? [] : BackupNames(destinationPath, backupSuffix);
        string? backupPath = backupNames.Count == 0 ? null : backupNames[^1];
        if (comparedAtRun)
        {
            return new Decision(new DestinationClaim(destinationPath, backupPath is null ? ClaimKind.MayReplace : ClaimKind.MayReplaceWithBackup, BackupPath: null))
            {
                // A backup name that an earlier job may take would refuse this one, and a result found elsewhere spares the file here.
                DependsOnOthers = possible.Count > 0 || backupState == NameState.Undecided,
                Undecided = [.. backupNames, .. possible],
            };
        }

        return new Decision(new DestinationClaim(destinationPath, backupPath is null ? ClaimKind.Replace : ClaimKind.ReplaceWithBackup, backupPath))
        {
            DependsOnOthers = backupState == NameState.Undecided || backupNames.Any(name => StateOf(name) == NameState.Undecided),
            Undecided = backupNames.Count > 1 ? backupNames : [],
        };
    }

    /// <summary>
    /// Dry run only: what the real run may do when an undecided destination turns out free: how it may replace the file
    /// there, null when it never does, and the names it may claim besides, an earlier result's or a backup's.
    /// </summary>
    private async Task<(ClaimKind? Replaces, IEnumerable<string> Names)> ForeseeIfFreeAsync(FileJob job, string destinationPath, bool overwrite, string? backupSuffix, CancellationToken ct)
    {
        if (IsAbsent(destinationPath))
        {
            return (null, []);
        }

        (_, IReadOnlyList<string> possible) = await FindEarlierResultAsync(job, destinationPath, ct).ConfigureAwait(false);

        // A backup name that is certainly taken refuses the file instead.
        if (!overwrite || (backupSuffix is not null && StateOf(destinationPath + backupSuffix) == NameState.Claimed))
        {
            return (null, possible);
        }

        bool sameBytes = await CompareAsync(job, destinationPath, ct).ConfigureAwait(false) == Existing.SameBytes;
        return backupSuffix is null
            ? (sameBytes ? null : ClaimKind.MayReplace, possible)
            : (sameBytes ? null : ClaimKind.MayReplaceWithBackup, possible.Concat(BackupNames(destinationPath, backupSuffix)));
    }

    /// <summary>
    /// The name the existing file is saved under before it is replaced, last; before it, in a dry run, the names the
    /// real run takes instead when the earlier jobs that may want them do not.
    /// </summary>
    private List<string> BackupNames(string destinationPath, string backupSuffix)
    {
        string backupPath = destinationPath + backupSuffix;
        if (StateOf(backupPath) == NameState.Claimed)
        {
            throw new IOException($"'{destinationPath}' cannot be backed up to '{backupPath}': this run already delivers a file there.");
        }

        // An earlier run's backup may hold the only copy of the user's file, so it is never replaced.
        var names = new List<string>();
        foreach (string name in NamesBeside(backupPath).Prepend(backupPath))
        {
            NameState state = IsAbsent(name) ? StateOf(name) : NameState.Claimed;
            if (state != NameState.Claimed)
            {
                names.Add(name);
            }

            if (state == NameState.Free)
            {
                return names;
            }
        }

        throw new IOException($"'{destinationPath}' cannot be backed up: no free backup name was found after 10,000 tries.");
    }

    /// <summary>
    /// The first <c>_n</c> name beside a claimed path that is free, or that already holds the job's bytes, so a second
    /// run finds the names the first one gave. A link is neither. Null when there is none. In a dry run every name that
    /// only a comparison can settle is noted, and the first possible one is previewed.
    /// </summary>
    private async Task<Decision?> FindNameBesideAsync(FileJob job, string destinationPath, CancellationToken ct)
    {
        var possible = new List<DestinationClaim>();
        bool undecidedBefore = false;
        foreach (string name in NamesBeside(destinationPath))
        {
            NameState state = StateOf(name);
            undecidedBefore |= state == NameState.Undecided;
            if (state != NameState.Free)
            {
                continue;
            }

            if (IsAbsent(name))
            {
                possible.Add(new DestinationClaim(name, ClaimKind.New, BackupPath: null));
                break;
            }

            if (Directory.Exists(name) || PathGuard.IsLink(new FileInfo(name)))
            {
                continue;
            }

            Existing existing = await CompareAsync(job, name, ct).ConfigureAwait(false);
            if (existing == Existing.SameBytes)
            {
                possible.Add(new DestinationClaim(name, ClaimKind.AlreadyThere, BackupPath: null));
                break;
            }

            if (existing == Existing.Unknown)
            {
                possible.Add(new DestinationClaim(name, ClaimKind.ComparedAtRun, BackupPath: null));
            }
        }

        if (possible.Count == 0)
        {
            return null;
        }

        return possible.Count == 1 && !undecidedBefore && possible[0].Kind != ClaimKind.ComparedAtRun
            ? new Decision(possible[0])
            : new Decision(possible[0]) { DependsOnOthers = true, Undecided = [.. possible.Select(claim => claim.Path)] };
    }

    /// <summary>
    /// The lowest <c>_n</c> name beside an existing destination that already holds the job's bytes; numbers may be
    /// missing, since the user may have taken files away. In a dry run, every name a comparison may find instead. Names
    /// this run claimed belong to other files. The job's own original is no result of it, and where it is the
    /// destination itself no other file took the name.
    /// </summary>
    private async Task<(string? Found, IReadOnlyList<string> Possible)> FindEarlierResultAsync(FileJob job, string destinationPath, CancellationToken ct)
    {
        var possible = new List<string>();
        if (PathGuard.MayBeSameFile(job.OriginalPath, destinationPath))
        {
            return (null, possible);
        }

        string folder = Path.GetDirectoryName(destinationPath) ?? string.Empty;
        ILookup<string, int> numbered = _numbered.GetOrAdd(folder, ListNumbered);
        foreach (string name in numbered[Path.GetFileName(destinationPath)].Distinct().Order().Select(number => NameBeside(destinationPath, number)))
        {
            if (StateOf(name) == NameState.Claimed || !File.Exists(name) || PathGuard.IsLink(new FileInfo(name))
                || PathGuard.MayBeSameFile(job.OriginalPath, name))
            {
                continue;
            }

            Existing existing = await CompareAsync(job, name, ct).ConfigureAwait(false);
            if (existing == Existing.Different)
            {
                continue;
            }

            if (!_dryRun)
            {
                return (name, possible);
            }

            possible.Add(name);
        }

        return (null, possible);
    }

    /// <summary>The numbers of the names in a folder that a clash could have given, by the name that clashed.</summary>
    private static ILookup<string, int> ListNumbered(string folder)
    {
        var numbered = new List<(string Name, int Number)>();
        try
        {
            foreach (string path in Directory.EnumerateFiles(folder))
            {
                string stem = Path.GetFileNameWithoutExtension(path);
                int underscore = stem.LastIndexOf('_');
                string digits = stem[(underscore + 1)..];
                if (underscore >= 0 && int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int number)
                    && number is > 0 and <= MaxSuffix && digits[0] != '0')
                {
                    numbered.Add((stem[..underscore] + Path.GetExtension(path), number));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"'{folder}' could not be searched for files an earlier run saved there: {ex.Message}", ex);
        }

        return numbered.ToLookup(entry => entry.Name, entry => entry.Number, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Whether the file at <paramref name="path"/> holds what this run would put there. Name and date prove nothing; a
    /// different size proves the opposite without reading.
    /// </summary>
    private async Task<Existing> CompareAsync(FileJob job, string path, CancellationToken ct)
    {
        try
        {
            if (!job.ContentRewrittenAtRun)
            {
                // One path is one file, with nothing to ask the disk about. One folder by two paths is no proof on its own:
                // a copied drive may pass for the first one.
                if (string.Equals(path, job.ContentPath, StringComparison.Ordinal)
                    || (string.Equals(Folders.Resolve(path), Folders.Resolve(job.ContentPath), StringComparison.Ordinal)
                        && PathGuard.IsSameFile(path, job.ContentPath)))
                {
                    return Existing.SameBytes;
                }

                if (new FileInfo(path).Length != new FileInfo(job.ContentPath).Length)
                {
                    return Existing.Different;
                }
            }

            if (_dryRun)
            {
                return Existing.Unknown;
            }

            return await FileComparison.HaveSameBytesAsync(job.ContentPath, path, _open, ct).ConfigureAwait(false)
                ? Existing.SameBytes
                : Existing.Different;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"'{path}' already exists and could not be compared with the new file: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Records the claim and the folders it needs unless one of the names was taken since it was decided; as undecided
    /// when it depends on others or <paramref name="mayNotArrive"/> says that the real run may never get to make it.
    /// </summary>
    private bool TryRecord(Decision decision, string[] folders, bool mayNotArrive)
    {
        if (decision.Shared)
        {
            return true;
        }

        DestinationClaim claim = decision.Claim;
        string[] paths = claim.BackupPath is null ? [claim.Path] : [claim.Path, claim.BackupPath];

        // Resolved before anything is recorded, so a path that cannot be resolved refuses the whole claim.
        string[] targets = [.. paths.Select(Folders.Resolve)];
        bool open = mayNotArrive || decision.DependsOnOthers;
        string[] undecided = [.. decision.Undecided.Select(Folders.Resolve), .. open ? targets : []];
        lock (_gate)
        {
            if (paths.Any(IsClaimed) || targets.Any(t => _claimedTargets.ContainsKey(t) || _claimedFolders.Contains(t))
                || folders.Any(folder => _claimedTargets.ContainsKey(folder) && !Directory.Exists(folder)))
            {
                return false;
            }

            _undecided.UnionWith(undecided);
            if (decision.Found)
            {
                _found.Add(targets[0]);
            }

            (open ? _undecidedFolders : _claimedFolders).UnionWith(folders);

            for (int i = 0; i < paths.Length; i++)
            {
                if (!decision.LeavesName && !undecided.Contains(targets[i], StringComparer.OrdinalIgnoreCase))
                {
                    _claimed.Add(Path.GetFullPath(paths[i]));
                    AddTarget(targets[i], i == 0 ? claim.Kind : ClaimKind.New);
                }
            }

            return true;
        }
    }

    /// <summary>
    /// Before a dry-run claim, refused ones included: a claim in a folder where a job of unknown name claims earlier is
    /// unresolved too, since what that job takes is unknown. Returns whether the real run may see this job end before
    /// its claim, or claim another name.
    /// </summary>
    private bool MarkUnresolvedFolder(FileJob job, string outputRoot, string destinationPath)
    {
        // A folder that cannot be resolved refuses the claim itself.
        string? folder = Folders.TryResolve(Path.GetDirectoryName(Path.GetFullPath(destinationPath)) ?? string.Empty);
        string? tree = job.MadeFolders is { Length: 0 } && !job.MayMakeFoldersAtRun ? null : Folders.TryResolve(outputRoot);
        lock (_gate)
        {
            if (MayMissJobs || (folder is not null && IsUnresolved(folder)))
            {
                job.PreviewMarker = PreviewMarker.Unresolved;
            }

            if (job.PreviewMarker == PreviewMarker.Unresolved && folder is not null)
            {
                _unresolvedFolders.Add(folder);
                if (tree is not null)
                {
                    _unresolvedTrees.Add(tree);
                }
            }
        }

        return job.PreviewMarker is not null || job.MayFailAtRun;
    }

    /// <summary>
    /// Marks a dry-run job whose claim the real run may decide otherwise, and notes what the claim does to a file there
    /// and when it keeps the original either way. A comparison settles only the names it is about, so it leaves the rest
    /// of the folder alone.
    /// </summary>
    private static void MarkPreview(FileJob job, Decision decision)
    {
        if (decision.DependsOnOthers)
        {
            job.PreviewMarker = PreviewMarker.Unresolved;
        }
        else if (decision.Claim.Kind.IsComparedAtRun())
        {
            job.PreviewMarker ??= PreviewMarker.CheckedAtRun;
        }

        job.PreviewClaim = decision.ReplacesIfFree ?? decision.Claim.Kind;

        // A job that found its bytes there says so itself, also where it found them in its own original.
        job.KeepsOriginal = decision.NeverReplaces ? KeepReason.NotReplaced
            : decision.Claim.Kind != ClaimKind.AlreadyThere && PathGuard.MayBeSameFile(job.OriginalPath, decision.Claim.Path) ? KeepReason.Claimed
            : KeepReason.None;
    }

    private void AddTarget(string target, ClaimKind kind)
    {
        if (!_claimedTargets.TryGetValue(target, out List<(string Target, ClaimKind Kind)>? claims))
        {
            claims = [];
            _claimedTargets[target] = claims;
        }

        claims.Add((target, kind));
    }

    /// <summary>How the claims on the file at <paramref name="original"/> treat it: one lookup, then a same-file check only on a hit.</summary>
    private IEnumerable<ClaimKind> ClaimsOn(string original, string resolved) =>
        _claimedTargets.TryGetValue(resolved, out List<(string Target, ClaimKind Kind)>? claims)
            ? claims.Where(claim => PathGuard.MayBeSameFile(original, claim.Target)).Select(claim => claim.Kind)
            : [];

    private static IEnumerable<string> NamesBeside(string path) =>
        Enumerable.Range(1, MaxSuffix).Select(suffix => NameBeside(path, suffix));

    private static string NameBeside(string path, int suffix) => Path.Combine(
        Path.GetDirectoryName(path) ?? string.Empty,
        string.Create(CultureInfo.InvariantCulture, $"{Path.GetFileNameWithoutExtension(path)}_{suffix}{Path.GetExtension(path)}"));

    /// <summary>Whether the claim on the name was made by a job that only found its result there.</summary>
    private bool IsFound(string path)
    {
        lock (_gate)
        {
            // The common answer when many files share one name, and it needs no walk through the path's links.
            if (_found.Count == 0)
            {
                return false;
            }
        }

        string target = Folders.Resolve(path);
        lock (_gate)
        {
            return _found.Contains(target);
        }
    }

    /// <summary>Whether this run claimed the name, under this path or under any other that leads to the same place.</summary>
    private NameState StateOf(string path)
    {
        lock (_gate)
        {
            // The common answer when many files share one name, and it needs no walk through the path's links.
            if (IsClaimed(path))
            {
                return NameState.Claimed;
            }
        }

        string target = Folders.Resolve(path);
        lock (_gate)
        {
            if (_claimedTargets.ContainsKey(target) || _claimedFolders.Contains(target))
            {
                return NameState.Claimed;
            }

            return _undecided.Contains(target) || _undecidedFolders.Contains(target) ? NameState.Undecided : NameState.Free;
        }
    }

    private bool IsClaimed(string path) => _claimed.Contains(Path.GetFullPath(path));

    /// <summary>One claim before it is recorded.</summary>
    private sealed record Decision(DestinationClaim Claim)
    {
        /// <summary>
        /// Dry run only: the job may get another name or be refused, depending on what a comparison finds or on whether
        /// an earlier job gets as far as its claim.
        /// </summary>
        public bool DependsOnOthers { get; init; }

        /// <summary>The job's own name holds another file, and its result was found under this one.</summary>
        public bool Found { get; init; }

        /// <summary>Another job found its result here, and this one's is the same: there is nothing left to record.</summary>
        public bool Shared { get; init; }

        /// <summary>Dry run only: the file there is not replaced, whether it holds the same bytes or not.</summary>
        public bool NeverReplaces { get; init; }

        /// <summary>
        /// Dry run only: the file there is known to differ, so the real run finds the result under another name or refuses
        /// the job. Either way it leaves this name to later jobs.
        /// </summary>
        public bool LeavesName { get; init; }

        /// <summary>
        /// Dry run only: how the real run may replace the file under the name the job asked for, when the earlier job that
        /// may want that name leaves it. The claim is then on a name beside it.
        /// </summary>
        public ClaimKind? ReplacesIfFree { get; init; }

        /// <summary>Dry run only: the names the real run may or may not claim for this job.</summary>
        public IReadOnlyList<string> Undecided { get; init; } = [];
    }
}
