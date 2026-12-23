namespace FlowForge.Core.Pipeline.Templates;

/// <summary>A ready-made pipeline. <paramref name="OnStartScreen"/> is false for one that is kept without a card.</summary>
public record PipelineTemplate(string Id, string Name, string ShortName, string Description, PipelineGraph Graph, bool OnStartScreen = true)
{
    /// <summary>What a pipeline made from this template is called until it is saved.</summary>
    public string FileName => ShortName.ToLowerInvariant().Replace(' ', '-') + ".ffpipe";
}
