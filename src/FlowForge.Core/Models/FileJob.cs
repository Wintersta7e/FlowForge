using System.Text.Json.Serialization;
using FlowForge.Core.Execution;
using FlowForge.Core.Nodes.Base;

namespace FlowForge.Core.Models;

public class FileJob
{
    private string _currentPath = string.Empty;
    private string? _cachedExtension;
    private string? _cachedFileName;
    private string? _cachedDirectoryName;

    public Guid Id { get; } = Guid.NewGuid();

    /// <summary>Path that never changes — the original source file.</summary>
    public string OriginalPath { get; init; } = string.Empty;

    /// <summary>
    /// The input folder the file was found in or below, as a full path; empty when its source has none. An output that keeps
    /// folders keeps those below it.
    /// </summary>
    [JsonIgnore]
    public string SourceRoot { get; init; } = string.Empty;

    /// <summary>Current working path — mutated by transform nodes. Setting invalidates cached properties.</summary>
    public string CurrentPath
    {
        get => _currentPath;
        set
        {
            _currentPath = value;
            _cachedExtension = null;
            _cachedFileName = null;
            _cachedDirectoryName = null;
        }
    }

    /// <summary>
    /// Where the job's bytes are: the original until a transform rewrites the content, then a staged copy.
    /// <see cref="CurrentPath"/> carries the name; this carries the content. Left out of the CLI's
    /// JSON: a staged path is deleted before the result is printed.
    /// </summary>
    [JsonIgnore]
    public string ContentPath { get; set; } = string.Empty;

    /// <summary>Key-value metadata bag (EXIF, ID3, custom). Values are strings.</summary>
    public IDictionary<string, string> Metadata { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    public FileJobStatus Status { get; set; } = FileJobStatus.Pending;
    public string? ErrorMessage { get; set; }

    /// <summary>Null in a real run; in a dry run, why this job's preview may differ from the real run.</summary>
    public PreviewMarker? PreviewMarker { get; set; }

    /// <summary>
    /// Null in a real run; in a dry run, what the output would do at the destination: replace the file there, or compare
    /// it first. Null too while no output has decided. Where <see cref="PreviewMarker"/> is
    /// <see cref="Models.PreviewMarker.Unresolved"/>, the real run may still decide otherwise.
    /// </summary>
    public ClaimKind? PreviewClaim { get; internal set; }

    /// <summary>
    /// True when the job ended because its destination already held the bytes it would have put there, so nothing was
    /// written. Its <see cref="Status"/> is then <see cref="FileJobStatus.Skipped"/>, like that of a file a filter dropped.
    /// </summary>
    public bool AlreadyThere { get; internal set; }

    /// <summary>
    /// Where an output decided to put the file, also when writing it then failed. Null while no output has decided:
    /// the job was dropped or failed on the way, or its output refused it. Left out of the CLI's JSON, where
    /// <see cref="CurrentPath"/> already says where a delivered file is.
    /// </summary>
    [JsonIgnore]
    public string? DestinationPath { get; internal set; }

    /// <summary>
    /// Where the original stands among all the files the run found, counted from 0. Results arrive in the order they
    /// finish; this and <see cref="OutputNumber"/> put them back in order.
    /// </summary>
    [JsonIgnore]
    public int OriginalNumber { get; internal set; }

    /// <summary>Where the output the file was handed to stands among the pipeline's outputs, counted from 0; null while none got it.</summary>
    [JsonIgnore]
    public int? OutputNumber { get; internal set; }

    /// <summary>True in a dry run once the job passed a node that rewrites the content in the real run.</summary>
    internal bool ContentRewrittenAtRun { get; private set; }

    /// <summary>
    /// Dry run only: true once the job passed a node that reads the file in the real run and fails on a damaged one,
    /// without changing its content or name. The preview stands; whether the job gets that far is open.
    /// </summary>
    internal bool MayFailAtRun { get; set; }

    /// <summary>
    /// Dry run only: true once a step named the file after a date the dry run did not read. What a rule or the disk refuses
    /// under that name is no refusal yet.
    /// </summary>
    internal bool NameIsGuess { get; set; }

    /// <summary>Dry run only: true when a step made no folder of the unresolved name, but may of the one the run finds.</summary>
    internal bool MayMakeFoldersAtRun { get; set; }

    /// <summary>Dry run only: why this job keeps its original, whatever the real run finds in the files it opens.</summary>
    internal KeepReason KeepsOriginal { get; set; }

    /// <summary>Ordered log of what each node did to this file.</summary>
    public IList<string> NodeLog { get; init; } = new List<string>();

    /// <summary>Cached — recomputed lazily when <see cref="CurrentPath"/> changes.</summary>
    public string FileName => _cachedFileName ??= Path.GetFileName(_currentPath);

    /// <summary>Cached — recomputed lazily when <see cref="CurrentPath"/> changes.</summary>
    public string Extension => _cachedExtension ??= Path.GetExtension(_currentPath).ToLowerInvariant();

    /// <summary>Cached — recomputed lazily when <see cref="CurrentPath"/> changes.</summary>
    public string DirectoryName => _cachedDirectoryName ??= Path.GetDirectoryName(_currentPath) ?? string.Empty;

    /// <summary>
    /// The folders the rename steps made: that of <see cref="CurrentPath"/> below that of <see cref="OriginalPath"/>. Empty
    /// when they made none, null when the new path leads out of the original's folder.
    /// </summary>
    internal string? MadeFolders => Path.GetDirectoryName(OriginalPath) is { Length: > 0 } folder ? PathGuard.RelativeWithin(DirectoryName, folder) : string.Empty;

    /// <summary>Dry run only: the real run opens the file at this node, may refuse it, and rewrites its content.</summary>
    internal void MarkContentRewrittenAtRun()
    {
        ContentRewrittenAtRun = true;
        PreviewMarker ??= Models.PreviewMarker.CheckedAtRun;
    }

    /// <summary>
    /// A copy for one more outgoing connection: same paths and status, its own id, and its own
    /// metadata and log so one branch's changes never reach another.
    /// </summary>
    internal FileJob CloneForBranch() => new()
    {
        OriginalPath = OriginalPath,
        SourceRoot = SourceRoot,
        ContentPath = ContentPath,
        CurrentPath = CurrentPath,
        Status = Status,
        PreviewMarker = PreviewMarker,
        ContentRewrittenAtRun = ContentRewrittenAtRun,
        MayFailAtRun = MayFailAtRun,
        NameIsGuess = NameIsGuess,
        MayMakeFoldersAtRun = MayMakeFoldersAtRun,
        OriginalNumber = OriginalNumber,
        Metadata = new Dictionary<string, string>(Metadata, StringComparer.Ordinal),
        NodeLog = new List<string>(NodeLog),
    };
}
