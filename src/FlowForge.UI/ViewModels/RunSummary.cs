using System;
using System.Collections.Generic;
using System.Linq;
using FlowForge.Core.Execution;
using FlowForge.Core.Imaging;
using FlowForge.Core.Models;

namespace FlowForge.UI.ViewModels;

/// <summary>The line above the results that says how a finished run or dry run went.</summary>
internal static class RunSummary
{
    public static string OfDryRun(ExecutionResult result)
    {
        if (result.TotalFiles == 0)
        {
            return "Dry run: no files found";
        }

        bool pictures = result.Jobs.All(job => ImageFormats.IsPictureName(job.OriginalPath));

        // A file that is compared first may turn out to be there already, or not to be replaced.
        string atMost = result.Jobs.Any(job => job.PreviewClaim is { } claim && claim.IsComparedAtRun()) ? "up to " : string.Empty;

        // One already there under another name is written after all when it gets the name it asked for.
        int written = result.Succeeded + result.Jobs.Count(job => job is { AlreadyThere: true, PreviewClaim: ClaimKind.MayReplace or ClaimKind.MayReplaceWithBackup });
        var parts = new List<string>
        {
            Count(result.TotalFiles, pictures ? "photo" : "file"),
            $"{atMost}{Count(written, "file")} would be written",
        };

        // Said early: the line is cut off at its end when the window is narrow.
        if (result.DatesNotRead)
        {
            parts.Add("dates taken not read");
        }

        int withBackup = Claimed(result, ClaimKind.ReplaceWithBackup);
        AddIfAny(parts, Claimed(result, ClaimKind.Replace) + withBackup, count => count == 1 ? "1 replaces a file" : $"{count} replace files");
        AddIfAny(parts, withBackup, count => $"{count} with a backup");
        AddIfAny(parts, Claimed(result, ClaimKind.MayReplace) + Claimed(result, ClaimKind.MayReplaceWithBackup), count => count == 1 ? "1 may replace a file" : $"up to {count} may replace files");
        AddIfAny(parts, result.OriginalsToDelete, count => $"{Count(count, "original")} would be deleted");
        AddIfAny(parts, result.OriginalsUndecided, count => $"{Count(count, "original")} deleted or kept, decided at the run");
        AddIfAny(parts, result.Failed, count => $"{count} failed");
        AddIfAny(parts, result.Skipped, _ => Skipped(result));
        AddIfAny(parts, result.WithoutDateTaken, WithoutDate);
        AddIfAny(parts, Marked(result, PreviewMarker.CheckedAtRun), count => $"{count} checked at the run");
        AddIfAny(parts, Marked(result, PreviewMarker.Unresolved), count => $"{Count(count, "name")} decided at the run");
        return "Dry run: " + string.Join(", ", parts);
    }

    public static string OfRun(ExecutionResult result)
    {
        double filesPerSec = result.Duration.TotalSeconds > 0
            ? result.TotalFiles / result.Duration.TotalSeconds
            : 0;
        string throughput = filesPerSec > 0 ? $", {filesPerSec:F1} files/sec" : string.Empty;
        return $"Run complete: {result.TotalFiles} files, {result.Succeeded} OK, {result.Failed} failed, {Skipped(result)}{(result.WithoutDateTaken > 0 ? ", " + WithoutDate(result.WithoutDateTaken) : string.Empty)} ({result.Duration.TotalMilliseconds:F0}ms{throughput})";
    }

    private static string WithoutDate(int count) => $"{count} without a date taken";

    private static string Skipped(ExecutionResult result) => result.AlreadyThere > 0
        ? $"{result.Skipped} skipped, {result.AlreadyThere} of them already there"
        : $"{result.Skipped} skipped";

    private static int Marked(ExecutionResult result, PreviewMarker marker) => result.Jobs.Count(job => job.PreviewMarker == marker);

    private static int Claimed(ExecutionResult result, ClaimKind claim) => result.Jobs.Count(job => job.PreviewClaim == claim);

    private static string Count(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";

    private static void AddIfAny(List<string> parts, int count, Func<int, string> text)
    {
        if (count > 0)
        {
            parts.Add(text(count));
        }
    }
}
