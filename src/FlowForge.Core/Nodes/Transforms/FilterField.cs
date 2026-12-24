namespace FlowForge.Core.Nodes.Transforms;

/// <summary>Something a condition of the Filter can look at.</summary>
/// <param name="Key">How the pipeline file writes it.</param>
/// <param name="Operators">
/// The comparisons that make sense for it, the first one being the usual one. An older file may hold another one that
/// still runs: it then compares text.
/// </param>
/// <param name="Example">A value of the kind it is compared with.</param>
public sealed record FilterField(string Key, IReadOnlyList<string> Operators, string Example);
