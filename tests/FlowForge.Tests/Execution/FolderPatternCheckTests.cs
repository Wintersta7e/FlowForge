using FlowForge.Core.Execution;
using FlowForge.Core.Nodes.Base;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FlowForge.UI.ViewModels;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlowForge.Tests.Execution;

public class FolderPatternCheckTests
{
    private const string Sentence = "The results go into the input folder, and the new names make folders there. The next run would pick up its own "
        + "results. Choose another output folder, or turn off \"Include Subfolders\".";

    private readonly NodeRegistry _registry = NodeRegistry.CreateDefault(NullLoggerFactory.Instance);

    [Theory]
    [InlineData("in", true, "RenamePattern", "new/{name}{ext}", true)]
    [InlineData("in", true, "RenamePattern", @"new\{name}{ext}", true)]
    [InlineData("in", true, "RenamePattern", "{date:yyyy/MM}{ext}", true)]
    [InlineData("in", true, "RenameRegex", "new/$1", true)]
    [InlineData("in", true, "RenameRegex", "$1$1", true)]
    [InlineData("in", true, "RenameRegex", "$_", true)]
    [InlineData("link", true, "RenamePattern", "new/{name}{ext}", true)]
    [InlineData("in", false, "RenamePattern", "new/{name}{ext}", false)]
    [InlineData("in", true, "RenamePattern", "{name}_{meta:a/b}{ext}", false)]
    [InlineData("in", true, "RenameRegex", "$1", false)]
    [InlineData("in", true, "RenameRegex", "$$1$1", false)]
    [InlineData("in/results", true, "RenamePattern", "new/{name}{ext}", false)]
    [InlineData("out", true, "RenamePattern", "new/{name}{ext}", false)]
    [InlineData(".", true, "RenamePattern", "new/{name}{ext}", false)]
    public async Task Only_a_run_that_files_its_own_results_again_is_refused(string output, bool recursive, string step, string typed, bool refused)
    {
        using var dir = new TempDirectory();
        PipelineGraph graph = await GraphAsync(dir, output, recursive, step, typed);

        foreach (bool dryRun in new[] { true, false })
        {
            Func<Task> run = () => RunAsync(dir, graph, dryRun);
            if (refused)
            {
                (await run.Should().ThrowAsync<NodeConfigurationException>()).WithMessage(Sentence);
                Directory.GetFileSystemEntries(Path.Combine(dir.Path, "in")).Should().ContainSingle("nothing is written");
            }
            else
            {
                await run.Should().NotThrowAsync();
            }
        }
    }

    /// <summary>Folders kept below a base folder above the input lead back into it.</summary>
    [Fact]
    public async Task Kept_folders_that_lead_back_into_the_input_are_refused()
    {
        using var dir = new TempDirectory();
        PipelineGraph graph = await GraphAsync(dir, ".", recursive: true, "RenamePattern", "new/{name}{ext}");
        PipelineGraph kept = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = Path.Combine(dir.Path, "in"), recursive = true })
            .AddTransform("RenamePattern", new { pattern = "new/{name}{ext}" })
            .AddOutput("FolderOutput", new { path = dir.Path, preserveStructure = true, sourceBasePath = dir.Path })
            .Build();

        FolderPatternCheck.Check(graph, _registry).Should().BeEmpty();
        GraphIssue issue = FolderPatternCheck.Check(kept, _registry).Should().ContainSingle().Subject;
        issue.Should().BeEquivalentTo(new { Kind = GraphIssueKind.ResultsReadAgain, Severity = GraphIssueSeverity.Refusal, NodeId = kept.Nodes[2].Id, Message = Sentence });
    }

    [Fact]
    public async Task Step_that_no_file_passes_on_its_way_there_refuses_nothing()
    {
        using var dir = new TempDirectory();
        PipelineGraph graph = await GraphAsync(dir, "out", recursive: true, "RenamePattern", "new/{name}{ext}");
        NodeDefinition back = PipelineBuilder.Node("FolderOutput", new { path = Path.Combine(dir.Path, "in") });
        graph.Nodes.Add(back);
        graph.Connections.Add(new Connection { FromNode = graph.Nodes[0].Id, ToNode = back.Id });

        NodeConfigCheck.Check(graph, _registry).Should().BeEmpty();
    }

    [Fact]
    public async Task Canvas_and_command_say_the_same_sentence_and_the_page_names_no_setting_it_does_not_show()
    {
        using var dir = new TempDirectory();
        PipelineGraph graph = await GraphAsync(dir, "in", recursive: true, "RenamePattern", "new/{name}{ext}");
        NodeDefinition output = graph.Nodes[2];
        graph.Page = new PipelinePage("Trips", "Files trips.", [new PageQuestion("Save to", null, [new PageTarget(output.Id, "path", null)])]);
        var editor = new EditorViewModel(NullLogger<EditorViewModel>.Instance, _registry);
        editor.LoadGraph(graph, _registry);
        var page = new JobPageViewModel(editor, _registry, new StubDialogService());

        editor.CheckFolders();
        IReadOnlyList<GraphIssue> refusals = editor.SettingRefusals();
        string onPage = Sentence.Replace(", or turn off \"Include Subfolders\"", string.Empty, StringComparison.Ordinal);
        onPage.Should().NotBe(Sentence);
        editor.Nodes.Single(n => n.Id == output.Id).ValidationMessage.Should().Be(Sentence);
        page.InItsWords(refusals).Should().Equal($"Save to: {onPage}");
        page.ShowRefusals(refusals).Should().BeTrue();
        page.FirstProblem!.Refusal.Should().Be(onPage);

        string file = Path.Combine(dir.Path, "trips.ffpipe");
        await PipelineSerializer.SaveAsync(graph, file);
        CliRun command = await CliProcess.RunAsync(["run", file, "--dry-run"], dir.Path, CancellationToken.None);
        command.ExitCode.Should().NotBe(0);
        command.StdErr.Should().Contain(Sentence);
    }

    [Theory]
    [InlineData("RenamePattern", "/{name}", "The pattern must not start with /. Folders are made inside the output folder.")]
    [InlineData("RenamePattern", @"\{name}", "The pattern must not start with /. Folders are made inside the output folder.")]
    [InlineData("RenamePattern", "{date:/yyyy}{name}", "The pattern must not start with /. Folders are made inside the output folder.")]
    [InlineData("RenamePattern", "a//{name}", "A folder in the pattern has no name. Remove the extra / or write a name between them.")]
    [InlineData("RenamePattern", @"a/. ./{name}", "A folder in the pattern has no name. Remove the extra / or write a name between them.")]
    [InlineData("RenamePattern", "{name}/", "A folder in the pattern has no name. Remove the extra / or write a name between them.")]
    [InlineData("RenamePattern", "../{name}", "A folder in the pattern cannot be named \"..\". Folders are made inside the output folder.")]
    [InlineData("RenamePattern", "a/./{name}", "A folder in the pattern cannot be named \".\". Folders are made inside the output folder.")]
    [InlineData("RenameRegex", "a/b", @"the replacement must not contain / or \ while Scope is filename. Set Scope to fullpath to make folders.")]
    [InlineData("RenameRegex", @"a\b", @"the replacement must not contain / or \ while Scope is filename. Set Scope to fullpath to make folders.")]
    [InlineData("RenameAddAffix", "a/b", "'prefix' must not contain path separators or '..' sequences.")]
    [InlineData("RenameAddAffix", @"a\b", "'prefix' must not contain path separators or '..' sequences.")]
    public void Typed_folders_no_run_could_make_are_refused_by_their_step(string step, string typed, string reason)
    {
        object config = step switch
        {
            "RenamePattern" => new { pattern = typed },
            "RenameRegex" => new { pattern = "x", replacement = typed },
            _ => new { prefix = typed },
        };

        GraphIssue issue = NodeConfigCheck.Check(new PipelineGraph { Nodes = { PipelineBuilder.Node(step, config) } }, _registry).Should().ContainSingle().Subject;

        issue.Message.Should().EndWith($": {reason}");
        if (step is "RenamePattern")
        {
            PageRefusal.For(step, _registry.GetConfigSchema(step).Single(f => f.Key is "pattern"), typed).Should().Be(reason);
        }
    }

    private static async Task<PipelineGraph> GraphAsync(TempDirectory dir, string output, bool recursive, string step, string typed)
    {
        string input = Directory.CreateDirectory(Path.Combine(dir.Path, "in")).FullName;
        await File.WriteAllTextAsync(Path.Combine(input, "a.txt"), "one");
        if (output is "link")
        {
            await LinkFactory.CreateDirectoryLinkAsync(Path.Combine(dir.Path, output), input);
        }

        object config = step is "RenamePattern" ? new { pattern = typed } : new { pattern = @"([^/\\]*)$", replacement = typed, scope = "fullpath" };
        return PipelineBuilder.New()
            .AddSource("FolderInput", new { path = input, recursive })
            .AddTransform(step, config)
            .AddOutput("FolderOutput", new { path = Path.GetFullPath(Path.Combine(dir.Path, output)) })
            .Build();
    }

    private Task<ExecutionResult> RunAsync(TempDirectory dir, PipelineGraph graph, bool dryRun) =>
        new PipelineRunner(_registry, NullLogger<PipelineRunner>.Instance, stagingRoot: dir.StagingRoot).RunAsync(graph, dryRun);
}
