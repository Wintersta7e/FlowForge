namespace FlowForge.Core.Execution;

/// <summary>Why a moved original stays although no branch of it failed.</summary>
internal enum KeepReason
{
    /// <summary>It does not have to stay.</summary>
    None,

    /// <summary>Its size or write time changed during the run, so a delivery may be incomplete.</summary>
    Changed,

    /// <summary>A branch found its file already there; nothing is deleted on the strength of a comparison.</summary>
    AlreadyThere,
}
