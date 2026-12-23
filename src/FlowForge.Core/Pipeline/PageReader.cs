using System.Buffers;
using System.Text.Json;
using System.Text.Json.Nodes;
using FlowForge.Core.Execution;
using FlowForge.Core.Nodes.Base;

namespace FlowForge.Core.Pipeline;

/// <summary>
/// Reads the page of a pipeline file apart from the rest of the file. A page only decides how the pipeline is shown,
/// so one that cannot be used is left out, and the file opens without it.
/// </summary>
internal static class PageReader
{
    // Path.GetInvalidFileNameChars differs by platform; a file made on one must mean the same on the other.
    private static readonly SearchValues<char> NotInAFolderName = SearchValues.Create("/\\:*?\"<>|");

    /// <summary>The page <paramref name="json"/> holds, or null when there is none that fits <paramref name="graph"/>.</summary>
    internal static PipelinePage? Read(JsonNode? json, PipelineGraph graph, NodeRegistry registry, JsonSerializerOptions options)
    {
        PipelinePage? page;
        try
        {
            page = json.Deserialize<PipelinePage>(options);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // Another shape, or a text with half a character in it.
            return null;
        }

        return page is not null && IsUsable(page, graph, registry) ? page : null;
    }

    // The reader fills a missing part with null, whatever the type says.
    private static bool IsUsable(PipelinePage page, PipelineGraph graph, NodeRegistry registry)
    {
        if (string.IsNullOrWhiteSpace(page.Title) || page.Description is null || page.Questions is not { Count: > 0 })
        {
            return false;
        }

        var typeKeys = graph.Nodes.ToDictionary(n => n.Id, n => n.TypeKey);
        return page.Questions.All(q => q is { Targets.Count: > 0 }
            && !string.IsNullOrWhiteSpace(q.Label)
            && FieldTypes(q, typeKeys, registry) is [{ }]);
    }

    // The kinds of setting a question asks for, each once: null among them stands for a target that cannot be used.
    private static List<ConfigFieldType?> FieldTypes(PageQuestion question, Dictionary<Guid, string> typeKeys, NodeRegistry registry) =>
        question.Targets.Select(target => FieldType(target, typeKeys, registry)).Distinct().ToList();

    private static ConfigFieldType? FieldType(PageTarget? target, Dictionary<Guid, string> typeKeys, NodeRegistry registry)
    {
        if (target is null || !typeKeys.TryGetValue(target.Node, out string? typeKey) || !registry.IsRegistered(typeKey))
        {
            return null;
        }

        ConfigFieldType? type = registry.GetConfigSchema(typeKey)
            .FirstOrDefault(field => string.Equals(field.Key, target.Key, StringComparison.Ordinal))?.Type;
        bool fits = target.Subfolder is null || (type == ConfigFieldType.FolderPath && IsPlainFolderName(target.Subfolder));
        return fits ? type : null;
    }

    // Windows drops dots and spaces at the end of a name, so ".. " would climb out of the folder there.
    private static bool IsPlainFolderName(string name) =>
        !string.IsNullOrWhiteSpace(name)
        && name[^1] is not ('.' or ' ')
        && !name.AsSpan().ContainsAny(NotInAFolderName)
        && !name.Any(char.IsControl);
}
