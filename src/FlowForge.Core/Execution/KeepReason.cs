namespace FlowForge.Core.Execution;

/// <summary>
/// Why an original stays. A real run reports <see cref="Changed"/> and <see cref="AlreadyThere"/>; a dry run foresees
/// every other one too.
/// </summary>
internal enum KeepReason
{
    /// <summary>It does not have to stay.</summary>
    None,

    /// <summary>Its size or write time changed during the run, so a delivery may be incomplete.</summary>
    Changed,

    /// <summary>A branch found its file already there; nothing is deleted on the strength of a comparison.</summary>
    AlreadyThere,

    /// <summary>A branch of it fails.</summary>
    Failed,

    /// <summary>A file is at one of its destinations and is not replaced, whatever it holds.</summary>
    NotReplaced,

    /// <summary>This run saves a file under its name.</summary>
    Claimed,

    /// <summary>Its path runs through a link that cannot be followed or leads elsewhere than at the start.</summary>
    LeadsElsewhere,

    /// <summary>A step made a branch of it and did not pass it on.</summary>
    LeftOut,

    /// <summary>No branch of it reaches an output that moves files.</summary>
    NotMoved,
}
