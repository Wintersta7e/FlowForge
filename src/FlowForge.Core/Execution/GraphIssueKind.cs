namespace FlowForge.Core.Execution;

public enum GraphIssueKind
{
    NoNodes,
    UnknownNodeType,
    UnknownSourceNode,
    UnknownTargetNode,
    Cycle,
    DuplicateConnection,
    ConnectionIntoSource,
    ConnectionOutOfOutput,
    InertNode,

    /// <summary>A step refuses its own settings; reported by <see cref="NodeConfigCheck"/>, not by the graph check.</summary>
    NodeNotConfigured,
}
