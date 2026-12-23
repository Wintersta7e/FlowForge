using FlowForge.Core.Execution;
using FlowForge.Core.Pipeline;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlowForge.Tests.Helpers;

/// <summary>
/// A small pipeline and the files it meets, drawn from a seed. Names and contents come from short lists, so clashes,
/// files already there and pictures that do not open are common; so are names that differ only in case, a file where a
/// subfolder has to be, and an earlier run that left some originals behind.
/// </summary>
internal static class RandomMovePipeline
{
    private static readonly string[] Names = ["a.txt", "b.txt", "1.txt", "2.txt", "a.png", "b.png", "1.png", "a.txt.bak", "A.txt", "a_1.txt", "sub"];

    private static readonly string[] Texts = ["one", "two", "three"];

    public static async Task<PipelineGraph> CreateAsync(string root, int seed, string stagingRoot)
    {
#pragma warning disable CA5394 // A fixed seed is the point: a failure must come back.
        var random = new Random(seed);
        string[] folders = [.. new[] { "in", "more", "out", "other" }.Select(name => Directory.CreateDirectory(Path.Combine(root, name)).FullName)];
        foreach ((string folder, int index) in folders.Select((folder, index) => (folder, index)))
        {
            await FillAsync(folder, index < 2 ? 5 : 2, random);
        }

        if (random.Next(3) == 0 && !File.Exists(Path.Combine(folders[0], "sub")))
        {
            await FillAsync(Directory.CreateDirectory(Path.Combine(folders[0], "sub")).FullName, 2, random);
        }

        var graph = new PipelineGraph();
        var open = new List<NodeDefinition> { Add(graph, "FolderInput", new { path = folders[0], recursive = true }) };
        if (random.Next(2) == 0)
        {
            open.Add(Add(graph, "FolderInput", new { path = folders[1] }));
        }

        if (random.Next(6) == 0)
        {
            string alias = Path.Combine(root, "alias");
            await LinkFactory.CreateDirectoryLinkAsync(alias, folders[0]);
            open.Add(Add(graph, "FolderInput", new { path = alias }));
        }

        // Each step takes one or two of the nodes so far; a node nothing follows is wired to an output below.
        var feeds = new List<NodeDefinition>(open);
        for (int step = random.Next(5); step > 0; step--)
        {
            (string typeKey, object config) = RandomTransform(random);
            NodeDefinition node = Add(graph, typeKey, config);
            Wire(graph, feeds, node, 1 + random.Next(2), random);
            feeds.Add(node);
        }

        NodeDefinition[] outputs = [.. Enumerable.Range(0, 1 + random.Next(3)).Select(index => Add(graph, "FolderOutput", new
        {
            path = random.Next(4) == 0 ? folders[0] : folders[2 + random.Next(2)],
            mode = index == 0 || random.Next(2) == 0 ? "move" : "copy",
            overwrite = random.Next(2) == 0,
            enableBackup = random.Next(3) == 0,
            preserveStructure = random.Next(2) == 0,
            sourceBasePath = folders[0],
        }))];
        foreach (NodeDefinition output in outputs)
        {
            Wire(graph, feeds, output, 1, random);
        }

        foreach (NodeDefinition feed in feeds.Where(feed => graph.Connections.All(c => c.FromNode != feed.Id)))
        {
            Wire(graph, [feed], outputs[random.Next(outputs.Length)], 1, random);
        }

        if (random.Next(3) == 0)
        {
            await RunBeforeAsync(graph, folders[..2], stagingRoot, random);
        }

        return graph;
    }

    /// <summary>Runs the pipeline for real and puts some of the inputs it took away or changed back.</summary>
    private static async Task RunBeforeAsync(PipelineGraph graph, string[] inputs, string stagingRoot, Random random)
    {
        var before = inputs.SelectMany(folder => Directory.GetFiles(folder, "*", SearchOption.AllDirectories)).Order(StringComparer.Ordinal).ToDictionary(path => path, File.ReadAllBytes, StringComparer.Ordinal);
        await new PipelineRunner(NodeRegistry.CreateDefault(NullLoggerFactory.Instance), NullLogger<PipelineRunner>.Instance, stagingRoot: stagingRoot).RunAsync(graph);
        foreach ((string path, byte[] content) in before)
        {
            if (random.Next(2) == 0)
            {
                await File.WriteAllBytesAsync(path, content);
            }
        }
    }

    private static async Task FillAsync(string folder, int count, Random random)
    {
        for (int i = 0; i < count; i++)
        {
            string path = Path.Combine(folder, Names[random.Next(Names.Length)]);
            if (Directory.Exists(path))
            {
                continue;
            }

            if (path.EndsWith(".png", StringComparison.Ordinal) && random.Next(3) > 0)
            {
                TestFileFactory.CreateTestPng(path, 40, 40);
            }
            else
            {
                await File.WriteAllTextAsync(path, Texts[random.Next(Texts.Length)]);
            }
        }
    }

    private static (string TypeKey, object Config) RandomTransform(Random random) => random.Next(11) switch
    {
        0 => ("RenamePattern", new { pattern = "x{ext}" }),
        1 => ("RenamePattern", new { pattern = "{counter}{ext}" }),
        2 => ("RenamePattern", new { pattern = "{meta:EXIF:CameraModel}{name}{ext}" }),
        3 => ("RenameRegex", new { pattern = "^a", replacement = "b" }),
        4 => ("Filter", Condition("size", "greaterthan", "3")),
        5 => ("Filter", Condition("size", "lessthan", "110")),
        6 => ("Filter", Condition("extension", "equals", ".png")),
        7 => ("Sort", new { field = "filename", direction = "desc" }),
        8 => ("Sort", new { field = "size", direction = "asc" }),
        9 => ("ImageResize", new { width = 8 }),
        _ => ("MetadataExtract", new { keys = new[] { "EXIF:DateTaken", "File:SizeBytes" } }),
    };

    private static object Condition(string field, string @operator, string value) => new { conditions = new[] { new { field, @operator, value } } };

    private static NodeDefinition Add(PipelineGraph graph, string typeKey, object config)
    {
        NodeDefinition node = PipelineBuilder.Node(typeKey, config);
        graph.Nodes.Add(node);
        return node;
    }

    private static void Wire(PipelineGraph graph, List<NodeDefinition> from, NodeDefinition to, int count, Random random)
    {
        foreach (NodeDefinition feed in Enumerable.Range(0, count).Select(_ => from[random.Next(from.Count)]).Distinct())
        {
            graph.Connections.Add(new Connection { FromNode = feed.Id, ToNode = to.Id });
        }
    }
#pragma warning restore CA5394
}
