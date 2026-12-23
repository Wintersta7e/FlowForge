namespace FlowForge.Tests.Helpers;

/// <summary>One pipeline file, and every broken page it may carry without being refused.</summary>
internal static class PageShapes
{
    internal const string Input = "0e000000-0000-0000-0000-000000000001";
    internal const string Resize = "0e000000-0000-0000-0000-000000000002";
    internal const string Output = "0e000000-0000-0000-0000-000000000003";

    internal const string Good = """
        { "title": "T", "description": "D", "questions": [
          { "label": "From", "targets": [ { "node": "0e000000-0000-0000-0000-000000000001", "key": "path" } ] },
          { "label": "To", "help": "where", "targets": [ { "node": "0e000000-0000-0000-0000-000000000003", "key": "path", "subfolder": "web" } ] },
          { "label": "Size", "targets": [ { "node": "0e000000-0000-0000-0000-000000000002", "key": "width" }, { "node": "0e000000-0000-0000-0000-000000000002", "key": "height" } ] } ] }
        """;

    /// <summary>What is wrong, and the text after <c>"page":</c>.</summary>
    internal static IReadOnlyList<(string Name, string Page)> Broken { get; } =
    [
        ("null", "null"),
        ("a number", "5"),
        ("a text", "\"From\""),
        ("a list", "[]"),
        ("true", "true"),
        ("an empty object", "{}"),
        ("no title", """{ "description": "D", "questions": [] }"""),
        ("title is a number", $$"""{ "title": 5, "description": "D", "questions": [ {{Question(Target(Input, "path"))}} ] }"""),
        ("title is half a character", $$"""{ "title": "\ud800", "description": "D", "questions": [ {{Question(Target(Input, "path"))}} ] }"""),
        ("title is empty", $$"""{ "title": " ", "description": "D", "questions": [ {{Question(Target(Input, "path"))}} ] }"""),
        ("no description", $$"""{ "title": "T", "questions": [ {{Question(Target(Input, "path"))}} ] }"""),
        ("description is null", $$"""{ "title": "T", "description": null, "questions": [ {{Question(Target(Input, "path"))}} ] }"""),
        ("no questions member", """{ "title": "T", "description": "D" }"""),
        ("questions is null", """{ "title": "T", "description": "D", "questions": null }"""),
        ("questions is a number", """{ "title": "T", "description": "D", "questions": 5 }"""),
        ("questions is a text", """{ "title": "T", "description": "D", "questions": "From" }"""),
        ("questions is an object", """{ "title": "T", "description": "D", "questions": {} }"""),
        ("no questions in the list", WithQuestions(string.Empty)),
        ("null among the questions", WithQuestions(Question(Target(Input, "path")) + ", null")),
        ("a number among the questions", WithQuestions("7")),
        ("question without a label", WithQuestions($$"""{ "targets": [ {{Target(Input, "path")}} ] }""")),
        ("help is a number", WithQuestions($$"""{ "label": "From", "help": 5, "targets": [ {{Target(Input, "path")}} ] }""")),
        ("question without targets", WithQuestions("""{ "label": "From" }""")),
        ("question with an empty list of targets", WithQuestions(Question(string.Empty))),
        ("targets is a text", WithQuestions("""{ "label": "From", "targets": "path" }""")),
        ("null among the targets", WithQuestions(Question("null"))),
        ("target without a node", WithQuestions(Question("""{ "key": "path" }"""))),
        ("target with a node that is no id", WithQuestions(Question("""{ "node": "input", "key": "path" }"""))),
        ("target with a node the graph has not", WithQuestions(Question(Target("0e000000-0000-0000-0000-0000000000ff", "path")))),
        ("target without a key", WithQuestions(Question($$"""{ "node": "{{Input}}" }"""))),
        ("target with a key the node has not", WithQuestions(Question(Target(Input, "width")))),
        ("target with a key in other letters", WithQuestions(Question(Target(Input, "Path")))),
        ("targets of two kinds", WithQuestions(Question(Target(Input, "path") + ", " + Target(Resize, "width")))),
        ("subfolder below a number", WithQuestions(Question(Target(Resize, "width", "web")))),
        ("subfolder is a number", WithQuestions(Question($$"""{ "node": "{{Output}}", "key": "path", "subfolder": 5 }"""))),
        .. BadSubfolders.Select(name => ($"subfolder '{name}'", WithQuestions(Question(Target(Output, "path", name))))),
        ("the same key twice", """{ "title": "T", "title": "U", "description": "D", "questions": [] }"""),
        ("the page twice", $"{Good}, \"page\": {Good}"),
        ("lists nested without end", new string('[', 200) + new string(']', 200)),
    ];

    private static string[] BadSubfolders => ["", " ", ".", "..", ".. ", "...", "a/b", "a\\b", "../out", "/out", "\\out", "C:", "C:out", "C:\\out", "\\\\host\\share", "web*", "web\nsize"];

    /// <summary>The file with <paramref name="page"/> in it; without a page when null.</summary>
    internal static string File(string? page, string more = "") => $$"""
        { "version": "2.0", "name": "N", {{(page is null ? string.Empty : $"\"page\": {page},")}} "nodes": [
          { "id": "{{Input}}", "typeKey": "FolderInput", "position": { "x": 0, "y": 0 }, "config": { "path": "in" } },
          { "id": "{{Resize}}", "typeKey": "ImageResize", "position": { "x": 300, "y": 0 }, "config": { "width": 40, "height": 40 } },
          { "id": "{{Output}}", "typeKey": "FolderOutput", "position": { "x": 600, "y": 0 }, "config": { "path": "out" } }{{more}} ],
          "connections": [ { "fromNode": "{{Input}}", "toNode": "{{Resize}}" }, { "fromNode": "{{Resize}}", "toNode": "{{Output}}" } ] }
        """;

    private static string WithQuestions(string questions) => $$"""{ "title": "T", "description": "D", "questions": [ {{questions}} ] }""";

    private static string Question(string targets) => $$"""{ "label": "From", "targets": [ {{targets}} ] }""";

    private static string Target(string node, string key, string? subfolder = null) =>
        $$"""{ "node": "{{node}}", "key": "{{key}}"{{(subfolder is null ? string.Empty : $", \"subfolder\": {System.Text.Json.JsonSerializer.Serialize(subfolder)}")}} }""";
}
