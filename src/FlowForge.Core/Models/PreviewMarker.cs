namespace FlowForge.Core.Models;

/// <summary>Why a dry run's preview of a job may differ from what the real run does. Set only in a dry run.</summary>
public enum PreviewMarker
{
    /// <summary>
    /// The real run reads a file this dry run did not open: an image node opens the job's file and may still refuse it,
    /// or the destination exists and is compared with it.
    /// </summary>
    CheckedAtRun,

    /// <summary>The preview depends on something only the real run can read, so its name or order may differ.</summary>
    Unresolved,
}
