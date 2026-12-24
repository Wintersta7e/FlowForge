using FlowForge.Core.Nodes.Base;
using FlowForge.Core.Pipeline;

namespace FlowForge.Core.Execution;

/// <summary>
/// Finds a pipeline that would file its own results again: it reads a folder with all its subfolders, saves back into
/// that folder, and its new names make folders there. An output folder of its own below the input folder is fine, since
/// a run leaves out the files in it.
/// </summary>
public static class FolderPatternCheck
{
    private const string Message = "The results go into the input folder, and the new names make folders there. The next run would pick up its own "
        + "results. Choose another output folder, or turn off \"Include Subfolders\".";

    /// <summary>
    /// One refusal for each output such results reach. Reads folders, never files. Steps that refuse their own settings
    /// are left to <see cref="NodeConfigCheck"/>.
    /// </summary>
    public static IReadOnlyList<GraphIssue> Check(PipelineGraph graph, NodeRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(registry);

        List<(Guid Id, string Folder)> sources = [.. Ready<ISourceNode>(graph, registry, NodeCategory.Source)
            .Where(source => source.Node.ReadsTreeOf is not null)
            .Select(source => (source.Definition.Id, source.Node.ReadsTreeOf!))];
        if (sources.Count == 0)
        {
            return [];
        }

        Guid[] makers = [.. Ready<ITransformNode>(graph, registry, NodeCategory.Transform).Where(step => step.Node.MakesFolders).Select(step => step.Definition.Id)];
        if (makers.Length == 0)
        {
            return [];
        }

        var folders = new FolderMap();
        ILookup<Guid, Guid> next = graph.Connections.ToLookup(c => c.FromNode, c => c.ToNode);
        ILookup<Guid, Guid> previous = graph.Connections.ToLookup(c => c.ToNode, c => c.FromNode);
        var issues = new List<GraphIssue>();
        foreach ((NodeDefinition definition, IOutputNode output) in Ready<IOutputNode>(graph, registry, NodeCategory.Output))
        {
            HashSet<Guid> before = PipelineGraphValidator.Reach([definition.Id], previous);
            if (sources.Any(source => before.Contains(source.Id)
                && PipelineGraphValidator.Reach([source.Id], next).Any(id => makers.Contains(id) && before.Contains(id))
                && ReadsAgain(source.Folder, output, folders)))
            {
                issues.Add(new GraphIssue(GraphIssueKind.ResultsReadAgain, GraphIssueSeverity.Refusal, Message, definition.Id, definition.TypeKey, null, null));
            }
        }

        return issues;
    }

    /// <summary>
    /// Whether a run that reads all of <paramref name="input"/> finds what <paramref name="output"/> saved. The runner
    /// leaves out an output folder below the input folder, so that one never counts.
    /// </summary>
    private static bool ReadsAgain(string input, IOutputNode output, FolderMap folders)
    {
        try
        {
            return output.SavesIn is { } outputFolder && output.FolderFor(input) is { } resultFolder
                && !IsBelow(outputFolder, input, folders)
                && folders.IsWithin(resultFolder, input);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // A path that leads nowhere is refused, with its reason, where it is used.
            return false;
        }
    }

    /// <summary>Whether <paramref name="folder"/> lies below <paramref name="outer"/> and is not that folder itself.</summary>
    internal static bool IsBelow(string folder, string outer, FolderMap folders) =>
        folders.IsWithin(folder, outer) && !folders.IsWithin(outer, folder);

    private static IEnumerable<(NodeDefinition Definition, T Node)> Ready<T>(PipelineGraph graph, NodeRegistry registry, NodeCategory category)
        where T : class =>
        graph.Nodes
            .Where(node => registry.IsRegistered(node.TypeKey) && registry.GetCategoryForTypeKey(node.TypeKey) == category)
            .Select(node => (Definition: node, Node: Create(node, registry) as T))
            .Where(node => node.Node is not null)
            .Select(node => (node.Definition, node.Node!));

    private static object? Create(NodeDefinition node, NodeRegistry registry)
    {
        try
        {
            return registry.CreateInstance(node);
        }
        catch (Exception ex) when (ex is NodeConfigurationException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }
}
