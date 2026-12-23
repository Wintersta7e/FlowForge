namespace FlowForge.Core.Execution;

/// <summary>What an output does with a claimed destination.</summary>
public enum ClaimKind
{
    /// <summary>The destination does not exist; delivery fails rather than replace one that appears meanwhile.</summary>
    New,

    /// <summary>The destination exists and is replaced.</summary>
    Replace,

    /// <summary>The destination exists; it becomes the backup and is replaced.</summary>
    ReplaceWithBackup,

    /// <summary>The destination already holds the bytes this run would put there: nothing is written.</summary>
    AlreadyThere,

    /// <summary>
    /// Dry run only: the destination exists, and only its bytes, which a dry run never reads, tell whether the file is
    /// already there. It is not replaced either way.
    /// </summary>
    ComparedAtRun,

    /// <summary>Dry run only: as <see cref="ComparedAtRun"/>, but other bytes are replaced.</summary>
    MayReplace,

    /// <summary>Dry run only: as <see cref="ComparedAtRun"/>, but other bytes become the backup and are replaced.</summary>
    MayReplaceWithBackup,
}
