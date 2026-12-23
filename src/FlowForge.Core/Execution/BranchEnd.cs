namespace FlowForge.Core.Execution;

/// <summary>What the end of one branch settled.</summary>
/// <param name="CompletesDiscovery">True when it was the last live branch of the file a source found.</param>
/// <param name="MovedOriginals">The originals `move` is now done with; empty while any branch lives and when they stay for a reason the log has already given.</param>
/// <param name="Keep">Why those originals stay although every branch ended well.</param>
internal sealed record BranchEnd(bool CompletesDiscovery, IReadOnlyList<string> MovedOriginals, KeepReason Keep)
{
    public static BranchEnd Open { get; } = new(CompletesDiscovery: false, [], KeepReason.None);

    public static BranchEnd Complete { get; } = new(CompletesDiscovery: true, [], KeepReason.None);

    /// <summary>Dry run only: set by the last branch of an original that a move can reach; to be asked once every claim is made.</summary>
    public Func<OriginalForecast>? Forecast { get; init; }
}
