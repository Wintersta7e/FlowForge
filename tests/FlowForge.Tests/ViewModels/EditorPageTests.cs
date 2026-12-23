using FlowForge.Core.Execution;
using FlowForge.Core.Pipeline;
using FlowForge.Core.Pipeline.Templates;
using FlowForge.UI.ViewModels;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace FlowForge.Tests.ViewModels;

/// <summary>The editor carries a pipeline's page from the file to the next save, and keeps it in step with its stations.</summary>
public class EditorPageTests
{
    private static readonly string[] AllQuestions = ["From", "To", "Web size", "Thumbnail size"];

    private readonly NodeRegistry _registry = NodeRegistry.CreateDefault(NullLoggerFactory.Instance);
    private readonly ITestOutputHelper _output;

    public EditorPageTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void The_page_goes_from_the_loaded_graph_into_the_built_one()
    {
        EditorViewModel editor = Open(out PipelineGraph graph);

        editor.Page.Should().BeSameAs(graph.Page);
        editor.BuildGraph().Page.Should().BeSameAs(graph.Page);

        editor.ClearAll();
        editor.Page.Should().BeNull("a new pipeline has no page");
        editor.BuildGraph().Page.Should().BeNull();
    }

    [Fact]
    public void Deleting_a_station_takes_its_targets_and_undo_brings_them_back()
    {
        EditorViewModel editor = Open(out PipelineGraph graph);
        int changes = 0;
        editor.PropertyChanged += (_, e) => changes += string.Equals(e.PropertyName, nameof(EditorViewModel.Page), StringComparison.Ordinal) ? 1 : 0;
        Guid web = graph.Page!.Questions[1].Targets[1].Node;
        Guid thumbSize = graph.Page.Questions[3].Targets[0].Node;

        Delete(editor, web, thumbSize);

        Labels(editor.Page).Should().Equal("From", "To", "Web size");
        editor.Page!.Questions[1].Targets.Select(t => t.Subfolder).Should().Equal("full", "thumbs");
        editor.BuildGraph().Page.Should().BeSameAs(editor.Page);
        changes.Should().BePositive("the page on screen has to follow");

        editor.Undo();
        Labels(editor.Page).Should().Equal(AllQuestions);
        editor.Page!.Questions[1].Targets.Select(t => t.Subfolder).Should().Equal("full", "web", "thumbs");

        editor.Redo();
        Labels(editor.Page).Should().Equal("From", "To", "Web size");
        _output.WriteLine($"[page] change notices={changes}");
    }

    [Fact]
    public void A_page_that_lost_every_question_counts_as_none()
    {
        EditorViewModel editor = Open(out _);

        Delete(editor, editor.Nodes.Select(n => n.Id).ToArray());

        editor.Page.Should().BeNull();
        editor.BuildGraph().Page.Should().BeNull();
        editor.Undo();
        Labels(editor.Page).Should().Equal(AllQuestions);
    }

    private static IEnumerable<string> Labels(PipelinePage? page) => page!.Questions.Select(q => q.Label);

    private static void Delete(EditorViewModel editor, params Guid[] ids)
    {
        foreach (PipelineNodeViewModel node in editor.Nodes)
        {
            node.IsSelected = ids.Contains(node.Id);
        }

        editor.RemoveSelectedNodes();
    }

    private EditorViewModel Open(out PipelineGraph graph)
    {
        graph = PipelineTemplateLibrary.CreateFromTemplate("photo-versions");
        var editor = new EditorViewModel(NullLogger<EditorViewModel>.Instance, _registry);
        editor.LoadGraph(graph, _registry);
        return editor;
    }
}
