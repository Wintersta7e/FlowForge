using System.Text.Json;
using System.Text.Json.Nodes;

namespace FlowForge.Core.Pipeline;

/// <summary>
/// Refuses a file that is valid JSON and no pipeline, before it is read as one. Every refusal is a
/// <see cref="PipelineLoadException"/> that names the place and what is wrong there. A part that is missing and has a
/// default is accepted; whether the settings and connections make sense is for the run to judge.
/// </summary>
internal static class PipelineFileCheck
{
    private const string NodesKey = "nodes";
    private const string IdKey = "id";
    private const string TypeKey = "typeKey";

    /// <summary>The file as an object, or a refusal when it holds something else.</summary>
    internal static JsonObject RequireObject(JsonNode? root) =>
        root as JsonObject
            ?? throw new PipelineLoadException($"This file is not a pipeline: it must hold one JSON object with \"nodes\" and \"connections\", and it holds {Describe(root)}.");

    internal static void Check(JsonObject file)
    {
        CheckNodes(ListOf(file, NodesKey));
        CheckConnections(ListOf(file, "connections"));
    }

    private static void CheckNodes(JsonArray nodes)
    {
        var numberOf = new Dictionary<Guid, int>();
        for (int i = 0; i < nodes.Count; i++)
        {
            int number = i + 1;
            string place = $"Node {number}";
            JsonObject node = EntryOf(nodes[i], place);
            string type = TextOf(node, TypeKey, place);
            place = $"{place} ({type})";
            Guid id = IdOf(node, IdKey, place);
            foreach (string key in new[] { "config", "position" })
            {
                if (node.TryGetPropertyValue(key, out JsonNode? part) && part is not JsonObject)
                {
                    throw new PipelineLoadException($"{place}: \"{key}\" must be an object in braces, and it is {Describe(part)}.");
                }
            }

            if (!numberOf.TryAdd(id, number))
            {
                int first = numberOf[id];
                string firstType = nodes[first - 1]![TypeKey]!.GetValue<string>();
                string types = string.Equals(firstType, type, StringComparison.Ordinal) ? $"both {type}" : $"{firstType} and {type}";
                throw new PipelineLoadException(
                    $"Nodes {first} and {number} ({types}) have the same id {id}. Give one of them an id of its own, and point its connections to that id.");
            }
        }
    }

    private static void CheckConnections(JsonArray connections)
    {
        for (int i = 0; i < connections.Count; i++)
        {
            string place = $"Connection {i + 1}";
            JsonObject connection = EntryOf(connections[i], place);
            IdOf(connection, "fromNode", place);
            IdOf(connection, "toNode", place);
        }
    }

    private static JsonArray ListOf(JsonObject file, string key)
    {
        if (!file.TryGetPropertyValue(key, out JsonNode? value))
        {
            return [];
        }

        return value as JsonArray
            ?? throw new PipelineLoadException($"\"{key}\" must be a list in square brackets, and it is {Describe(value)}.");
    }

    private static JsonObject EntryOf(JsonNode? entry, string place) =>
        entry as JsonObject ?? throw new PipelineLoadException($"{place} must be an object in braces, and it is {Describe(entry)}.");

    private static Guid IdOf(JsonObject owner, string key, string place)
    {
        string text = TextOf(owner, key, place);

        // The one form the reader accepts.
        return Guid.TryParseExact(text, "D", out Guid id)
            ? id
            : throw new PipelineLoadException($"{place}: \"{key}\" is \"{text}\", which is not an id: ids have 32 hexadecimal digits grouped 8-4-4-4-12.");
    }

    private static string TextOf(JsonObject owner, string key, string place)
    {
        if (!owner.TryGetPropertyValue(key, out JsonNode? value))
        {
            throw new PipelineLoadException($"{place} has no \"{key}\".");
        }

        return value is JsonValue text && text.TryGetValue(out string? found)
            ? found
            : throw new PipelineLoadException($"{place}: \"{key}\" must be a text in quotes, and it is {Describe(value)}.");
    }

    private static string Describe(JsonNode? value) => value?.GetValueKind() switch
    {
        null or JsonValueKind.Null => "null",
        JsonValueKind.Array => "a list",
        JsonValueKind.Object => "an object",
        JsonValueKind.String => "a text",
        JsonValueKind.Number => "a number",
        _ => "true or false",
    };
}
