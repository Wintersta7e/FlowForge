using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Pipeline;

/// <summary>Files that are valid JSON, or nearly, and no pipeline: each is refused with a sentence the reader can act on.</summary>
public class BrokenPipelineFileTests
{
    private const string A = "0e000000-0000-0000-0000-000000000001";
    private const string B = "0e000000-0000-0000-0000-000000000002";

    private readonly ITestOutputHelper _output;

    public BrokenPipelineFileTests(ITestOutputHelper output) => _output = output;

    /// <summary>What is wrong, the file, and what the sentence must name.</summary>
    internal static IReadOnlyList<(string Name, string Json, string[] Named)> Shapes { get; } =
    [
        ("only a list", "[]", ["pipeline", "a list"]),
        ("only a number", "5", ["pipeline", "a number"]),
        ("only a text", "\"nodes\"", ["pipeline", "a text"]),
        ("nodes is null", """{ "nodes": null }""", ["\"nodes\"", "null"]),
        ("nodes is an object", """{ "nodes": {} }""", ["\"nodes\"", "an object"]),
        ("connections is null", """{ "nodes": [], "connections": null }""", ["\"connections\"", "null"]),
        ("null among the nodes", Nodes(Node(A), "null"), ["Node 2", "null"]),
        ("a number among the nodes", Nodes("7"), ["Node 1", "a number"]),
        ("node without an id", Nodes(Node(A), """{ "typeKey": "ImageResize" }"""), ["Node 2", "ImageResize", "\"id\""]),
        ("node with a null id", Nodes("""{ "id": null, "typeKey": "ImageResize" }"""), ["Node 1", "ImageResize", "\"id\"", "null"]),
        ("node with an id that is no id", Nodes("""{ "id": "resize-1", "typeKey": "ImageResize" }"""), ["Node 1", "ImageResize", "\"id\"", "resize-1"]),
        ("node without a type", Nodes($$"""{ "id": "{{A}}" }"""), ["Node 1", "\"typeKey\""]),
        ("node with a null type", Nodes($$"""{ "id": "{{A}}", "typeKey": null }"""), ["Node 1", "\"typeKey\"", "null"]),
        ("config is a number", Nodes($$"""{ "id": "{{A}}", "typeKey": "Filter", "config": 5 }"""), ["Node 1", "Filter", "\"config\"", "a number"]),
        ("config is null", Nodes($$"""{ "id": "{{A}}", "typeKey": "Filter", "config": null }"""), ["Node 1", "Filter", "\"config\"", "null"]),
        ("position is null", Nodes($$"""{ "id": "{{A}}", "typeKey": "Filter", "position": null }"""), ["Node 1", "Filter", "\"position\"", "null"]),
        ("two nodes of one type share an id", Nodes(Node(A), Node(B), Node(B)), ["Nodes 2 and 3", "Filter", B]),
        ("one id in two spellings", Nodes(Node("0e000000-0000-0000-0000-00000000000a"), Node("0E000000-0000-0000-0000-00000000000A")), ["Nodes 1 and 2", "Filter"]),
        ("null among the connections", Connections("null"), ["Connection 1", "null"]),
        ("connection without a start", Connections($$"""{ "toNode": "{{B}}" }"""), ["Connection 1", "\"fromNode\""]),
        ("connection to an id that is no id", Connections($$"""{ "fromNode": "{{A}}", "toNode": "out" }"""), ["Connection 1", "\"toNode\"", "out"]),
        ("the same key twice", """{ "nodes": [], "nodes": [] }""", ["nodes"]),
        ("name is a number", """{ "name": 5, "nodes": [] }""", ["name"]),
        ("half a character", """{ "nodes": [ { "id": "\ud800", "typeKey": "Filter" } ] }""", []),
        ("nothing at all", string.Empty, []),
    ];

    [Fact]
    public async Task Every_broken_shape_is_refused_with_a_sentence_that_names_the_place()
    {
        using var dir = new TempDirectory();
        var failures = new List<string>();
        foreach ((string name, string json, string[] named) in Shapes)
        {
            foreach (string version in new[] { "1.0", "2.0" })
            {
                // An older file is also read for its notices, so each shape is tried under both versions.
                string file = json.StartsWith("{ ", StringComparison.Ordinal) ? $$"""{ "version": "{{version}}", {{json[2..]}}""" : json;
                string path = Path.Combine(dir.Path, "broken.ffpipe");
                await File.WriteAllTextAsync(path, file);
                Exception? thrown = await Record.ExceptionAsync(() => PipelineSerializer.LoadAsync(path));

                _output.WriteLine($"[broken] {name} ({version}): {thrown?.GetType().Name ?? "loaded"}: {thrown?.Message}");
                if (thrown is not PipelineLoadException || !named.All(part => thrown.Message.Contains(part, StringComparison.Ordinal)))
                {
                    failures.Add($"{name} ({version}): {thrown?.GetType().Name ?? "loaded"}: {thrown?.Message}");
                }
            }
        }

        _output.WriteLine($"[broken] shapes tried={Shapes.Count} not refused properly={failures.Count}");
        failures.Should().BeEmpty();
    }

    /// <summary>What the check must leave alone: settings and connections that only the run can judge, and missing optional parts.</summary>
    [Fact]
    public async Task Unusual_files_that_loaded_before_still_load()
    {
        using var dir = new TempDirectory();
        string[] files =
        [
            "{}",
            """{ "version": "2.0", "nodes": [], "extra": { "nodes": null } }""",
            Nodes($$"""{ "id": "{{A}}", "typeKey": "NoSuchNode", "config": {} }"""),
            Nodes($$"""{ "id": "{{A}}", "typeKey": "ImageConvert", "config": { "format": 5 } }"""),
            Nodes($$"""{ "id": "{{A}}", "typeKey": "ImageResize", "config": { "mode": null, "width": "x", "dpi": [] } }"""),
            Nodes($$"""{ "id": "{{A}}", "typeKey": "FolderOutput", "config": { "mode": 5 } }"""),
            Connections($$"""{ "fromNode": "{{A}}", "toNode": "{{B}}" }"""),
        ];
        foreach (string json in files)
        {
            string path = Path.Combine(dir.Path, "unusual.ffpipe");
            await File.WriteAllTextAsync(path, json);

            Func<Task> act = () => PipelineSerializer.LoadAsync(path);

            await act.Should().NotThrowAsync("{0}", json);
        }

        _output.WriteLine($"[broken] unusual files loaded={files.Length}");
    }

    internal static string Nodes(params string[] nodes) => $$"""{ "nodes": [ {{string.Join(", ", nodes)}} ] }""";

    private static string Node(string id) => $$"""{ "id": "{{id}}", "typeKey": "Filter" }""";

    private static string Connections(string connection) =>
        $$"""{ "nodes": [ {{Node(A)}} ], "connections": [ {{connection}} ] }""";
}
