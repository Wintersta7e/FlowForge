namespace FlowForge.Core.Execution;

/// <summary>What a dry run knows about other bytes taking the place of an original, from the least to the most.</summary>
internal enum Replacement
{
    /// <summary>The file stays as it is, or goes.</summary>
    None,

    /// <summary>Files the dry run does not open decide.</summary>
    Possible,

    /// <summary>The real run saves another file, or the original's own result, under its name.</summary>
    Certain,
}
