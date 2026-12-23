using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Base;

namespace FlowForge.Core.Execution;

/// <summary>
/// The one count of open branches. Each file a source finds is a discovery: one live branch when found, one more
/// per clone or extra job, one fewer per ended job. The end that takes a discovery to zero completes it, and the end
/// that takes the last discovery of an original to zero decides, under the same lock, whether a move deletes it.
/// </summary>
/// <param name="destinations">The run's claims, asked before an original is deleted; null in a dry run, which deletes nothing.</param>
internal sealed class LineageCounter(DestinationRegistry? destinations)
{
    private readonly Lock _lock = new();

    /// <summary>The discovery of each live job. An ended job is removed, so none is counted down twice.</summary>
    private readonly Dictionary<Guid, Discovery> _discoveryOf = [];

    /// <summary>
    /// Keyed by the path resolved through links, so two paths to one file share an original, and ignoring case, so
    /// two originals differing only in case share one too: a doubtful delete is skipped rather than made.
    /// </summary>
    private readonly Dictionary<string, Original> _originals = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Starts the count of one discovered file. In a live run its path is resolved and its size and write time are
    /// noted now, so a delete can later be refused when the path no longer names that file or the file changed.
    /// </summary>
    public void AddOriginal(FileJob job)
    {
        string path = job.OriginalPath;
        string? resolved = destinations is null ? null : PathGuard.TryResolvePath(path);
        FileStamp? stamp = destinations is null ? null : TryStamp(path);
        lock (_lock)
        {
            // A path that cannot be resolved matches no other and is never deleted.
            Original? original = null;
            if (resolved is null || !_originals.TryGetValue(resolved, out original))
            {
                original = new Original();
                if (resolved is not null)
                {
                    _originals[resolved] = original;
                }
            }

            var discovery = new Discovery(original, path, resolved, stamp) { Live = 1 };
            original.Discoveries.Add(discovery);
            _discoveryOf[job.Id] = discovery;
        }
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

    /// <summary>Records that a move output has the job's file in place.</summary>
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
            discovery.Live--;
            if (discovery.Live > 0)
            {
                return BranchEnd.Open;
            }

            return destinations is null || original.Keep || !original.Moved || original.Discoveries.Exists(d => d.Live > 0)
                ? BranchEnd.Complete
                : EndMoved(original, destinations);
        }
    }

    /// <summary>
    /// A branch that was already there keeps the original, whatever the others delivered. Otherwise every path that led
    /// to it must still allow the delete. One that no longer resolves as it did, or that a claim of this run names, keeps
    /// it silently; a changed size or write time keeps it and is reported, since another program was still writing it
    /// and the delivery may be incomplete.
    /// </summary>
    private static BranchEnd EndMoved(Original original, DestinationRegistry destinations)
    {
        List<Discovery> discoveries = original.Discoveries;

        // Several paths to one file are one delete.
        var files = discoveries.DistinctBy(d => d.Resolved, StringComparer.Ordinal).Select(d => d.Path).ToList();
        if (original.AlreadyThere)
        {
            return new BranchEnd(CompletesDiscovery: true, files, KeepReason.AlreadyThere);
        }

        if (!discoveries.TrueForAll(d => destinations.MayDelete(d.Path, d.Resolved)))
        {
            return BranchEnd.Complete;
        }

        bool changed = discoveries.Exists(d => d.Stamp is not { } stamp || stamp != TryStamp(d.Path));
        return new BranchEnd(CompletesDiscovery: true, files, changed ? KeepReason.Changed : KeepReason.None);
    }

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

    /// <summary>One file on disk, whatever paths led to it.</summary>
    private sealed class Original
    {
        public List<Discovery> Discoveries { get; } = [];

        /// <summary>Set once by any branch that failed or was left out, and never cleared.</summary>
        public bool Keep { get; set; }

        /// <summary>Set once by any branch whose destination already held its bytes, and never cleared.</summary>
        public bool AlreadyThere { get; set; }

        /// <summary>True once a move output has delivered the file.</summary>
        public bool Moved { get; set; }
    }
}
