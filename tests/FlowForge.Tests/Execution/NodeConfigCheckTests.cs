using System.Text.RegularExpressions;
using FlowForge.Core.Execution;
using FlowForge.Core.Nodes.Base;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Execution;

public partial class NodeConfigCheckTests
{
    private readonly NodeRegistry _registry = NodeRegistry.CreateDefault(NullLoggerFactory.Instance);
    private readonly ITestOutputHelper _output;

    public NodeConfigCheckTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void Check_and_node_agree_on_empty_settings_for_every_type()
    {
        int refused = 0;
        int accepted = 0;
        foreach (string typeKey in _registry.GetRegisteredTypeKeys())
        {
            var node = new NodeDefinition { TypeKey = typeKey };
            string? own = OwnRefusal(node);

            IReadOnlyList<GraphIssue> issues = NodeConfigCheck.Check(new PipelineGraph { Nodes = { node } }, _registry);

            _output.WriteLine($"[config] {typeKey}: {own ?? "ready as it is"}");
            issues.Select(i => i.Message).Should().Equal(own is null ? [] : [own]);
            if (own is null)
            {
                accepted++;
                continue;
            }

            refused++;
            issues[0].Should().BeEquivalentTo(new { Kind = GraphIssueKind.NodeNotConfigured, Severity = GraphIssueSeverity.Refusal, NodeId = node.Id, TypeKey = typeKey });
            own.Should().StartWith(_registry.GetDisplayName(typeKey) + ": ", "the app shows that name");
            Identifier().IsMatch(own).Should().BeFalse("an id means nothing to a reader: {0}", own);
        }

        _output.WriteLine($"[config] refused={refused} accepted={accepted}");
        refused.Should().BePositive();
        accepted.Should().BePositive();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Run_names_every_step_that_is_not_ready_before_it_touches_a_file(bool dryRun)
    {
        using var dir = new TempDirectory();
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = string.Empty })
            .AddTransform("ImageResize", new { })
            .AddTransform("Sort", new { })
            .AddOutput("FolderOutput", new { path = string.Empty })
            .Build();
        var events = new List<PipelineProgressEvent>();
        var runner = new PipelineRunner(_registry, NullLogger<PipelineRunner>.Instance, stagingRoot: dir.StagingRoot);

        NodeConfigurationException refusal = (await runner.Invoking(r => r.RunAsync(graph, dryRun, new Recorder(events)))
            .Should().ThrowAsync<NodeConfigurationException>()).Which;

        _output.WriteLine(refusal.Message);
        string[] lines = refusal.Message.Split(Environment.NewLine);
        lines.Should().HaveCount(3).And.Equal(NodeConfigCheck.Check(graph, _registry).Select(i => i.Message));
        lines[0].Should().StartWith("Folder Input: ");
        lines[1].Should().StartWith("Image Resize: ");
        lines[2].Should().StartWith("Folder Output: ");
        events.Should().BeEmpty("nothing is scanned");
        Directory.Exists(dir.StagingRoot).Should().BeFalse();
    }

    [Fact]
    public void Setting_of_the_wrong_kind_names_its_step()
    {
        NodeDefinition node = PipelineBuilder.Node("FolderInput", new { path = "photos", recursive = "yes" });

        GraphIssue issue = NodeConfigCheck.Check(new PipelineGraph { Nodes = { node } }, _registry).Should().ContainSingle().Which;

        _output.WriteLine(issue.Message);
        issue.Message.Should().StartWith("Folder Input: ");
        issue.Kind.Should().Be(GraphIssueKind.NodeNotConfigured);
    }

    [Fact]
    public void Unknown_step_is_left_to_the_graph_check()
    {
        var graph = new PipelineGraph { Nodes = { new NodeDefinition { TypeKey = "Teleport" } } };

        NodeConfigCheck.Check(graph, _registry).Should().BeEmpty();
        PipelineGraphValidator.Validate(graph, _registry).IsValid.Should().BeFalse();
    }

    private string? OwnRefusal(NodeDefinition node)
    {
        try
        {
            _ = _registry.GetCategoryForTypeKey(node.TypeKey) switch
            {
                NodeCategory.Source => (object)_registry.GetSource(node),
                NodeCategory.Transform => _registry.GetTransform(node),
                _ => _registry.GetOutput(node),
            };
            return null;
        }
        catch (NodeConfigurationException ex)
        {
            return ex.Message;
        }
    }

    [GeneratedRegex("[0-9a-f]{8}-[0-9a-f]{4}", RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Identifier();

    private sealed class Recorder(List<PipelineProgressEvent> events) : IProgress<PipelineProgressEvent>
    {
        public void Report(PipelineProgressEvent value) => events.Add(value);
    }
}
