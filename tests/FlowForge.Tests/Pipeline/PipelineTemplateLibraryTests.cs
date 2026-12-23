using FluentAssertions;
using FlowForge.Core.Pipeline;
using FlowForge.Core.Pipeline.Templates;

namespace FlowForge.Tests.Pipeline;

public class PipelineTemplateLibraryTests
{
    [Fact]
    public void Templates_returns_exactly_5_templates()
    {
        PipelineTemplateLibrary.Templates.Should().HaveCount(5);
    }

    [Theory]
    [InlineData("photo-versions")]
    [InlineData("photo-import-by-date")]
    [InlineData("batch-sequential-rename")]
    [InlineData("image-web-export")]
    [InlineData("bulk-image-compress")]
    public void Templates_contains_expected_id(string expectedId)
    {
        PipelineTemplateLibrary.Templates
            .Should().Contain(t => string.Equals(t.Id, expectedId, StringComparison.Ordinal));
    }

    [Fact]
    public void CreateFromTemplate_produces_graph_with_unique_non_empty_node_ids()
    {
        PipelineGraph graph = PipelineTemplateLibrary.CreateFromTemplate("photo-import-by-date");

        graph.Nodes.Should().NotBeEmpty();
        graph.Nodes.Select(n => n.Id).Should().OnlyContain(id => id != Guid.Empty);
        graph.Nodes.Select(n => n.Id).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void CreateFromTemplate_called_twice_produces_different_node_ids()
    {
        PipelineGraph first = PipelineTemplateLibrary.CreateFromTemplate("batch-sequential-rename");
        PipelineGraph second = PipelineTemplateLibrary.CreateFromTemplate("batch-sequential-rename");

        var firstIds = first.Nodes.Select(n => n.Id).ToList();
        var secondIds = second.Nodes.Select(n => n.Id).ToList();

        firstIds.Should().NotIntersectWith(secondIds);
    }

    [Fact]
    public void CreateFromTemplate_unknown_id_throws_ArgumentException()
    {
        Action act = () => PipelineTemplateLibrary.CreateFromTemplate("nonexistent-template");

        act.Should().Throw<ArgumentException>()
            .WithMessage("*nonexistent-template*");
    }

    [Theory]
    [InlineData("photo-versions", 7)]
    [InlineData("photo-import-by-date", 4)]
    [InlineData("batch-sequential-rename", 3)]
    [InlineData("image-web-export", 4)]
    [InlineData("bulk-image-compress", 3)]
    public void Template_has_expected_node_count(string templateId, int expectedCount)
    {
        PipelineGraph graph = PipelineTemplateLibrary.CreateFromTemplate(templateId);

        graph.Nodes.Should().HaveCount(expectedCount);
    }

    [Theory]
    [InlineData("photo-import-by-date", 3)]
    [InlineData("batch-sequential-rename", 2)]
    [InlineData("image-web-export", 3)]
    [InlineData("bulk-image-compress", 2)]
    public void Connections_are_linear(string templateId, int expectedConnections)
    {
        PipelineGraph graph = PipelineTemplateLibrary.CreateFromTemplate(templateId);

        graph.Connections.Should().HaveCount(expectedConnections);

        for (int i = 0; i < graph.Connections.Count; i++)
        {
            graph.Connections[i].FromNode.Should().Be(graph.Nodes[i].Id);
            graph.Connections[i].ToNode.Should().Be(graph.Nodes[i + 1].Id);
        }
    }

    [Fact]
    public void Several_versions_branches_from_one_source_into_three_outputs()
    {
        PipelineGraph graph = PipelineTemplateLibrary.CreateFromTemplate("photo-versions");
        var place = graph.Nodes.Select((node, index) => (node.Id, index)).ToDictionary(n => n.Id, n => n.index);

        graph.Nodes.Select(n => n.TypeKey)
            .Should().Equal("FolderInput", "FolderOutput", "ImageResize", "ImageCompress", "FolderOutput", "ImageResize", "FolderOutput");
        graph.Connections.Select(c => (place[c.FromNode], place[c.ToNode]))
            .Should().Equal((0, 1), (0, 2), (2, 3), (3, 4), (0, 5), (5, 6));
        graph.Nodes.Select(n => n.Position).Should().OnlyHaveUniqueItems("a row cannot show a branch");
    }

    // The input filter already picks the files. A filter step behind it once dropped every PNG, and would drop .jpeg.
    [Fact]
    public void No_template_filters_twice_and_every_jpg_pattern_has_its_jpeg()
    {
        foreach (PipelineTemplate template in PipelineTemplateLibrary.Templates)
        {
            template.Graph.Nodes.Should().NotContain(n => n.TypeKey == "Filter", template.Id);
            string[] patterns = template.Graph.Nodes[0].Config["filter"].GetString()!.Split(';');
            patterns.Contains("*.jpg", StringComparer.Ordinal).Should().Be(patterns.Contains("*.jpeg", StringComparer.Ordinal), template.Id);
        }
    }

    [Theory]
    [InlineData("photo-import-by-date", new[] { "FolderInput", "MetadataExtract", "RenamePattern", "FolderOutput" })]
    [InlineData("batch-sequential-rename", new[] { "FolderInput", "RenamePattern", "FolderOutput" })]
    [InlineData("image-web-export", new[] { "FolderInput", "ImageResize", "ImageConvert", "FolderOutput" })]
    [InlineData("bulk-image-compress", new[] { "FolderInput", "ImageCompress", "FolderOutput" })]
    public void Template_nodes_have_expected_type_keys(string templateId, string[] expectedTypeKeys)
    {
        PipelineGraph graph = PipelineTemplateLibrary.CreateFromTemplate(templateId);

        var actualKeys = graph.Nodes.Select(n => n.TypeKey).ToList();
        actualKeys.Should().Equal(expectedTypeKeys);
    }
}
