using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using FlowForge.Core.Pipeline;
using FlowForge.Core.Pipeline.Templates;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Pipeline;

/// <summary>The page a pipeline file may carry: kept when it is whole, dropped when it is not, and never a reason to refuse the file.</summary>
public class PipelinePageTests
{
    private readonly ITestOutputHelper _output;

    public PipelinePageTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public async Task A_page_survives_loading_and_saving()
    {
        using var dir = new TempDirectory();
        PipelineGraph graph = await LoadAsync(dir, PageShapes.File(PageShapes.Good));
        string path = Path.Combine(dir.Path, "again.ffpipe");
        await PipelineSerializer.SaveAsync(graph, path);
        PipelineGraph again = await PipelineSerializer.LoadAsync(path);

        again.Page.Should().NotBeNull();
        again.Page.Should().BeEquivalentTo(
            new PipelinePage("T", "D",
            [
                new PageQuestion("From", null, [new PageTarget(Guid.Parse(PageShapes.Input), "path")]),
                new PageQuestion("To", "where", [new PageTarget(Guid.Parse(PageShapes.Output), "path", "web")]),
                new PageQuestion("Size", null, [new PageTarget(Guid.Parse(PageShapes.Resize), "width"), new PageTarget(Guid.Parse(PageShapes.Resize), "height")]),
            ]),
            options => options.WithStrictOrdering());
    }

    [Fact]
    public async Task A_file_without_a_page_is_saved_without_the_key()
    {
        using var dir = new TempDirectory();
        PipelineGraph graph = await LoadAsync(dir, PageShapes.File(page: null));
        string path = Path.Combine(dir.Path, "again.ffpipe");
        await PipelineSerializer.SaveAsync(graph, path);

        JsonObject saved = JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
        saved.Select(member => member.Key).Should().Equal("id", "name", "version", "createdAt", "updatedAt", "nodes", "connections");
    }

    [Fact]
    public async Task A_broken_page_is_dropped_and_the_file_still_opens()
    {
        using var dir = new TempDirectory();
        var failures = new List<string>();
        foreach ((string name, string page) in PageShapes.Broken)
        {
            try
            {
                PipelineGraph graph = await LoadAsync(dir, PageShapes.File(page));
                if (graph.Page is not null || graph.Nodes.Count != 3 || graph.Connections.Count != 2)
                {
                    failures.Add($"{name}: page={graph.Page} nodes={graph.Nodes.Count} connections={graph.Connections.Count}");
                }
            }
            catch (Exception ex)
            {
                failures.Add($"{name}: {ex.GetType().Name}: {ex.Message}");
            }
        }

        _output.WriteLine($"[page] broken shapes loaded={PageShapes.Broken.Count} wrong={failures.Count}");
        failures.Should().BeEmpty();
    }

    // Under a broken page, every other broken part is still refused, in the words it gets without one.
    [Fact]
    public async Task A_broken_page_hides_no_other_error()
    {
        using var dir = new TempDirectory();
        int tried = 0;
        foreach ((string name, string json, string[] named) in BrokenPipelineFileTests.Shapes.Where(s => s.Json.StartsWith("{ ", StringComparison.Ordinal)))
        {
            Func<Task> withoutPage = () => LoadAsync(dir, $$"""{ "version": "2.0", {{json[2..]}}""");
            string expected = (await withoutPage.Should().ThrowAsync<PipelineLoadException>("{0} alone", name)).Which.Message;
            foreach (string page in new[] { "5", """{ "title": "T", "title": "U" }""", PageShapes.Good })
            {
                tried++;
                Func<Task> act = () => LoadAsync(dir, $$"""{ "version": "2.0", "page": {{page}}, {{json[2..]}}""");

                string message = (await act.Should().ThrowAsync<PipelineLoadException>("{0} beside page {1}", name, page)).Which.Message;
                message.Should().Be(expected, "{0} beside page {1} is the same mistake", name, page);
                named.Where(part => !message.Contains(part, StringComparison.Ordinal)).Should().BeEmpty("{0} beside page {1} says: {2}", name, page, message);
            }
        }

        _output.WriteLine($"[page] other errors under a page={tried}");
        tried.Should().BePositive();
    }

    [Fact]
    public async Task A_page_that_points_at_an_unknown_node_type_is_dropped()
    {
        using var dir = new TempDirectory();
        string page = PageShapes.Good.Replace(PageShapes.Input, "0e000000-0000-0000-0000-000000000009", StringComparison.Ordinal);
        PipelineGraph graph = await LoadAsync(
            dir,
            PageShapes.File(page, more: """, { "id": "0e000000-0000-0000-0000-000000000009", "typeKey": "NoSuchNode", "config": { "path": "in" } }"""));

        graph.Page.Should().BeNull();
        graph.Nodes.Should().HaveCount(4);
    }

    // One list cannot offer what two stations take when they take different things.
    [Theory]
    [InlineData("ImageConvert", "ImageCompress", false)]
    [InlineData("ImageCompress", "ImageConvert", false)]
    [InlineData("ImageCompress", "ImageCompress", true)]
    public async Task A_question_for_two_lists_needs_the_same_choices(string first, string second, bool kept)
    {
        using var dir = new TempDirectory();
        (string firstId, string secondId) = ("0e000000-0000-0000-0000-000000000004", "0e000000-0000-0000-0000-000000000005");
        string page = $$"""
            { "title": "T", "description": "D", "questions": [
              { "label": "Format", "targets": [ { "node": "{{firstId}}", "key": "format" }, { "node": "{{secondId}}", "key": "format" } ] } ] }
            """;
        PipelineGraph graph = await LoadAsync(dir, PageShapes.File(page, more: $"{Node(firstId, first)}{Node(secondId, second)}"));

        graph.Nodes.Should().HaveCount(5);
        (graph.Page is not null).Should().Be(kept);

        static string Node(string id, string typeKey) =>
            $$""", { "id": "{{id}}", "typeKey": "{{typeKey}}", "config": { "format": "png", "quality": 80 } }""";
    }

    [Fact]
    public async Task The_command_line_reads_every_broken_page_shape_as_if_it_were_not_there()
    {
        using var dir = new TempDirectory();
        Directory.CreateDirectory(Path.Combine(dir.Path, "in"));
        TestFileFactory.CreateTestImage(Path.Combine(dir.Path, "in", "a.jpg"));
        var failures = new ConcurrentBag<string>();
        await Parallel.ForEachAsync(PageShapes.Broken.Index(), new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (shape, ct) =>
        {
            string path = Path.Combine(dir.Path, $"page-{shape.Index}.ffpipe");
            await File.WriteAllTextAsync(path, PageShapes.File(shape.Item.Page), ct);
            CliRun run = await CliProcess.RunAsync(["run", path, "--dry-run"], dir.Path, ct);
            if (run.ExitCode != 0)
            {
                failures.Add($"{shape.Item.Name}: exit {run.ExitCode}: {run.StdErr}");
            }
        });

        _output.WriteLine($"[page] broken shapes run by the command line={PageShapes.Broken.Count} wrong={failures.Count}");
        failures.Should().BeEmpty();
    }

    [Fact]
    public async Task A_template_copy_points_every_question_at_its_own_nodes()
    {
        using var dir = new TempDirectory();
        int targets = 0;
        foreach (PipelineTemplate template in PipelineTemplateLibrary.Templates.Where(t => t.Graph.Page is not null))
        {
            PipelineGraph copy = PipelineTemplateLibrary.CreateFromTemplate(template.Id);
            IEnumerable<(string Question, int Node, string Key, string? Subfolder)> asked = Targets(copy);
            asked.Should().Equal(Targets(template.Graph), "{0} asks for the same settings", template.Id);
            asked.Should().OnlyContain(t => t.Node >= 0);
            copy.Nodes.Select(n => n.Id).Should().NotIntersectWith(template.Graph.Nodes.Select(n => n.Id));
            targets += asked.Count();

            // The page passes the check a file's page has to pass.
            string path = Path.Combine(dir.Path, template.Id + ".ffpipe");
            await PipelineSerializer.SaveAsync(copy, path);
            (await PipelineSerializer.LoadAsync(path)).Page.Should().BeEquivalentTo(copy.Page, "{0} reopens with its page", template.Id);
        }

        _output.WriteLine($"[page] targets remapped={targets}");
        targets.Should().BePositive();
    }

    [Fact]
    public void Every_card_has_a_page_that_asks_from_and_to_first()
    {
        var cards = PipelineTemplateLibrary.Templates.Where(t => t.OnStartScreen).ToList();

        cards.Select(t => t.Id).Should().Equal("photo-versions", "image-web-export", "photo-import-by-date", "batch-sequential-rename");
        foreach (PipelineTemplate card in cards)
        {
            IReadOnlyList<PageQuestion> questions = card.Graph.Page!.Questions;
            questions.Take(2).Select(q => q.Label).Should().Equal(["From", "To"], card.Id);
            questions.Count.Should().BeLessThanOrEqualTo(5, "{0} asks at most three more", card.Id);
        }

        PipelineTemplateLibrary.Templates.Where(t => !t.OnStartScreen).Select(t => t.Id).Should().Equal("bulk-image-compress");
    }

    private static List<(string Question, int Node, string Key, string? Subfolder)> Targets(PipelineGraph graph)
    {
        var ids = graph.Nodes.Select(n => n.Id).ToList();
        return graph.Page!.Questions.SelectMany(q => q.Targets.Select(t => (q.Label, ids.IndexOf(t.Node), t.Key, t.Subfolder))).ToList();
    }

    private static async Task<PipelineGraph> LoadAsync(TempDirectory dir, string json)
    {
        string path = Path.Combine(dir.Path, "page.ffpipe");
        await File.WriteAllTextAsync(path, json);
        return await PipelineSerializer.LoadAsync(path);
    }
}
