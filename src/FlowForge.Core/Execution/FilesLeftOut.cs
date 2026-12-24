namespace FlowForge.Core.Execution;

/// <summary>
/// The run did not read <paramref name="Count"/> files as input, because they lie in one of its output folders below an
/// input folder: they are results, not originals.
/// </summary>
public sealed record FilesLeftOut(int Count) : PipelineProgressEvent
{
    /// <summary>The same in words, as the log has it.</summary>
    public string Message => Count == 1 ? "1 file in the output folder was left out." : $"{Count} files in the output folder were left out.";
}
