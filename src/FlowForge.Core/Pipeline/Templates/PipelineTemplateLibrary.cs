using System.Text.Json;

namespace FlowForge.Core.Pipeline.Templates;

public static class PipelineTemplateLibrary
{
    /// <summary>Every template; those with a card come first, in the order of the cards.</summary>
    public static IReadOnlyList<PipelineTemplate> Templates { get; } = new[]
    {
        PhotoVersions(),
        ImageWebExport(),
        PhotoImportByDate(),
        BatchSequentialRename(),
        BulkImageCompress()
    };

    public static PipelineGraph CreateFromTemplate(string templateId)
    {
        PipelineTemplate template = Templates.FirstOrDefault(t => string.Equals(t.Id, templateId, StringComparison.Ordinal))
            ?? throw new ArgumentException($"Unknown template: '{templateId}'", nameof(templateId));

        // Deep clone by serializing and deserializing
        string json = JsonSerializer.Serialize(template.Graph);
        PipelineGraph clone = JsonSerializer.Deserialize<PipelineGraph>(json)
            ?? throw new InvalidOperationException("Template graph deserialization produced null.");

        // Assign new IDs and remap connections to preserve original topology
        var idMap = new Dictionary<Guid, Guid>();
        var newNodes = new List<NodeDefinition>();
        foreach (NodeDefinition n in clone.Nodes)
        {
            var newId = Guid.NewGuid();
            idMap[n.Id] = newId;
            newNodes.Add(new NodeDefinition
            {
                Id = newId,
                TypeKey = n.TypeKey,
                Position = n.Position,
                Config = new Dictionary<string, JsonElement>(n.Config, StringComparer.Ordinal)
            });
        }

        var newConnections = new List<Connection>();
        foreach (Connection conn in clone.Connections)
        {
            if (idMap.TryGetValue(conn.FromNode, out Guid newFrom) &&
                idMap.TryGetValue(conn.ToNode, out Guid newTo))
            {
                newConnections.Add(new Connection
                {
                    FromNode = newFrom,
                    FromPin = conn.FromPin,
                    ToNode = newTo,
                    ToPin = conn.ToPin
                });
            }
        }

        clone = new PipelineGraph
        {
            Name = clone.Name,
            Nodes = newNodes,
            Connections = newConnections,
            Page = template.Graph.Page is { } page ? PointedAt(page, idMap) : null
        };

        return clone;
    }

    // The same page, asking for settings of the copied nodes.
    private static PipelinePage PointedAt(PipelinePage page, Dictionary<Guid, Guid> idMap) => page with
    {
        Questions = page.Questions
            .Select(q => q with { Targets = q.Targets.Select(t => t with { Node = idMap[t.Node] }).ToList() })
            .ToList(),
    };

    private static PipelineTemplate PhotoVersions()
    {
        // The image nodes write each of these back in its own format. HEIC is let in although they cannot open it:
        // left out, such a photo would be missing without a word.
        const string filter = "*.jpg;*.jpeg;*.png;*.webp;*.heic;*.heif";

        // The source stands a little higher than the middle row, or the pipe to the first output would run behind a station.
        NodeDefinition source = Node("FolderInput", new { path = "", filter }, 100, 190);
        NodeDefinition full = Node("FolderOutput", new { path = "", mode = "copy" }, 1000, 100);
        NodeDefinition webSize = Node("ImageResize", new { width = 2048, height = 2048, mode = "max" }, 400, 280);
        NodeDefinition webQuality = Node("ImageCompress", new { quality = 80 }, 700, 280);
        NodeDefinition web = Node("FolderOutput", new { path = "", mode = "copy" }, 1000, 280);
        NodeDefinition thumbSize = Node("ImageResize", new { width = 400, height = 400, mode = "max" }, 400, 460);
        NodeDefinition thumbs = Node("FolderOutput", new { path = "", mode = "copy" }, 1000, 460);

        var graph = new PipelineGraph
        {
            Name = "Several versions",
            Nodes = [source, full, webSize, webQuality, web, thumbSize, thumbs],
            Page = new PipelinePage(
                "Several versions",
                "Copies every photo in one folder into three folders: full size, web size and thumbnails.",
                [
                    From(source),
                    new PageQuestion("To", null, [new(full.Id, "path", "full"), new(web.Id, "path", "web"), new(thumbs.Id, "path", "thumbs")]),
                    new PageQuestion("Web size", "px, longest side", [new(webSize.Id, "width"), new(webSize.Id, "height")]),
                    new PageQuestion("Thumbnail size", "px, longest side", [new(thumbSize.Id, "width"), new(thumbSize.Id, "height")]),
                ]),
        };
        Connect(graph, source, full);
        Connect(graph, source, webSize, webQuality, web);
        Connect(graph, source, thumbSize, thumbs);

        return new PipelineTemplate(
            "photo-versions",
            "Several versions (full size, web size, thumbnails)",
            "Several versions",
            "One folder of photos into three: full size, web size, thumbnails.",
            graph);
    }

    private static PipelineTemplate PhotoImportByDate()
    {
        PipelineGraph graph = BuildLinearGraph(
            "Photo Import — Rename by EXIF Date",
            Node("FolderInput", new { path = "", recursive = true, filter = "*.jpg;*.jpeg;*.png;*.heic" }),
            Node("RenamePattern", new { pattern = "{taken:yyyy/MM}/{taken:yyyy-MM-dd_HH-mm-ss}_{name}{ext}", dateTakenFallback = "modified" }),
            Node("FolderOutput", new { path = "", mode = "copy" })
        );
        graph.Page = new PipelinePage(
            "Photo Import",
            "Copies every photo into folders by month and puts the date it was taken in front of its name.",
            [
                From(graph.Nodes[0]),
                To(graph.Nodes[2]),
                new PageQuestion("Folders and names", "{taken:yyyy-MM-dd} is the date taken, {name} the old name, {ext} its ending. A / starts a folder.", [new(graph.Nodes[1].Id, "pattern")]),
                new PageQuestion("Photos without a date taken", "modified: use the day the file was last changed. fail: leave the photo where it is and say so.", [new(graph.Nodes[1].Id, "dateTakenFallback")]),
            ]);

        return new PipelineTemplate(
            "photo-import-by-date",
            "Photo Import — Rename by EXIF Date",
            "Photo Import",
            "Files photos into a folder for each month, with the date taken in front of each name.",
            graph);
    }

    private static PipelineTemplate BatchSequentialRename()
    {
        PipelineGraph graph = BuildLinearGraph(
            "Batch Sequential Rename",
            Node("FolderInput", new { path = "", filter = "*" }),
            Node("RenamePattern", new { pattern = "{counter:000}{ext}", startIndex = 1 }),
            Node("FolderOutput", new { path = "", mode = "copy" })
        );
        graph.Page = new PipelinePage(
            "Batch Rename",
            "Copies every file under a new, numbered name.",
            [
                From(graph.Nodes[0]),
                To(graph.Nodes[2]),
                new PageQuestion("New name", "{counter:000} is the number, {name} the old name, {ext} its ending", [new(graph.Nodes[1].Id, "pattern")]),
                new PageQuestion("First number", null, [new(graph.Nodes[1].Id, "startIndex")]),
            ]);

        return new PipelineTemplate(
            "batch-sequential-rename",
            "Batch Sequential Rename",
            "Batch Rename",
            "Renames every file to 001, 002, … keeping its extension.",
            graph);
    }

    private static PipelineTemplate ImageWebExport()
    {
        // About the step and not about the result, so it stays true when the step is taken out.
        const string description = "Copies every JPEG and PNG photo as a WebP file in a size fit for a web page. The step Remove Metadata takes out "
            + "author and copyright too. To keep them, and the location with them, delete that step and connect the two beside it.";

        NodeDefinition output = Node("FolderOutput", new { path = "", mode = "copy" });
        PipelineGraph graph = BuildLinearGraph(
            "Image Web Export (Resize + Convert to WebP)",
            Node("FolderInput", new { path = "", filter = "*.jpg;*.jpeg;*.png" }),
            Node("ImageResize", new { width = 1920, mode = "max" }),
            Node("ImageConvert", new { format = "webp" }),
            Node("MetadataRemove", new { }),
            output
        );
        graph.Page = new PipelinePage(
            "Web Export",
            description,
            [
                From(graph.Nodes[0]),
                To(output),
                new PageQuestion("Width", "px, at most", [new(graph.Nodes[1].Id, "width")]),
            ]);

        return new PipelineTemplate(
            "image-web-export",
            "Image Web Export (Resize + Convert to WebP)",
            "Web Export",
            "Photos as WebP, at most 1920 px wide, without the location and camera data stored in the photo.",
            graph);
    }

    private static PipelineTemplate BulkImageCompress()
    {
        PipelineGraph graph = BuildLinearGraph(
            "Bulk Image Compress",
            Node("FolderInput", new { path = "", filter = "*.jpg;*.jpeg" }),
            Node("ImageCompress", new { quality = 80 }),
            Node("FolderOutput", new { path = "", mode = "copy" })
        );

        return new PipelineTemplate(
            "bulk-image-compress",
            "Bulk Image Compress",
            "Compress",
            "Recompresses JPEGs at quality 80.",
            graph,
            OnStartScreen: false);
    }

    private static PageQuestion From(NodeDefinition source) => new("From", null, [new(source.Id, "path")]);

    private static PageQuestion To(NodeDefinition output) => new("To", null, [new(output.Id, "path")]);

    private static NodeDefinition Node(string typeKey, object config, double x = 0, double y = 0)
    {
        string json = JsonSerializer.Serialize(config);
        using var doc = JsonDocument.Parse(json);
        var configDict = doc.RootElement
            .EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.Clone(), StringComparer.Ordinal);

        return new NodeDefinition
        {
            TypeKey = typeKey,
            Position = new CanvasPosition(x, y),
            Config = configDict
        };
    }

    private static PipelineGraph BuildLinearGraph(string name, params NodeDefinition[] nodes)
    {
        var graph = new PipelineGraph { Name = name };
        foreach (NodeDefinition node in nodes)
        {
            graph.Nodes.Add(node);
        }

        Connect(graph, nodes);
        return graph;
    }

    // Connects each node to the next one.
    private static void Connect(PipelineGraph graph, params NodeDefinition[] chain)
    {
        for (int i = 0; i < chain.Length - 1; i++)
        {
            graph.Connections.Add(new Connection
            {
                FromNode = chain[i].Id,
                ToNode = chain[i + 1].Id
            });
        }
    }
}
