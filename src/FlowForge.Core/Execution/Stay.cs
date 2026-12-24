namespace FlowForge.Core.Execution;

/// <summary>Whether an input stays where it is, so that no result may take its place.</summary>
internal enum Stay
{
    /// <summary>Its own results are saved, or are about to be.</summary>
    No,

    /// <summary>Dry run only: one of its results may turn out not to be saved.</summary>
    Possible,

    /// <summary>None of its results is saved, or one of them failed.</summary>
    Certain,
}
