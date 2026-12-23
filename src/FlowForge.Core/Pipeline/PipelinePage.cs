namespace FlowForge.Core.Pipeline;

/// <summary>
/// The simple page a pipeline opens on: a few questions whose answers go into the settings of its nodes. It holds no
/// answers, so a value lives in one place only. The runner and the command line ignore it.
/// </summary>
/// <param name="Title">The page's heading.</param>
/// <param name="Description">One sentence saying what the pipeline does.</param>
/// <param name="Questions">What the page asks, in order.</param>
public sealed record PipelinePage(string Title, string Description, IReadOnlyList<PageQuestion> Questions);
