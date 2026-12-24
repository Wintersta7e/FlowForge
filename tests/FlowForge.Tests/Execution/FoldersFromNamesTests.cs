using System.Globalization;
using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Execution;

/// <summary>Folders a rename step makes, and folders of the input, reach the output in a run as in its dry run.</summary>
public class FoldersFromNamesTests
{
    private readonly ITestOutputHelper _output;

    public FoldersFromNamesTests(ITestOutputHelper output) => _output = output;

    [Theory]
    [InlineData("RenamePattern", "trips/{name}/x{ext}", "")]
    [InlineData("RenamePattern", @"trips\{name}\x{ext}", "")]
    [InlineData("RenameRegex", "trips/$1/x.txt", "fullpath")]
    [InlineData("RenameRegex", @"trips\$1\x.txt", "fullpath")]
    public async Task Both_separators_make_the_same_folders(string step, string typed, string scope)
    {
        using var dir = new TempDirectory();
        string input = await FilesAsync(dir, "in", ("a.txt", "one"), ("b.txt", "two"));
        object config = scope.Length == 0 ? new { pattern = typed } : new { pattern = @"([^/\\]*)\.txt$", replacement = typed, scope };

        ExecutionResult result = await RunBothAsync(dir, Chain(new { path = input }, step, config, new { path = Out(dir) }));

        result.Succeeded.Should().Be(2);
        Tree(Out(dir)).Should().Equal(Path.Combine("trips", "a", "x.txt"), Path.Combine("trips", "b", "x.txt"));
    }

    [Theory]
    [InlineData("{date:yyyy/MM}/{name}{ext}")]
    [InlineData(@"{date:yyyy\MM}/{name}{ext}")]
    public async Task Separator_in_a_date_format_makes_folders(string pattern)
    {
        using var dir = new TempDirectory();
        string input = await FilesAsync(dir, "in", ("a.txt", "one"));

        await RunBothAsync(dir, Chain(new { path = input }, "RenamePattern", new { pattern }, new { path = Out(dir) }));

        string year = DateTime.Today.ToString("yyyy", CultureInfo.InvariantCulture);
        string month = DateTime.Today.ToString("MM", CultureInfo.InvariantCulture);
        Tree(Out(dir)).Should().Equal(Path.Combine(year, month, "a.txt"));
    }

    [Fact]
    public async Task Two_outputs_one_keeps_the_folders_of_the_input_and_both_get_those_of_the_name()
    {
        using var dir = new TempDirectory();
        string input = await FilesAsync(dir, "in", ("a.txt", "one"), (Path.Combine("day", "b.txt"), "two"));
        PipelineGraph graph = Chain(new { path = input, recursive = true }, "RenamePattern", new { pattern = "new/{name}{ext}" }, new { path = Out(dir), mode = "move", preserveStructure = true });
        Directory.CreateDirectory(Out(dir));
        string flat = Path.Combine(dir.Path, "flat");
        NodeDefinition second = PipelineBuilder.Node("FolderOutput", new { path = flat });
        graph.Nodes.Add(second);
        graph.Connections.Add(new Connection { FromNode = graph.Nodes[1].Id, ToNode = second.Id });

        await RunBothAsync(dir, graph);

        Tree(Out(dir)).Should().Equal(Path.Combine("day", "new", "b.txt"), Path.Combine("new", "a.txt"));
        Tree(flat).Should().Equal(Path.Combine("new", "a.txt"), Path.Combine("new", "b.txt"));
        Tree(input).Should().BeEmpty();
    }

    [Fact]
    public async Task File_outside_the_base_folder_is_saved_without_its_folders_and_says_so()
    {
        using var dir = new TempDirectory();
        string input = await FilesAsync(dir, "in", (Path.Combine("base", "deep", "a.txt"), "one"), (Path.Combine("day", "b.txt"), "two"));

        ExecutionResult result = await RunBothAsync(dir, Chain(new { path = input, recursive = true }, "Sort", new { }, new { path = Out(dir), preserveStructure = true, sourceBasePath = Path.Combine(input, "base") }));

        Tree(Out(dir)).Should().Equal("b.txt", Path.Combine("deep", "a.txt"));
        FileJob outside = result.Jobs.Single(j => j.OriginalPath.EndsWith("b.txt", StringComparison.Ordinal));
        outside.NodeLog.Should().Contain(l => l.Contains("Not inside the base folder; saved without its folders.", StringComparison.Ordinal));
        result.Jobs.Single(j => j != outside).NodeLog.Should().NotContain(l => l.Contains("base folder", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("copy")]
    [InlineData("move")]
    public async Task Clashes_in_a_made_folder_lose_no_original(string mode)
    {
        using var dir = new TempDirectory();
        string input = await FilesAsync(dir, "in", ("1.a", "one"), ("2.a", "two"), ("3.b", "other"), ("4.c", "same"));
        await FilesAsync(dir, "out", (Path.Combine("new", "x.b"), "earlier"), (Path.Combine("new", "x.c"), "same"));

        ExecutionResult result = await RunBothAsync(dir, Chain(new { path = input }, "RenamePattern", new { pattern = "new/x{ext}" }, new { path = Out(dir), mode }));

        result.Should().BeEquivalentTo(new { Succeeded = 2, Failed = 1, AlreadyThere = 1 });
        Tree(Out(dir)).Should().Equal(Path.Combine("new", "x.a"), Path.Combine("new", "x.b"), Path.Combine("new", "x.c"), Path.Combine("new", "x_1.a"));
        (await File.ReadAllTextAsync(Path.Combine(Out(dir), "new", "x.b"))).Should().Be("earlier");
        Tree(input).Should().Equal(mode is "move" ? ["3.b", "4.c"] : ["1.a", "2.a", "3.b", "4.c"]);
    }

    [Theory]
    [InlineData("copy")]
    [InlineData("move")]
    public async Task File_and_folder_that_want_one_name(string mode)
    {
        using var dir = new TempDirectory();

        // "a" is the file "x" first, then "b" needs a folder "x".
        string input = await FilesAsync(dir, "in", ("a.one", "file"), ("b.two", "folder"));
        PipelineGraph graph = Chain(new { path = input }, "RenameRegex", new { pattern = @"[^/\\]*\.one$", replacement = "x", scope = "fullpath" }, new { path = Out(dir), mode });
        NodeDefinition second = PipelineBuilder.Node("RenameRegex", new { pattern = @"[^/\\]*\.two$", replacement = "x/y", scope = "fullpath" });
        Directory.CreateDirectory(Out(dir));
        graph.Nodes.Add(second);
        graph.Connections[1] = new Connection { FromNode = graph.Nodes[1].Id, ToNode = second.Id };
        graph.Connections.Add(new Connection { FromNode = second.Id, ToNode = graph.Nodes[2].Id });

        ExecutionResult result = await RunBothAsync(dir, graph);

        result.Should().BeEquivalentTo(new { Succeeded = 1, Failed = 1 });
        result.Jobs.Single(j => j.Status == FileJobStatus.Failed).ErrorMessage.Should().Contain("is a file this run saves, so no folder can be made there.");
        Tree(Out(dir)).Should().Equal("x");
        Tree(input).Should().Equal(mode is "move" ? ["b.two"] : ["a.one", "b.two"]);
    }

    /// <summary>The folder comes first, as part of a name or as the folder of another output that is not there yet.</summary>
    [Theory]
    [InlineData("copy", false)]
    [InlineData("move", false)]
    [InlineData("copy", true)]
    public async Task File_that_wants_the_name_of_a_folder_gets_a_number_in_every_run(string mode, bool ofAnOutput)
    {
        using var dir = new TempDirectory();
        (string Name, string Text)[] files = [("a.two", "folder"), ("b.one", "file")];
        string input = await FilesAsync(dir, "in", files);
        PipelineGraph graph = Chain(new { path = input }, "RenameRegex", new { pattern = @"[^/\\]*\.one$", replacement = "x", scope = "fullpath" }, new { path = Out(dir), mode });
        Directory.CreateDirectory(Out(dir));
        if (ofAnOutput)
        {
            NodeDefinition below = PipelineBuilder.Node("FolderOutput", new { path = Path.Combine(Out(dir), "x", "y") });
            graph.Nodes.Insert(2, below);
            graph.Connections.Insert(0, new Connection { FromNode = graph.Nodes[0].Id, ToNode = below.Id });
        }
        else
        {
            NodeDefinition second = PipelineBuilder.Node("RenameRegex", new { pattern = @"[^/\\]*\.two$", replacement = "x/y", scope = "fullpath" });
            graph.Nodes.Add(second);
            graph.Connections[1] = new Connection { FromNode = graph.Nodes[1].Id, ToNode = second.Id };
            graph.Connections.Add(new Connection { FromNode = second.Id, ToNode = graph.Nodes[2].Id });
        }

        ExecutionResult first = await RunBothAsync(dir, graph);
        string[] saved = Tree(Out(dir));
        await FilesAsync(dir, "in", files);
        ExecutionResult again = await RunBothAsync(dir, graph);

        first.Failed.Should().Be(0);
        saved.Should().Contain("x_1").And.NotContain("x");
        Tree(Out(dir)).Should().Equal(saved);
        again.AlreadyThere.Should().Be(first.Succeeded);
    }

    [Theory]
    [InlineData("CON/{name}{ext}", "Windows reserves the name \"CON\". Choose another name.")]
    [InlineData("aux{ext}", "Windows reserves the name \"aux\". Choose another name.")]
    [InlineData("new/lpt1.tar{ext}", "Windows reserves the name \"lpt1\". Choose another name.")]
    [InlineData("{meta:No such key}/{name}{ext}", "The new name is empty.")]
    public async Task Name_no_system_should_save_fails_and_its_original_stays(string pattern, string message)
    {
        using var dir = new TempDirectory();
        string input = await FilesAsync(dir, "in", ("a.txt", "one"));
        Directory.CreateDirectory(Out(dir));
        var before = TreeSnapshot.Take(dir.Path);

        ExecutionResult result = await RunBothAsync(dir, Chain(new { path = input }, "RenamePattern", new { pattern }, new { path = Out(dir), mode = "move" }));

        result.Jobs.Should().ContainSingle().Which.ErrorMessage.Should().Be(message);
        TreeSnapshot.AssertUnchanged(before, TreeSnapshot.Take(dir.Path), _output, "tree");
    }

    [Theory]
    [InlineData("archive/")]
    [InlineData(@"archive\")]
    public async Task Folder_without_a_file_name_fails_and_the_original_stays(string replacement)
    {
        using var dir = new TempDirectory();
        string input = await FilesAsync(dir, "in", ("photo.jpg", "one"));
        Directory.CreateDirectory(Out(dir));
        var before = TreeSnapshot.Take(dir.Path);
        PipelineGraph graph = Chain(new { path = input }, "RenameRegex", new { pattern = @"photo\.jpg$", replacement, scope = "fullpath" }, new { path = Out(dir), mode = "move" });

        ExecutionResult dry = await RunAsync(dir, graph, dryRun: true);
        ExecutionResult live = await RunAsync(dir, graph, dryRun: false);

        dry.Jobs.Should().ContainSingle().Which.ErrorMessage.Should().Be("The new name is empty.");
        live.Jobs.Should().ContainSingle().Which.ErrorMessage.Should().Be("The new name is empty.");
        TreeSnapshot.AssertUnchanged(before, TreeSnapshot.Take(dir.Path), _output, "tree");
    }

    [Fact]
    public async Task Dots_and_spaces_at_the_end_of_a_part_go()
    {
        using var dir = new TempDirectory();
        string input = await FilesAsync(dir, "in", ("a.txt", "one"));

        await RunBothAsync(dir, Chain(new { path = input }, "RenamePattern", new { pattern = "new. ./{name}. " }, new { path = Out(dir) }));

        Tree(Out(dir)).Should().Equal(Path.Combine("new", "a"));
    }

    [Fact]
    public async Task Reserved_name_no_step_made_is_the_users_own()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var dir = new TempDirectory();
        string input = await FilesAsync(dir, "in", ("aux.txt", "one"));

        ExecutionResult result = await RunBothAsync(dir, Chain(new { path = input }, "RenamePattern", new { pattern = "{name}{ext}" }, new { path = Out(dir) }));

        result.Succeeded.Should().Be(1);
    }

    /// <summary>Only what the user typed starts a folder: neither a slash in photo data nor a backslash in a name does.</summary>
    [Fact]
    public async Task Separator_in_a_filled_in_value_makes_no_folder()
    {
        using var dir = new TempDirectory();
        string name = OperatingSystem.IsWindows() ? "a" : @"a\b";
        string input = await FilesAsync(dir, "in", (name + ".txt", "one"));

        await RunBothAsync(dir, Chain(new { path = input }, "RenamePattern", new { pattern = "{date:yyyy':'MM}/{counter:0'/'0}/{name}{ext}", startIndex = 12 }, new { path = Out(dir) }));

        string month = DateTime.Today.ToString("yyyy_MM", CultureInfo.InvariantCulture);
        Tree(Out(dir)).Should().Equal(Path.Combine(month, "1", "2", name + ".txt"));

        FileJob job = new() { OriginalPath = Path.Combine(input, "p.jpg"), CurrentPath = Path.Combine(input, "p.jpg"), Metadata = { ["K"] = @"1/250\s" } };
        await NodeRegistry.CreateDefault(NullLoggerFactory.Instance).GetTransform(PipelineBuilder.Node("RenamePattern", new { pattern = "{meta:K}{ext}" })).TransformAsync(job, TestRunContext.Live());
        job.CurrentPath.Should().Be(Path.Combine(input, "1_250_s.jpg"));
    }

    [Theory]
    [InlineData("copy")]
    [InlineData("move")]
    public async Task Second_run_writes_nothing(string mode)
    {
        using var dir = new TempDirectory();
        (string Name, string Text)[] files = [("a.txt", "one"), (Path.Combine("day", "a.txt"), "two")];
        string input = await FilesAsync(dir, "in", files);
        Directory.CreateDirectory(Out(dir));
        PipelineGraph graph = Chain(new { path = input, recursive = true }, "RenamePattern", new { pattern = "new/{name}{ext}" }, new { path = Out(dir), mode });
        await RunAsync(dir, graph, dryRun: false);
        await FilesAsync(dir, "in", files);
        var before = TreeSnapshot.Take(dir.Path);

        ExecutionResult again = await RunBothAsync(dir, graph);

        again.AlreadyThere.Should().Be(2);
        TreeSnapshot.AssertUnchanged(before, TreeSnapshot.Take(dir.Path), _output, "tree");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Files_in_an_output_folder_below_the_input_are_left_out(bool throughLink)
    {
        using var dir = new TempDirectory();
        string input = await FilesAsync(dir, "in", ("a.txt", "one"), (Path.Combine("day", "b.txt"), "two"), (Path.Combine("results", "old", "c.txt"), "three"), (Path.Combine("results2", "d.txt"), "four"));
        string output = Path.Combine(input, "results");
        if (throughLink)
        {
            string link = Path.Combine(dir.Path, "link");
            await LinkFactory.CreateDirectoryLinkAsync(link, output);
            output = link;
        }

        PipelineGraph graph = Chain(new { path = input, recursive = true }, "RenamePattern", new { pattern = "new/{name}{ext}" }, new { path = output, mode = "move" });
        var events = new List<PipelineProgressEvent>();

        ExecutionResult first = await RunAsync(dir, graph, dryRun: true, new Recorder(events));
        ExecutionResult live = await RunAsync(dir, graph, dryRun: false, new Recorder(events));
        ExecutionResult again = await RunAsync(dir, graph, dryRun: false);

        events.OfType<FilesLeftOut>().Select(e => e.Message).Should().Equal(Enumerable.Repeat("1 file in the output folder was left out.", 2));
        new[] { first.TotalFiles, live.TotalFiles, again.TotalFiles }.Should().Equal(3, 3, 0);
        Tree(input).Should().Equal(new[] { Path.Combine("results", "new", "a.txt"), Path.Combine("results", "new", "b.txt"), Path.Combine("results", "new", "d.txt"), Path.Combine("results", "old", "c.txt") });
        new FilesLeftOut(12).Message.Should().Be("12 files in the output folder were left out.");
    }

    [Fact]
    public async Task Folders_a_name_makes_are_on_disk_before_an_original_goes()
    {
        using var dir = new TempDirectory();
        string input = await FilesAsync(dir, "in", ("a.txt", "one"));
        string original = Path.Combine(input, "a.txt");
        Directory.CreateDirectory(Out(dir));
        var synced = new List<(string Folder, bool OriginalThere)>();
        var runner = new PipelineRunner(NodeRegistry.CreateDefault(NullLoggerFactory.Instance), NullLogger<PipelineRunner>.Instance, stagingRoot: dir.StagingRoot)
        {
            SyncFolder = folder => synced.Add((folder, File.Exists(original))),
        };

        await runner.RunAsync(Chain(new { path = input }, "RenamePattern", new { pattern = "one/two/{name}{ext}" }, new { path = Out(dir), mode = "move" }));

        synced.Should().OnlyContain(s => s.OriginalThere);
        synced.Select(s => s.Folder).Should().BeEquivalentTo([Out(dir), Path.Combine(Out(dir), "one"), Path.Combine(Out(dir), "one", "two")]);
        File.Exists(original).Should().BeFalse();
    }

    /// <summary>Where a folder comes from data a dry run does not read, no name below the output is promised.</summary>
    [Fact]
    public async Task Dry_run_promises_nothing_beside_a_folder_it_cannot_know()
    {
        using var dir = new TempDirectory();
        string first = await FilesAsync(dir, "first", ("a.txt", "one"));
        string second = await FilesAsync(dir, "second", ("a.txt", "two"));
        PipelineGraph graph = Chain(new { path = first }, "RenamePattern", new { pattern = "{meta:EXIF:CameraModel}/{name}{ext}" }, new { path = Out(dir) });
        NodeDefinition other = PipelineBuilder.Node("FolderInput", new { path = second });
        NodeDefinition named = PipelineBuilder.Node("RenamePattern", new { pattern = "Canon/{name}{ext}" });
        graph.Nodes.Add(other);
        graph.Nodes.Add(named);
        graph.Connections.Add(new Connection { FromNode = other.Id, ToNode = named.Id });
        graph.Connections.Add(new Connection { FromNode = named.Id, ToNode = graph.Nodes[2].Id });

        ExecutionResult dry = await RunAsync(dir, graph, dryRun: true);

        dry.Jobs.Should().HaveCount(2).And.OnlyContain(j => j.PreviewMarker == PreviewMarker.Unresolved && j.Status == FileJobStatus.Succeeded);
        dry.Jobs.Select(j => j.CurrentPath).Should().BeEquivalentTo([Path.Combine(Out(dir), "unknown", "a.txt"), Path.Combine(Out(dir), "Canon", "a.txt")]);
    }

    private static string Out(TempDirectory dir) => Path.Combine(dir.Path, "out");

    private static string[] Tree(string folder) =>
        [.. Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(folder, path)).Order(StringComparer.Ordinal)];

    private static async Task<string> FilesAsync(TempDirectory dir, string folder, params (string Name, string Text)[] files)
    {
        string root = Path.Combine(dir.Path, folder);
        foreach ((string name, string text) in files)
        {
            string path = Path.Combine(root, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, text);
        }

        return root;
    }

    private static PipelineGraph Chain(object source, string step, object config, object output) =>
        PipelineBuilder.New().AddSource("FolderInput", source).AddTransform(step, config).AddOutput("FolderOutput", output).Build();

    private static Task<ExecutionResult> RunAsync(TempDirectory dir, PipelineGraph graph, bool dryRun, IProgress<PipelineProgressEvent>? progress = null) =>
        new PipelineRunner(NodeRegistry.CreateDefault(NullLoggerFactory.Instance), NullLogger<PipelineRunner>.Instance, stagingRoot: dir.StagingRoot).RunAsync(graph, dryRun, progress);

    /// <summary>The run, after its dry run named the same ends and the same places without writing anything.</summary>
    private async Task<ExecutionResult> RunBothAsync(TempDirectory dir, PipelineGraph graph)
    {
        var before = TreeSnapshot.Take(dir.Path);
        ExecutionResult dry = await RunAsync(dir, graph, dryRun: true);
        TreeSnapshot.AssertUnchanged(before, TreeSnapshot.Take(dir.Path), _output, "tree");
        ExecutionResult live = await RunAsync(dir, graph, dryRun: false);
        foreach (FileJob job in live.Jobs)
        {
            _output.WriteLine($"{job.Status} {Path.GetRelativePath(dir.Path, job.CurrentPath)} {job.ErrorMessage}");
        }

        // What only the run can tell, such as whether a file there has the same bytes, the dry run marks.
        dry.Jobs.Where(j => j.PreviewMarker is null).Select(End).Should().BeSubsetOf(live.Jobs.Select(End));
        return live;
    }

    private static (string Original, int? Output, FileJobStatus Status, string Path, string? Error) End(FileJob job) => (job.OriginalPath, job.OutputNumber, job.Status, job.CurrentPath, job.ErrorMessage);

    private sealed class Recorder(List<PipelineProgressEvent> events) : IProgress<PipelineProgressEvent>
    {
        public void Report(PipelineProgressEvent value)
        {
            lock (events)
            {
                events.Add(value);
            }
        }
    }
}
