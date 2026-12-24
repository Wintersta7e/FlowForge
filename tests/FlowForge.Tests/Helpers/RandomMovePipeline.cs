using System.Text.Json;
using FlowForge.Core.Execution;
using FlowForge.Core.Pipeline;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlowForge.Tests.Helpers;

/// <summary>
/// A small pipeline and the files it meets, drawn from a seed. Names and contents come from short lists, so clashes,
/// files already there and pictures that do not open are common; so are names that differ only in case, a file where a
/// subfolder has to be, and an earlier run that left some originals behind. One in three saves everything into the folder
/// it reads, over what is there, so files take each other's names, trade them, or want that of one that stays.
/// </summary>
internal static class RandomMovePipeline
{
    private static readonly string[] Names = ["a.txt", "b.txt", "1.txt", "2.txt", "a.png", "b.png", "1.png", "a.txt.bak", "A.txt", "a_1.txt", "sub"];

    private static readonly string[] Texts = ["one", "two", "three", "forty", "seventeen", "one hundred"];

    public static async Task<PipelineGraph> CreateAsync(string root, int seed, string stagingRoot)
    {
#pragma warning disable CA5394 // A fixed seed is the point: a failure must come back.
        var random = new Random(seed);
        if (random.Next(3) == 0)
        {
            return await CreateInPlaceAsync(root, stagingRoot, random);
        }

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
            path = random.Next(4) switch { 0 => folders[0], 1 => Path.Combine(folders[0], "sub"), _ => folders[2 + random.Next(2)] },
            mode = index == 0 || random.Next(2) == 0 ? "move" : "copy",
            overwrite = random.Next(2) == 0,
            enableBackup = random.Next(3) == 0,
            preserveStructure = random.Next(2) == 0,
            sourceBasePath = random.Next(2) == 0 ? folders[0] : string.Empty,
        }))];
        foreach (NodeDefinition output in outputs)
        {
            Wire(graph, feeds, output, 1, random);
        }

        foreach (NodeDefinition feed in feeds.Where(feed => graph.Connections.All(c => c.FromNode != feed.Id)))
        {
            Wire(graph, [feed], outputs[random.Next(outputs.Length)], 1, random);
        }

        // A run that would read its own results again is refused; its outputs get a folder of their own below the input.
        string results = Path.Combine(folders[0], "results");
        foreach (GraphIssue issue in FolderPatternCheck.Check(graph, NodeRegistry.CreateDefault(NullLoggerFactory.Instance)))
        {
            Directory.CreateDirectory(results);
            graph.Nodes.Single(node => node.Id == issue.NodeId).Config["path"] = JsonSerializer.SerializeToElement(results);
        }

        if (random.Next(3) == 0)
        {
            await RunBeforeAsync(graph, folders[..2], stagingRoot, random);
        }

        return graph;
    }

    /// <summary>One folder is read and written, and its files have few names, so most results find one of them there.</summary>
    private static async Task<PipelineGraph> CreateInPlaceAsync(string root, string stagingRoot, Random random)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, "in")).FullName;

        // Files numbered the other way round trade names; a filter before a rename leaves files whose names are wanted.
        int shape = random.Next(3);
        bool reversed = shape == 0;
        string[] names = reversed ? ["1.txt", "2.txt", "3.txt", "4.txt"] : ["a.txt", "b.txt", "1.txt", "2.txt", "3.txt", "a.png", "b.png"];
        foreach (string name in names.Where(_ => random.Next(4) > 0))
        {
            await FillAsync(folder, name, random);
        }

        var graph = new PipelineGraph();
        var feeds = new List<NodeDefinition> { Add(graph, "FolderInput", new { path = folder }) };
        int[] steps = shape switch
        {
            0 => [4, 3, .. Enumerable.Range(0, random.Next(2)).Select(_ => random.Next(13))],
            1 => [6, 0, 1, 2],
            _ => [.. Enumerable.Range(0, 1 + random.Next(4)).Select(_ => random.Next(13))],
        };
        foreach (int step in steps)
        {
            (string typeKey, object config) = step switch
            {
                0 => ("RenameRegex", new { pattern = "^a", replacement = "b" }),
                1 => ("RenameRegex", new { pattern = "^b", replacement = "1" }),
                2 => ("RenameRegex", new { pattern = "^1", replacement = "a" }),
                9 => ("RenamePattern", new { pattern = "{taken:yyyy}{ext}" }),
                3 => ("RenamePattern", new { pattern = "{counter}{ext}" }),
                4 => ("Sort", new { field = "filename", direction = "desc" }),
                5 => ("Sort", new { field = "size", direction = "asc" }),
                6 => ("Filter", Condition("size", "greaterthan", "3")),
                7 => ("Filter", Condition("extension", "equals", ".txt")),
                10 => ("MetadataRemove", new { }),
                11 => ("Filter", Either("any")),
                12 => ("Filter", Either("none")),
                _ => ("ImageResize", (object)new { width = 8 }),
            };
            NodeDefinition node = Add(graph, typeKey, config);
            Wire(graph, [feeds[^1]], node, 1, random);
            feeds.Add(node);
        }

        for (int output = 1 + random.Next(2); output > 0; output--)
        {
            NodeDefinition node = Add(graph, "FolderOutput", new
            {
                path = folder,
                mode = random.Next(3) == 0 ? "copy" : "move",
                overwrite = true,
                enableBackup = random.Next(3) == 0,
            });
            Wire(graph, output == 1 ? [feeds[^1]] : feeds, node, 1, random);
        }

        if (random.Next(4) == 0)
        {
            await RunBeforeAsync(graph, [folder], stagingRoot, random);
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

            await FillAsync(folder, Path.GetFileName(path), random);
        }
    }

    private static async Task FillAsync(string folder, string name, Random random)
    {
        string path = Path.Combine(folder, name);
        if (path.EndsWith(".png", StringComparison.Ordinal) && random.Next(3) > 0)
        {
            switch (random.Next(4))
            {
                case 0:
                    DatedPhoto.Png(path, DatedPhoto.Exif(random.Next(2) == 0 ? "2024:05:06 07:08:09" : "2023:01:02 03:04:05"), 40);
                    break;
                case 1:
                    DatedPhoto.Png(path, DatedPhoto.Exif("some day in the summer"), 40);
                    break;
                default:
                    TestFileFactory.CreateTestPng(path, 40, 40);
                    break;
            }
        }
        else
        {
            await File.WriteAllTextAsync(path, Texts[random.Next(Texts.Length)]);
        }
    }

    private static (string TypeKey, object Config) RandomTransform(Random random) => random.Next(19) switch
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
        10 => ("RenamePattern", new { pattern = "{date:yyyy/MM}/{name}{ext}" }),
        11 => ("RenamePattern", new { pattern = "{meta:File:SizeBytes}/x{ext}" }),
        12 => ("RenameRegex", new { pattern = "([^/\\\\]*)$", replacement = "sub/$1", scope = "fullpath" }),
        13 => ("RenamePattern", new { pattern = "{taken:yyyy/MM}/{name}{ext}" }),
        14 => ("RenamePattern", new { pattern = "{taken:yyyy}{ext}", dateTakenFallback = random.Next(2) == 0 ? "modified" : "fail" }),
        15 => ("MetadataRemove", new { }),
        16 => ("Filter", Either("any")),
        17 => ("Filter", Either("none")),
        _ => ("MetadataExtract", new { keys = new[] { "EXIF:DateTaken", "File:SizeBytes" } }),
    };

    private static object Condition(string field, string @operator, string value) => new { conditions = new[] { new { field, @operator, value } } };

    // Two conditions a file can meet one of, both of or neither.
    private static object Either(string match) => new
    {
        match,
        conditions = new[] { new { field = "extension", @operator = "equals", value = ".png" }, new { field = "size", @operator = "greaterthan", value = "4" } },
    };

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
