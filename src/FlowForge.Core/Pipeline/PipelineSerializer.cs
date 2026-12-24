using System.Text.Json;
using System.Text.Json.Nodes;

namespace FlowForge.Core.Pipeline;

public static class PipelineSerializer
{
    private const string VersionKey = "version";
    private const string PageKey = "page";

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>A key given twice is refused: only one of the two would count, and nothing says which was meant.</summary>
    private static readonly JsonDocumentOptions ReadOptions = new() { AllowDuplicateProperties = false };

    // For finding a page that breaks the rules above without losing the file to it.
    private static readonly JsonDocumentOptions LenientOptions = new() { MaxDepth = 1000 };

    public static async Task SaveAsync(PipelineGraph graph, string filePath, CancellationToken ct = default)
    {
        if (!filePath.EndsWith(".ffpipe", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Pipeline file must have .ffpipe extension.", nameof(filePath));
        }

        graph.UpdatedAt = DateTime.UtcNow;

        // Every save writes the current version, whatever version the graph was loaded from.
        JsonObject file = JsonSerializer.SerializeToNode(graph, Options)!.AsObject();
        file[VersionKey] = KnownVersions.Current;

        // Atomic write: stream to temp file, then rename
        string tmpPath = $"{filePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            FileStream stream = new(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None);
            await using (stream.ConfigureAwait(false))
            {
                await JsonSerializer.SerializeAsync(stream, file, Options, ct).ConfigureAwait(false);
            }

            File.Move(tmpPath, filePath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(tmpPath))
                {
                    File.Delete(tmpPath);
                }
            }
            catch { /* best-effort */ }
        }
    }

    /// <summary>
    /// Reads a pipeline file. Throws <see cref="PipelineLoadException"/>, with a sentence for the user, when the
    /// content is not JSON, not a pipeline, or of an unknown version.
    /// </summary>
    public static async Task<PipelineGraph> LoadAsync(string filePath, CancellationToken ct = default)
    {
        if (!filePath.EndsWith(".ffpipe", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Pipeline file must have .ffpipe extension.", nameof(filePath));
        }

        string json = await File.ReadAllTextAsync(filePath, ct).ConfigureAwait(false);

        try
        {
            JsonObject file = PipelineFileCheck.RequireObject(Parse(json));

            // The version first: a newer file may have another shape, and "update" is then the better answer.
            CheckVersion(file);
            file.TryGetPropertyValue(PageKey, out JsonNode? page);
            file.Remove(PageKey);
            PipelineFileCheck.Check(file);
            PipelineGraph graph = file.Deserialize<PipelineGraph>(Options)
                ?? throw new PipelineLoadException("Deserialized pipeline was null.");
            graph.Page = PageReader.Read(page, graph, CompatTable.BuiltInNodes, Options);
            graph.LoadNotices = CompatTable.NoticesFor(graph, graph.Version);
            return graph;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // A text with half a character in it parses, and fails as an invalid operation once it is read.
            throw new PipelineLoadException($"Invalid pipeline JSON in '{filePath}': {ex.Message}", ex);
        }
    }

    private static JsonNode? Parse(string json)
    {
        try
        {
            return JsonNode.Parse(json, documentOptions: ReadOptions);
        }
        catch (JsonException) when (WithoutPage(json) is { } rest)
        {
            // Either the page alone broke a rule, and the rest is the whole pipeline, or this names what else is wrong.
            return JsonNode.Parse(rest, documentOptions: ReadOptions);
        }
    }

    // The file with its page taken out; null when it has none, or is no JSON even without the reading rules.
    private static byte[]? WithoutPage(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json, LenientOptions);
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty(PageKey, out _))
            {
                return null;
            }

            using var rest = new MemoryStream();
            using (var writer = new Utf8JsonWriter(rest))
            {
                writer.WriteStartObject();
                foreach (JsonProperty part in document.RootElement.EnumerateObject().Where(p => !p.NameEquals(PageKey)))
                {
                    // The text as it stands: reading it would stop at half a character, and the page would get the blame.
                    writer.WritePropertyName(part.Name);
                    writer.WriteRawValue(part.Value.GetRawText(), skipInputValidation: true);
                }

                writer.WriteEndObject();
            }

            return rest.ToArray();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    // A file without a version predates versioning, so it reads as the first version. The key is
    // matched case-sensitively, as the serializer options match every other property.
    private static void CheckVersion(JsonObject file)
    {
        if (!file.TryGetPropertyValue(VersionKey, out JsonNode? version))
        {
            file[VersionKey] = KnownVersions.All[0];
            return;
        }

        string? text = version is JsonValue value && value.TryGetValue(out string? s) ? s : null;
        if (text is null || !KnownVersions.All.Contains(text, StringComparer.Ordinal))
        {
            string found = text ?? version?.ToJsonString() ?? "null";
            throw new PipelineLoadException(
                $"This pipeline was saved by a newer or unknown version of FlowForge (file version {found}). Update FlowForge to open it.");
        }
    }
}
