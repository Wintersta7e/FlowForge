using FlowForge.Core.Nodes.Base;
using FlowForge.Core.Pipeline;

namespace FlowForge.Core.Execution;

/// <summary>
/// Asks every step of a pipeline whether it can run with the settings it has, and whether they go together. Kept apart
/// from <see cref="PipelineGraphValidator"/>, which looks at the pipeline's shape and never at settings.
/// </summary>
public static class NodeConfigCheck
{
    /// <summary>
    /// One refusal for each node whose own <c>Configure</c> refuses its settings, in the order of the graph and in the
    /// node's own words, then those of <see cref="FolderPatternCheck"/>. A node of an unknown type is left to
    /// <see cref="PipelineGraphValidator"/>.
    /// </summary>
    public static IReadOnlyList<GraphIssue> Check(PipelineGraph graph, NodeRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(registry);

        var issues = new List<GraphIssue>();
        foreach (NodeDefinition node in graph.Nodes.Where(n => registry.IsRegistered(n.TypeKey)))
        {
            if (WhyRefused(node, registry) is { } message)
            {
                issues.Add(new GraphIssue(GraphIssueKind.NodeNotConfigured, GraphIssueSeverity.Refusal, message, node.Id, node.TypeKey, null, null));
            }
        }

        issues.AddRange(FolderPatternCheck.Check(graph, registry));
        return issues;
    }

    private static string? WhyRefused(NodeDefinition node, NodeRegistry registry)
    {
        try
        {
            registry.CreateInstance(node);
            return null;
        }
        catch (NodeConfigurationException ex)
        {
            return ex.Message;
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException)
        {
            // What a JSON value throws when it is read as something it is not, such as "yes" as a yes-or-no value.
            return $"{registry.GetDisplayName(node.TypeKey)}: a setting holds the wrong kind of value. {ex.Message}";
        }
    }
}
