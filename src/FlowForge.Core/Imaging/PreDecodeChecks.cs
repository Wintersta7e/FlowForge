using FlowForge.Core.Models;
using Microsoft.Extensions.Logging;

namespace FlowForge.Core.Imaging;

/// <summary>
/// The checks an image node runs before it reads any content, in live and dry runs alike, so a dry run reports
/// the refusal a live run would. Each one reads only configuration or a file's size, and returns true after
/// failing the job with an error that starts with the node's type key.
/// </summary>
internal static class PreDecodeChecks
{
    internal const long MaxFileSizeBytes = 500L * 1024 * 1024;

    /// <summary>
    /// Fails the job when <paramref name="target"/>, the format the node would write for the file's name, is null.
    /// <paramref name="writable"/> are the file name endings it can write; <paramref name="advice"/> follows them.
    /// </summary>
    internal static bool FailIfTargetUnresolved(
        FileJob job, string typeKey, ImageFormat? target, IReadOnlyList<string> writable, string advice, ILogger logger)
    {
        if (target is not null)
        {
            return false;
        }

        string files = job.Extension.Length == 0 ? "files without an extension" : $"{job.Extension} files";
        Fail(job, typeKey, $"{files} cannot be written. Files named {ImageFormats.OneOf(writable)} can{advice}.", logger);
        return true;
    }

    /// <summary>Fails the job when the file it reads is larger than <see cref="MaxFileSizeBytes"/>.</summary>
    internal static bool FailIfTooLarge(FileJob job, string typeKey, ILogger logger)
    {
        if (WhyTooLarge(job.ContentPath) is not { } reason)
        {
            return false;
        }

        Fail(job, typeKey, reason, logger);
        return true;
    }

    /// <summary>What to tell someone whose file is larger than <see cref="MaxFileSizeBytes"/>; null when it is not.</summary>
    internal static string? WhyTooLarge(string path)
    {
        long length = new FileInfo(path).Length;
        return length <= MaxFileSizeBytes ? null : $"File too large ({length / (1024 * 1024)} MB, max 500 MB).";
    }

    /// <summary>Fails the job when the file it reads is, by its name, a picture no node here can open.</summary>
    internal static bool FailIfUnreadableByName(FileJob job, string typeKey, ILogger logger)
    {
        if (ImageFormats.WhyUnreadable(job.ContentPath) is not { } reason)
        {
            return false;
        }

        Fail(job, typeKey, reason, logger);
        return true;
    }

    /// <summary>Fails the job with what the user reads and one line in the log.</summary>
    internal static void Fail(FileJob job, string typeKey, string detail, ILogger logger)
    {
        job.Status = FileJobStatus.Failed;
        job.ErrorMessage = $"{typeKey}: {detail}";
        job.NodeLog.Add(job.ErrorMessage);
        logger.LogWarning("{NodeType} refused {File}: {Reason}", typeKey, job.OriginalPath, job.ErrorMessage);
    }
}
