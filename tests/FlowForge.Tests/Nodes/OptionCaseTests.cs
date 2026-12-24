using System.Text.Json;
using FluentAssertions;
using FlowForge.Core.Execution;
using FlowForge.Core.Nodes.Base;
using FlowForge.Core.Pipeline;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Nodes;

/// <summary>A list setting's schema says whether letter case matters, and the step agrees.</summary>
public sealed class OptionCaseTests
{
    private readonly ITestOutputHelper _output;

    public OptionCaseTests(ITestOutputHelper output) => _output = output;

    public static TheoryData<string, string> ListSettings()
    {
        var rows = new TheoryData<string, string>();
        var registry = NodeRegistry.CreateDefault(NullLoggerFactory.Instance);
        foreach (string typeKey in registry.GetRegisteredTypeKeys().Order(StringComparer.Ordinal))
        {
            foreach (ConfigField field in registry.GetConfigSchema(typeKey).Where(field => field.Type == ConfigFieldType.Select))
            {
                rows.Add(typeKey, field.Key);
            }
        }

        return rows;
    }

    [Theory]
    [MemberData(nameof(ListSettings))]
    public void Step_takes_an_option_in_capitals_exactly_when_its_schema_says_so(string typeKey, string key)
    {
        var registry = NodeRegistry.CreateDefault(NullLoggerFactory.Instance);
        ConfigField field = registry.GetConfigSchema(typeKey).Single(field => string.Equals(field.Key, key, StringComparison.Ordinal));
        foreach (string option in field.Options!)
        {
            Refusals(option).Should().BeEmpty("'{0}' is on the list", option);
            IReadOnlyList<GraphIssue> refusals = Refusals(option.ToUpperInvariant());
            _output.WriteLine($"{typeKey}.{key} {option.ToUpperInvariant()}: {(refusals.Count == 0 ? "taken" : refusals[0].Message)}");
            (refusals.Count > 0).Should().Be(field.OptionsMatchCase);
        }

        IReadOnlyList<GraphIssue> Refusals(string option)
        {
            var graph = new PipelineGraph();
            Dictionary<string, JsonElement> config = OtherSettings(typeKey);
            config[key] = JsonSerializer.SerializeToElement(option);
            graph.Nodes.Add(new NodeDefinition { TypeKey = typeKey, Config = config });
            return NodeConfigCheck.Check(graph, registry);
        }
    }

    // What the step needs before it looks at its list setting.
    private static Dictionary<string, JsonElement> OtherSettings(string typeKey) => JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(typeKey switch
    {
        "Filter" => """{ "conditions": [{ "field": "extension", "operator": "equals", "value": ".jpg" }] }""",
        "FolderOutput" => """{ "path": "out" }""",
        "ImageCompress" => """{ "quality": 80 }""",
        "ImageResize" => """{ "width": 40 }""",
        "RenamePattern" => """{ "pattern": "{taken}" }""",
        "RenameRegex" => """{ "pattern": "a", "replacement": "b" }""",
        _ => "{}",
    })!;
}
