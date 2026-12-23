namespace FlowForge.Core.Pipeline;

/// <summary>One question on a <see cref="PipelinePage"/>. All its targets are settings of the same kind.</summary>
/// <param name="Label">What is asked, such as "From".</param>
/// <param name="Help">A few words beside the answer, such as its unit; null for none.</param>
/// <param name="Targets">The settings the answer goes into; at least one.</param>
public sealed record PageQuestion(string Label, string? Help, IReadOnlyList<PageTarget> Targets);
