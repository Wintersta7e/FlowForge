using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FlowForge.Core.Execution;
using FlowForge.Core.Models;

namespace FlowForge.UI.ViewModels;

/// <summary>One row of the results: what became of one file at one output, or before it reached any.</summary>
public class FileJobLogEntryViewModel : ViewModelBase
{
    private readonly string? _originalPath;
    private readonly string? _destinationPath;

    /// <summary>The file it was made from, below the input folder when one holds it. Empty for a failure of the run itself.</summary>
    public string SourceText { get; }

    /// <summary>The output folder's name and the path below it; null when no output decided on one.</summary>
    public string? DestinationText { get; }

    /// <summary>Why the file failed or was skipped; null when it did neither.</summary>
    public string? Reason { get; }

    /// <summary>In a dry run, that the file would or may replace another, and what only the run can tell; null when there is nothing to say.</summary>
    public string? Marker { get; }

    public FileJobStatus Status { get; }
    public string StatusText { get; }
    public bool IsFailed => Status == FileJobStatus.Failed;
    public bool IsSkipped => Status == FileJobStatus.Skipped;
    public IReadOnlyList<string> NodeLog { get; }
    public string Timestamp { get; }

    /// <summary>The full paths, then what each node did; the message itself for a failure of the run.</summary>
    public string? Details => _originalPath is null
        ? Reason
        : string.Join(Environment.NewLine, FullPaths().Concat(NodeLog));

    internal FileJobLogEntryViewModel(FileJob job, RunFolders folders, DateTime endedAt)
        : this(job.Status, job.NodeLog as IReadOnlyList<string> ?? job.NodeLog.ToList(), endedAt)
    {
        // Made full here: a pipeline may name its folders relative to the folder the app runs in.
        _originalPath = Path.GetFullPath(job.OriginalPath);
        _destinationPath = job.DestinationPath is { } destination ? Path.GetFullPath(destination) : null;
        SourceText = folders.ShowSource(_originalPath);
        DestinationText = _destinationPath is not null ? folders.ShowDestination(_destinationPath) : null;

        // Only a filter drops a file without an error, and only an output finds one already there.
        Reason = job.AlreadyThere ? "already there with the same content"
            : job.ErrorMessage is { Length: > 0 } message ? message
            : IsSkipped ? "dropped by a filter"
            : null;
        string? replaces = job.PreviewClaim switch
        {
            ClaimKind.Replace => "replaces a file",
            ClaimKind.ReplaceWithBackup => "replaces a file, keeps a backup",
            ClaimKind.MayReplace => "may replace a file",
            ClaimKind.MayReplaceWithBackup => "may replace a file, keeps a backup",
            _ => null,
        };
        string? open = job.PreviewMarker switch
        {
            PreviewMarker.CheckedAtRun => "checked at the run",
            PreviewMarker.Unresolved => "name decided at the run",
            _ => null,
        };
        Marker = replaces is not null && open is not null ? $"{replaces}, {open}" : replaces ?? open;
    }

    private FileJobLogEntryViewModel(FileJobStatus status, IReadOnlyList<string> nodeLog, DateTime endedAt, string? reason = null)
    {
        SourceText = string.Empty;
        Status = status;
        Reason = reason;
        NodeLog = nodeLog;
        Timestamp = endedAt.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

        StatusText = status switch
        {
            FileJobStatus.Succeeded => "OK",
            FileJobStatus.Failed => "FAIL",
            FileJobStatus.Skipped => "SKIP",
            _ => status.ToString().ToUpperInvariant()
        };
    }

    // A failure of the run itself rather than of one file: no file, the message as its reason.
    public static FileJobLogEntryViewModel ForRunError(string message) =>
        new(FileJobStatus.Failed, Array.Empty<string>(), DateTime.Now, message);

    private IEnumerable<string> FullPaths()
    {
        yield return "From: " + _originalPath;
        if (_destinationPath is not null)
        {
            yield return "To: " + _destinationPath;
        }
    }
}
