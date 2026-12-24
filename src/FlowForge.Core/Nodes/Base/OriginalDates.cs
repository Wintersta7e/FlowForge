using FlowForge.Core.Models;

namespace FlowForge.Core.Nodes.Base;

/// <summary>
/// The dates of a file belong to its original, whatever a step wrote since; only its size is that of its current
/// content. Linux cannot set when a file was created, so a working copy always looks new there.
/// </summary>
internal static class OriginalDates
{
    /// <summary>When the original was created; null when it is no longer there.</summary>
    internal static DateTime? CreatedUtc(FileJob job) => File.Exists(job.OriginalPath) ? File.GetCreationTimeUtc(job.OriginalPath) : null;

    /// <summary>When the original was last changed; null when it is no longer there.</summary>
    internal static DateTime? ModifiedUtc(FileJob job) => File.Exists(job.OriginalPath) ? File.GetLastWriteTimeUtc(job.OriginalPath) : null;

    /// <summary>
    /// Gives a file a step wrote for the job the original's modified date, which the output then copies. To be called once
    /// the file is written and closed, as writing changes the date again.
    /// </summary>
    internal static void GiveTo(string writtenFile, FileJob job)
    {
        if (ModifiedUtc(job) is { } modified)
        {
            File.SetLastWriteTimeUtc(writtenFile, modified);
        }
    }
}
