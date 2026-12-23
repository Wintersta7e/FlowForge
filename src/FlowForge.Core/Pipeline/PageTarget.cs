namespace FlowForge.Core.Pipeline;

/// <summary>One node setting that takes the answer to a <see cref="PageQuestion"/>.</summary>
/// <param name="Node">The node's id.</param>
/// <param name="Key">The setting's key in the node's config.</param>
/// <param name="Subfolder">For a folder answer, the one folder below it that this setting gets; null for the answer itself.</param>
public sealed record PageTarget(Guid Node, string Key, string? Subfolder = null);
