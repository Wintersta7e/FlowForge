namespace FlowForge.Core.Execution;

/// <summary>What the end of one branch settled.</summary>
/// <param name="CompletesDiscovery">True when it was the last live branch of the file a source found.</param>
/// <param name="MovedOriginals">The originals `move` is now done with; empty while any branch lives and when they must stay.</param>
/// <param name="Changed">True when those originals changed during the run, so they stay although every delivery succeeded.</param>
internal sealed record BranchEnd(bool CompletesDiscovery, IReadOnlyList<string> MovedOriginals, bool Changed)
{
    public static BranchEnd Open { get; } = new(CompletesDiscovery: false, [], Changed: false);

    public static BranchEnd Complete { get; } = new(CompletesDiscovery: true, [], Changed: false);
}
