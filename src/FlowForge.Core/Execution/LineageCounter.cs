using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Base;

namespace FlowForge.Core.Execution;

/// <summary>
/// The one count of open branches. Each file a source finds is a discovery: one live branch when found, one more
/// per clone or extra job, one fewer per ended job. The end that takes a discovery to zero completes it, and the end
/// that takes the last discovery of an original to zero decides, under the same lock, whether a move deletes it.
/// </summary>
/// <param name="destinations">The run's claims, asked before an original is deleted.</param>
/// <param name="dryRun">True to say what the real run will do with each original, and to give none up for deletion.</param>
internal sealed class LineageCounter(DestinationRegistry destinations, bool dryRun = false)
{
    private readonly Lock _lock = new();

    /// <summary>The discovery of each live job. An ended job is removed, so none is counted down twice.</summary>
    private readonly Dictionary<Guid, Discovery> _discoveryOf = [];

    /// <summary>
    /// Keyed by the path resolved through links, so two paths to one file share an original. Paths that differ only in
    /// case share a key, not an original: the disk tells whether they are one file.
    /// </summary>
    private readonly Dictionary<string, List<Original>> _originals = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Starts the count of one discovered file. Its path is resolved and its size and write time are noted now, so a
    /// delete can later be refused when the path no longer names that file or the file changed.
    /// </summary>
    /// <param name="job">The file.</param>
    /// <param name="moveAhead">True when an output that moves files lies ahead of it, so a dry run says what becomes of it.</param>
    /// <returns>The resolved path and the size as noted, each null when it could not be read.</returns>
    public (string? Resolved, long? Size) AddOriginal(FileJob job, bool moveAhead = false)
    {
        string path = job.OriginalPath;
        string? resolved = PathGuard.TryResolvePath(path);
        FileStamp? stamp = TryStamp(path);
        lock (_lock)
        {
            Original original = OriginalAt(resolved);
            var discovery = new Discovery(original, path, resolved, stamp) { Live = 1 };
            original.Discoveries.Add(discovery);
            original.MoveAhead |= moveAhead;
            _discoveryOf[job.Id] = discovery;
        }

        return (resolved, stamp?.Length);
    }

    /// <summary>Counts <paramref name="branch"/> as one more live branch beside <paramref name="job"/>.</summary>
    public void Branch(FileJob job, FileJob branch)
    {
        lock (_lock)
        {
            if (_discoveryOf.TryGetValue(job.Id, out Discovery? discovery))
            {
                _discoveryOf[branch.Id] = discovery;
                discovery.Live++;
            }
        }
    }

    /// <summary>
    /// Ends a job a node left out of what it returned. It was never delivered, so its original stays.
    /// </summary>
    public void LeaveOut(FileJob job)
    {
        lock (_lock)
        {
            if (_discoveryOf.Remove(job.Id, out Discovery? discovery))
            {
                discovery.Original.Keep = true;
                discovery.Live--;
            }
        }
    }

    /// <summary>
    /// Gives the place of the job a node was given to the other job it returned instead. The original stays when that
    /// job names another file or already has a place, since what it delivers may not be the original's content.
    /// </summary>
    public void Replace(FileJob given, FileJob returned)
    {
        lock (_lock)
        {
            if (!_discoveryOf.TryGetValue(given.Id, out Discovery? discovery))
            {
                return;
            }

            if (_discoveryOf.TryGetValue(returned.Id, out Discovery? other))
            {
                other.Original.Keep = true;
                discovery.Original.Keep = true;
                return;
            }

            _discoveryOf.Remove(given.Id);
            _discoveryOf[returned.Id] = discovery;
            discovery.Original.Keep |= !string.Equals(given.OriginalPath, returned.OriginalPath, StringComparison.Ordinal);
        }
    }

    /// <summary>Records that a move output has the job's file in place; in a dry run, that it will take the file or may.</summary>
    public void RecordMove(FileJob job)
    {
        lock (_lock)
        {
            if (_discoveryOf.TryGetValue(job.Id, out Discovery? discovery))
            {
                discovery.Original.Moved = true;
            }
        }
    }

    /// <summary>
    /// Ends one job. A failure, or a file that was already there, is recorded before the count goes down, so whichever
    /// branch ends last sees it.
    /// </summary>
    public BranchEnd Complete(FileJob terminal)
    {
        lock (_lock)
        {
            if (!_discoveryOf.Remove(terminal.Id, out Discovery? discovery))
            {
                return BranchEnd.Open;
            }

            Original original = discovery.Original;
            original.Keep |= terminal.Status == FileJobStatus.Failed;
            original.AlreadyThere |= terminal.AlreadyThere;
            NoteForecast(original, terminal);
            discovery.Live--;
            if (discovery.Live > 0)
            {
                return BranchEnd.Open;
            }

            if (dryRun)
            {
                return original.MoveAhead && original.Discoveries.TrueForAll(d => d.Live == 0)
                    ? BranchEnd.Complete with { Forecast = () => Foresee(original) }
                    : BranchEnd.Complete;
            }

            return original.Keep || !original.Moved || original.Discoveries.Exists(d => d.Live > 0)
                ? BranchEnd.Complete
                : EndMoved(original);
        }
    }

    /// <summary>
    /// The original a resolved path leads to, new when no discovery led to it yet. Two spellings the disk cannot tell
    /// apart share one that is never deleted, since the results of one say nothing about the other.
    /// </summary>
    private Original OriginalAt(string? resolved)
    {
        // A path that cannot be resolved matches no other and is never deleted.
        if (resolved is null)
        {
            return new Original();
        }

        if (!_originals.TryGetValue(resolved, out List<Original>? variants))
        {
            variants = [];
            _originals[resolved] = variants;
        }

        Original? known = variants.Find(o => o.Discoveries.Exists(d => string.Equals(d.Resolved, resolved, StringComparison.Ordinal)));
        if (known is null)
        {
            foreach (Original variant in variants)
            {
                bool? same = TryIsSameFile(variant.Discoveries[0].Resolved!, resolved);
                if (same is not false)
                {
                    variant.MayBeTwoFiles |= same is null;
                    return variant;
                }
            }

            known = new Original();
            variants.Add(known);
        }

        return known;
    }

    /// <summary>Null when the disk does not tell.</summary>
    private static bool? TryIsSameFile(string path, string other)
    {
        try
        {
            return PathGuard.IsSameFile(path, other);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// A branch that was already there keeps the original, whatever the others delivered. Otherwise every path that led
    /// to it must still allow the delete. One that no longer resolves as it did, or that a claim of this run names, keeps
    /// it silently; a changed size or write time keeps it and is reported, since another program was still writing it
    /// and the delivery may be incomplete.
    /// </summary>
    private BranchEnd EndMoved(Original original)
    {
        List<Discovery> discoveries = original.Discoveries;
        List<string> files = FilesOf(original);
        if (original.AlreadyThere || original.MayBeTwoFiles)
        {
            return new BranchEnd(CompletesDiscovery: true, files, original.AlreadyThere ? KeepReason.AlreadyThere : KeepReason.MayBeAnotherFile);
        }

        if (!discoveries.TrueForAll(d => destinations.WhyKept(d.Path, d.Resolved) == KeepReason.None))
        {
            return BranchEnd.Complete;
        }

        bool changed = discoveries.Exists(d => d.Stamp is not { } stamp || stamp != TryStamp(d.Path));
        return new BranchEnd(CompletesDiscovery: true, files, changed ? KeepReason.Changed : KeepReason.None);
    }

    /// <summary>
    /// Notes what one ended branch of a dry run tells about its original. A marked preview may end otherwise in the real
    /// run, but a failure behind a step that only may refuse the file is a failure either way.
    /// </summary>
    private static void NoteForecast(Original original, FileJob terminal)
    {
        KeepReason known = terminal.PreviewMarker == PreviewMarker.Unresolved ? KeepReason.None
            : terminal.KeepsOriginal != KeepReason.None ? terminal.KeepsOriginal
            : terminal.AlreadyThere ? KeepReason.AlreadyThere
            : terminal.Status == FileJobStatus.Failed ? KeepReason.Failed
            : KeepReason.None;
        if (original.ForeseenKeep == KeepReason.None)
        {
            original.ForeseenKeep = known;
        }

        original.Undecided |= terminal.PreviewMarker is not null || terminal.MayFailAtRun;
    }

    /// <summary>
    /// What replaces the file comes first, whatever becomes of its branches; then what nobody can change, then what the
    /// real run has yet to find out. Asked only once every claim is made.
    /// </summary>
    private OriginalForecast Foresee(Original original)
    {
        lock (_lock)
        {
            Replacement replacement = original.Discoveries
                .Where(d => d.Resolved is not null)
                .Select(d => destinations.ReplacementOf(d.Path, d.Resolved!))
                .DefaultIfEmpty(Replacement.None)
                .Max();
            if (original.MayBeTwoFiles && replacement == Replacement.Certain)
            {
                replacement = Replacement.Possible;
            }

            KeepReason keep = original.ForeseenKeep != KeepReason.None ? original.ForeseenKeep
                : original.Keep ? KeepReason.LeftOut
                : !original.Moved ? KeepReason.NotMoved
                : original.MayBeTwoFiles ? KeepReason.MayBeAnotherFile
                : original.Discoveries.Select(d => destinations.WhyKept(d.Path, d.Resolved)).FirstOrDefault(reason => reason != KeepReason.None);
            bool undecided = keep == KeepReason.None
                && (original.Undecided || replacement == Replacement.Possible || original.Discoveries.Exists(d => destinations.MayBeClaimedAtRun(d.Resolved!)));
            return new OriginalForecast(FilesOf(original), keep, undecided, replacement);
        }
    }

    /// <summary>Several paths to one file are one delete, whatever their spelling.</summary>
    private static List<string> FilesOf(Original original) => original.MayBeTwoFiles
        ? [.. original.Discoveries.DistinctBy(d => d.Resolved, StringComparer.Ordinal).Select(d => d.Path)]
        : [original.Discoveries[0].Path];

    /// <summary>The file's size and write time, or null when it is missing or cannot be read.</summary>
    private static FileStamp? TryStamp(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? new FileStamp(info.Length, info.LastWriteTimeUtc) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private readonly record struct FileStamp(long Length, DateTime LastWriteTimeUtc);

    /// <summary>One file a source found, with what its path was then; resolved path and stamp are null when unreadable.</summary>
    private sealed record Discovery(Original Original, string Path, string? Resolved, FileStamp? Stamp)
    {
        public int Live { get; set; }
    }

    /// <summary>One file on disk, whatever paths led to it; two only when <see cref="MayBeTwoFiles"/>.</summary>
    private sealed class Original
    {
        public List<Discovery> Discoveries { get; } = [];

        /// <summary>Set once by any branch that failed or was left out, and never cleared.</summary>
        public bool Keep { get; set; }

        /// <summary>True when two spellings of a path led to it and nothing told whether they name one file.</summary>
        public bool MayBeTwoFiles { get; set; }

        /// <summary>Set once by any branch whose destination already held its bytes, and never cleared.</summary>
        public bool AlreadyThere { get; set; }

        /// <summary>True once a move output has delivered the file; in a dry run, once one will take it or may.</summary>
        public bool Moved { get; set; }

        /// <summary>True when an output that moves files lies ahead of a source that found the file.</summary>
        public bool MoveAhead { get; set; }

        /// <summary>Dry run only: the first reason a branch gave that holds whatever the real run finds.</summary>
        public KeepReason ForeseenKeep { get; set; }

        /// <summary>Dry run only: true once a branch ended whose end the real run may see differently.</summary>
        public bool Undecided { get; set; }
    }
}
