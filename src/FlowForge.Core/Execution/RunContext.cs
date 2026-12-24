using System.Collections.Concurrent;
using FlowForge.Core.Imaging;
using FlowForge.Core.Models;
using FlowForge.Core.Nodes.Base;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlowForge.Core.Execution;

/// <summary>The state one pipeline run shares with every node it calls.</summary>
public sealed class RunContext : IDisposable
{
    private const string LockFileName = ".lock";

    private const UnixFileMode PrivateFolderMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private readonly Lock _gate = new();
    private readonly Lock _folderGate = new();
    private readonly ILogger _logger;

    /// <summary>Live jobs whose content is each staged file; only paths this run handed out are tracked.</summary>
    private readonly Dictionary<string, int> _references = new(StringComparer.Ordinal);

    /// <summary>Each job <see cref="Branch"/> made and no check has taken yet, with the id of the job it was made from.</summary>
    private readonly Dictionary<Guid, (FileJob Branch, Guid Source)> _untaken = [];

    /// <summary>The date each original was taken, by its path. Several steps and branches may ask for it.</summary>
    private readonly ConcurrentDictionary<string, PhotoDate> _datesTaken = new(StringComparer.Ordinal);

    private readonly ConcurrentDictionary<string, bool> _withoutDateTaken = new(StringComparer.Ordinal);

    private string? _runDirectory;
    private FileStream? _lock;

    public RunContext(bool dryRun, string? stagingRoot)
        : this(dryRun, stagingRoot, FileComparison.OpenForReading)
    {
    }

    /// <summary>
    /// A context whose claims open the two files they compare with <paramref name="openForComparing"/>, and which tells
    /// <paramref name="logger"/> about its staging folder. <paramref name="folders"/> tells which paths are one folder.
    /// </summary>
    internal RunContext(bool dryRun, string? stagingRoot, Func<string, Stream> openForComparing, ILogger? logger = null, FolderMap? folders = null)
    {
        if (stagingRoot is not null && !Path.IsPathFullyQualified(stagingRoot))
        {
            throw new ArgumentException($"The staging root must be a fully qualified path: '{stagingRoot}'.", nameof(stagingRoot));
        }

        _logger = logger ?? NullLogger.Instance;
        DryRun = dryRun;
        StagingRoot = stagingRoot;
        RunId = Guid.NewGuid().ToString("N");
        Destinations = new DestinationRegistry(dryRun, openForComparing) { Folders = folders ?? new FolderMap() };
        Lineages = new LineageCounter(Destinations, dryRun);
    }

    public bool DryRun { get; }

    /// <summary>True when photos may be opened for the date they were taken: always in a real run, in a dry run on request.</summary>
    public bool ReadDates { get => field || !DryRun; init; }

    /// <summary>Dry run only: true once a step named a file after another date, since the one it was taken is not read.</summary>
    internal bool DatesNotRead { get; set; }

    /// <summary>How many originals a step found no date taken for.</summary>
    internal int WithoutDateTaken => _withoutDateTaken.Count;

    /// <summary>Opens a photo for the date it was taken.</summary>
    internal Func<string, Stream> OpenForDates { get; init; } = PhotoDate.Open;

    /// <summary>32 lowercase hex digits, unique to this run.</summary>
    public string RunId { get; }

    /// <summary>Every destination this run has claimed, across all its outputs.</summary>
    public DestinationRegistry Destinations { get; }

    /// <summary>
    /// True when any output of this run moves files, or a result takes the place of an input. An original then goes for
    /// every output at once, so each of them has its deliveries on disk first.
    /// </summary>
    internal bool OriginalsMayGo { get; set; }

    /// <summary>Waits until the names in a folder are on disk.</summary>
    internal Action<string> SyncFolder { get; init; } = FolderSync.ToDisk;

    /// <summary>The run's one count of open branches.</summary>
    internal LineageCounter Lineages { get; }

    /// <summary>
    /// Dry run only: files that ended before every destination was claimed, and with them their originals. What becomes
    /// of those depends on the claims still to come. Null once all are made.
    /// </summary>
    internal List<(FileJob Job, BranchEnd End)>? AwaitingClaims { get; set; } = [];

    /// <summary>Null when the user has no folder of their own to stage in.</summary>
    internal string? StagingRoot { get; }

    /// <summary>
    /// A fresh path for a staged file, in this run's private folder under the staging root. The first call
    /// creates the folder and locks it until <see cref="Dispose"/>. Throws <see cref="InvalidOperationException"/>
    /// in a dry run and <see cref="IOException"/> when there is no staging root, or the root or its parent is a
    /// link or, outside Windows, writable by other users.
    /// </summary>
    public string NewStagingPath(string extension)
    {
        ArgumentNullException.ThrowIfNull(extension);
        if (DryRun)
        {
            throw new InvalidOperationException("A dry run writes no staged files.");
        }

        string path;
        bool created;
        lock (_gate)
        {
            created = _runDirectory is null;
            _runDirectory ??= CreateRunDirectory();
            path = Path.Combine(_runDirectory, Guid.NewGuid().ToString("N") + extension);
            _references[path] = 0;
        }

        if (created)
        {
            _logger.LogInformation("This run keeps working copies in the staging folder '{Folder}' and deletes the folder when it ends.", Path.GetDirectoryName(path));
        }

        return path;
    }

    /// <summary>
    /// When the job's original was taken, read from the file once in a run. Throws when it cannot be opened, which says
    /// nothing about its date.
    /// </summary>
    internal async Task<PhotoDate> DateTakenAsync(FileJob job, CancellationToken ct)
    {
        if (!_datesTaken.TryGetValue(job.OriginalPath, out PhotoDate? date))
        {
            date = await PhotoDate.ReadAsync(job.OriginalPath, OpenForDates, ct).ConfigureAwait(false);
            _datesTaken[job.OriginalPath] = date;
        }

        return date;
    }

    /// <summary>Counts an original that was to be named after the date it was taken and has none.</summary>
    internal void CountWithoutDateTaken(FileJob job) => _withoutDateTaken[job.OriginalPath] = true;

    /// <summary>Releases the lock and deletes this run's staging folder.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _lock?.Dispose();
            _lock = null;
            if (_runDirectory is null)
            {
                return;
            }

            try
            {
                DeleteRunDirectory(_runDirectory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Could not delete the staging folder '{Folder}'. The next run removes it.", _runDirectory);
            }

            _runDirectory = null;
        }
    }

    /// <summary>
    /// Deletes the staging folders of runs that ended without cleaning up: direct children of
    /// <paramref name="stagingRoot"/> named like a run id whose lock can be taken. A folder whose lock is
    /// held belongs to a live run. Does nothing when the root or its parent is a link or, outside Windows,
    /// writable by other users; never throws.
    /// </summary>
    internal static void SweepStaleRuns(string stagingRoot, ILogger logger)
    {
        try
        {
            if (!Directory.Exists(stagingRoot) || UnsafeRootReason(stagingRoot) is not null)
            {
                return;
            }

            foreach (string child in Directory.EnumerateDirectories(stagingRoot))
            {
                string name = Path.GetFileName(child);
                if (name.Length != 32 || !name.All(char.IsAsciiHexDigitLower) || PathGuard.IsLink(new DirectoryInfo(child)))
                {
                    continue;
                }

                try
                {
                    using (new FileStream(Path.Combine(child, LockFileName), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    {
                    }

                    DeleteRunDirectory(child);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    logger.LogWarning(ex, "Staging sweep left {Folder} in place", child);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Staging sweep of {Root} failed", stagingRoot);
        }
    }

    /// <summary>
    /// Creates a folder files are saved in. Where an original may go, each new folder is itself on disk before this
    /// returns, also for a delivery that finds a folder another one has only just made.
    /// </summary>
    internal void CreateFolder(string path)
    {
        lock (_folderGate)
        {
            var parents = new List<string>();
            string folder = Path.GetFullPath(path);
            while (!Directory.Exists(folder) && Path.GetDirectoryName(folder) is { } parent)
            {
                parents.Add(parent);
                folder = parent;
            }

            Directory.CreateDirectory(path);
            if (OriginalsMayGo)
            {
                parents.ForEach(SyncFolder);
            }
        }
    }

    /// <summary>Points the job at a staged file and lets go of the content it pointed at before.</summary>
    internal void SetContent(FileJob job, string stagedPath)
    {
        lock (_gate)
        {
            string previous = job.ContentPath;
            if (_references.TryGetValue(stagedPath, out int count))
            {
                _references[stagedPath] = count + 1;
            }

            job.ContentPath = stagedPath;
            Release(previous);
        }
    }

    /// <summary>Counts one more live job reading the job's content.</summary>
    internal void RetainContent(FileJob job)
    {
        lock (_gate)
        {
            if (_references.TryGetValue(job.ContentPath, out int count))
            {
                _references[job.ContentPath] = count + 1;
            }
        }
    }

    /// <summary>
    /// A copy of <paramref name="job"/> for one more path through the pipeline, counted as a live branch from
    /// now on: it reads the job's content until it is given its own and must end before a moved original is
    /// deleted. Every extra job a transform returns must come from here; one it makes and does not return keeps
    /// the original.
    /// </summary>
    internal FileJob Branch(FileJob job)
    {
        FileJob branch = BranchForConnection(job);
        lock (_gate)
        {
            _untaken[branch.Id] = (branch, job.Id);
        }

        return branch;
    }

    /// <summary>The run's own <see cref="Branch"/>, for one more outgoing connection: no node has to return it.</summary>
    internal FileJob BranchForConnection(FileJob job)
    {
        FileJob branch = job.CloneForBranch();
        RetainContent(branch);
        Lineages.Branch(job, branch);
        return branch;
    }

    /// <summary>
    /// True, once, when <see cref="Branch"/> made <paramref name="extra"/> from <paramref name="job"/>.
    /// </summary>
    internal bool TakeBranch(FileJob extra, FileJob job)
    {
        lock (_gate)
        {
            return _untaken.Remove(extra.Id, out (FileJob Branch, Guid Source) made) && made.Source == job.Id;
        }
    }

    /// <summary>
    /// Ends every branch a node made and did not return, which keeps their originals; returns how many there were.
    /// </summary>
    internal int LeaveOutUntakenBranches()
    {
        lock (_gate)
        {
            int count = _untaken.Count;
            foreach ((FileJob branch, _) in _untaken.Values)
            {
                Lineages.LeaveOut(branch);
            }

            _untaken.Clear();
            return count;
        }
    }

    /// <summary>Counts one fewer live job reading the job's content; a staged file nobody reads is deleted.</summary>
    internal void ReleaseContent(FileJob job)
    {
        lock (_gate)
        {
            Release(job.ContentPath);
        }
    }

    /// <summary>
    /// Why no file may be staged under <paramref name="stagingRoot"/>: the root or its parent is a link or,
    /// outside Windows, other users can write in it. Null when both are safe.
    /// </summary>
    private static string? UnsafeRootReason(string stagingRoot)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(stagingRoot));
        foreach (string? path in new[] { root, Path.GetDirectoryName(root) })
        {
            if (path is null)
            {
                continue;
            }

            if (PathGuard.IsLink(new DirectoryInfo(path)))
            {
                return $"The staging folder '{path}' is a link; refusing to write through it.";
            }

            if (!OperatingSystem.IsWindows() && (File.GetUnixFileMode(path) & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != UnixFileMode.None)
            {
                return $"The staging folder '{path}' is writable by other users; refusing to write in it.";
            }
        }

        return null;
    }

    private string CreateRunDirectory()
    {
        if (StagingRoot is null)
        {
            throw new IOException("No per-user data folder was found to keep staged copies in; the shared temp folder is not used instead.");
        }

        // Staged files are copies of user content, and an injected root may sit in a folder other users can
        // write. Outside Windows the folders are created private first, so the check below refuses only a folder
        // someone else made or opened up.
        if (!OperatingSystem.IsWindows())
        {
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(StagingRoot));
            if (Path.GetDirectoryName(root) is { } parent)
            {
                Directory.CreateDirectory(parent, PrivateFolderMode);
            }

            Directory.CreateDirectory(root, PrivateFolderMode);
        }

        if (UnsafeRootReason(StagingRoot) is { } reason)
        {
            throw new IOException(reason);
        }

        string runDirectory = Path.Combine(StagingRoot, RunId);
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(runDirectory);
        }
        else
        {
            Directory.CreateDirectory(runDirectory, PrivateFolderMode);
        }

        try
        {
            _lock = new FileStream(Path.Combine(runDirectory, LockFileName), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        }
        catch
        {
            // No sweep would remove a folder without a lock file.
            Directory.Delete(runDirectory, recursive: true);
            throw;
        }

        return runDirectory;
    }

    /// <summary>
    /// Deletes a run's folder. When that fails the lock file may be gone already, and the sweep passes over a folder
    /// without one, so it is put back before the error goes on.
    /// </summary>
    private static void DeleteRunDirectory(string runDirectory)
    {
        try
        {
            Directory.Delete(runDirectory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            string lockFile = Path.Combine(runDirectory, LockFileName);
            if (Directory.Exists(runDirectory) && !File.Exists(lockFile))
            {
                File.Create(lockFile).Dispose();
            }

            throw;
        }
    }

    private void Release(string path)
    {
        if (!_references.TryGetValue(path, out int count))
        {
            return;
        }

        if (count > 1)
        {
            _references[path] = count - 1;
            return;
        }

        _references.Remove(path);
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // Dispose deletes the run folder.
        }
    }
}
