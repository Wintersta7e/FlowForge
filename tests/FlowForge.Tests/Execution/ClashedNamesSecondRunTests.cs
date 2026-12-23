using FlowForge.Core.Execution;
using FlowForge.Core.Models;
using FlowForge.Core.Pipeline;
using FlowForge.Tests.Helpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Execution;

/// <summary>
/// Two inputs of one name were saved as x.txt and x_1.txt, and the first original is gone. The second one, run again,
/// has its result at x_1.txt; what lies at x.txt may be all that is left of the first.
/// </summary>
public class ClashedNamesSecondRunTests
{
    private readonly ITestOutputHelper _output;

    public ClashedNamesSecondRunTests(ITestOutputHelper output) => _output = output;

    [Theory]
    [InlineData("move", true, false, "x_1.txt")]
    [InlineData("move", true, true, "x_1.txt")]
    [InlineData("move", false, false, "x_1.txt")]
    [InlineData("copy", true, false, "x_1.txt")]
    [InlineData("copy", false, false, "x_1.txt")]
    [InlineData("move", true, false, "x_3.txt")]
    [InlineData("move", false, false, "x_3.txt")]
    public async Task Result_under_a_clash_name_is_found_and_the_other_file_stays(string mode, bool overwrite, bool backup, string result)
    {
        using var dir = new TempDirectory();
        string input = await WriteAsync(dir, "in", ("k2/x.txt", "second"));
        await WriteAsync(dir, "output", ("x.txt", "FIRST!"), (result, "second"));
        Directory.CreateDirectory(Path.Combine(dir.OutputPath, "x_2.txt"));

        OriginalsForecast forecast = await RunAsync(dir, Pipeline(input, new { path = dir.OutputPath, mode, overwrite, enableBackup = backup }));

        Read(dir.OutputPath).Should().BeEquivalentTo(["x.txt=FIRST!", $"{result}=second"]);
        Read(input).Should().Equal("x.txt=second");
        FileJob job = forecast.Live.Jobs.Should().ContainSingle().Subject;
        job.AlreadyThere.Should().BeTrue(job.ErrorMessage);
        job.FileName.Should().Be(result);
        job.NodeLog.Should().NotContain(line => line.Contains("already delivered in this run", StringComparison.Ordinal));
        if (string.Equals(mode, "move", StringComparison.Ordinal))
        {
            forecast.Said.Values.Should().Equal(overwrite ? OriginalsForecast.Undecided : OriginalsForecast.Keep);
        }
    }

    /// <summary>The whole story: a copy fails, so the first run keeps the second original; then the pipeline runs again.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rerun_after_a_partly_failed_move_loses_nothing(bool overwrite)
    {
        using var dir = new TempDirectory();
        string input = await WriteAsync(dir, "in", ("k1/x.txt", "FIRST!"), ("k2/x.txt", "second"));
        string copies = await WriteAsync(dir, "copies", ("k2", "a file where a folder has to be"));
        NodeDefinition source = PipelineBuilder.Node("FolderInput", new { path = input, recursive = true });
        NodeDefinition move = PipelineBuilder.Node("FolderOutput", new { path = dir.OutputPath, mode = "move", overwrite });
        NodeDefinition copy = PipelineBuilder.Node("FolderOutput", new { path = copies, preserveStructure = true, sourceBasePath = input });
        var graph = new PipelineGraph { Nodes = { source, move, copy } };
        graph.Connections.Add(new Connection { FromNode = source.Id, ToNode = move.Id });
        graph.Connections.Add(new Connection { FromNode = source.Id, ToNode = copy.Id });

        ExecutionResult first = await CreateRunner(dir).RunAsync(graph);
        string[] saved = Read(dir.OutputPath);
        string[] left = Read(input);
        ExecutionResult second = await CreateRunner(dir).RunAsync(graph);

        _output.WriteLine($"[rerun] first: ok={first.Succeeded} failed={first.Failed} left={string.Join(',', left)}; second: ok={second.Succeeded} failed={second.Failed} there={second.AlreadyThere} saved={string.Join(',', Read(dir.OutputPath))}");
        left.Should().Equal("x.txt=second");
        saved.Should().BeEquivalentTo("x.txt=FIRST!", "x_1.txt=second");
        Read(dir.OutputPath).Should().BeEquivalentTo(saved);
        Read(input).Should().Equal(left);
        second.AlreadyThere.Should().Be(1);
    }

    /// <summary>x_1.txt is an input of its own that had to step aside for the second x.txt; both find their results.</summary>
    [Fact]
    public async Task Input_whose_own_name_is_a_clash_name_finds_its_result_too()
    {
        using var dir = new TempDirectory();
        string input = await WriteAsync(dir, "in", ("x.txt", "second"), ("x_1.txt", "third!"));
        await WriteAsync(dir, "output", ("x.txt", "FIRST!"), ("x_1.txt", "second"), ("x_1_1.txt", "third!"));

        OriginalsForecast forecast = await RunAsync(dir, Pipeline(input, new { path = dir.OutputPath, mode = "move", overwrite = true }));

        forecast.Live.AlreadyThere.Should().Be(2);
        Read(dir.OutputPath).Should().BeEquivalentTo("x.txt=FIRST!", "x_1.txt=second", "x_1_1.txt=third!");
        Read(input).Should().HaveCount(2);
    }

    /// <summary>The result found for x.txt is just as well the one of x_1.txt; that one needs no copy under a third name.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Two_inputs_may_find_one_result(bool overwrite)
    {
        using var dir = new TempDirectory();
        string input = await WriteAsync(dir, "in", ("x.txt", "second"), ("x_1.txt", "second"));
        await WriteAsync(dir, "output", ("x.txt", "FIRST!"), ("x_1.txt", "second"));

        OriginalsForecast forecast = await RunAsync(dir, Pipeline(input, new { path = dir.OutputPath, mode = "move", overwrite }));

        forecast.Live.AlreadyThere.Should().Be(2);
        Read(dir.OutputPath).Should().BeEquivalentTo("x.txt=FIRST!", "x_1.txt=second");
        Read(input).Should().HaveCount(2);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task File_put_there_by_hand_is_no_result_and_stays(bool overwrite)
    {
        using var dir = new TempDirectory();
        string input = await WriteAsync(dir, "in", ("x.txt", "newest"));
        await WriteAsync(dir, "output", ("x.txt", "older."), ("x_1.txt", "byhand"), ("x_01.txt", "newest"), ("x_y.txt", "newest"));

        OriginalsForecast forecast = await RunAsync(dir, Pipeline(input, new { path = dir.OutputPath, mode = "move", overwrite }));

        (overwrite ? forecast.Live.Succeeded : forecast.Live.Failed).Should().Be(1);
        Read(dir.OutputPath).Should().BeEquivalentTo(overwrite ? "x.txt=newest" : "x.txt=older.", "x_1.txt=byhand", "x_01.txt=newest", "x_y.txt=newest");
        Read(input).Should().HaveCount(overwrite ? 0 : 1);
    }

    /// <summary>An original is no result of itself, so renaming it onto the file it names stays possible.</summary>
    [Fact]
    public async Task Original_with_a_clash_name_can_still_be_renamed_in_place()
    {
        using var dir = new TempDirectory();
        string input = await WriteAsync(dir, "in", ("x.txt", "older."), ("x_1.txt", "newest"));
        PipelineGraph graph = PipelineBuilder.New()
            .AddSource("FolderInput", new { path = input, filter = "x_1.txt" })
            .AddTransform("RenameRegex", new { pattern = "_1", replacement = string.Empty })
            .AddOutput("FolderOutput", new { path = input, mode = "move", overwrite = true })
            .Build();

        await RunAsync(dir, graph);

        Read(input).Should().Equal("x.txt=newest");
    }

    private async Task<OriginalsForecast> RunAsync(TempDirectory dir, PipelineGraph graph)
    {
        OriginalsForecast forecast = await OriginalsForecast.CompareAsync(graph, dir.StagingRoot, dir.Path);
        _output.WriteLine($"[clash] said={string.Join(',', forecast.Said.Values)} contradictions={string.Join(" | ", forecast.Contradictions())}");
        foreach (FileJob job in forecast.Live.Jobs)
        {
            _output.WriteLine($"  {Path.GetFileName(job.OriginalPath)}: {job.Status} {job.FileName} {string.Join(" | ", job.NodeLog)}");
        }

        forecast.Contradictions().Should().BeEmpty();
        return forecast;
    }

    private static PipelineGraph Pipeline(string input, object output) =>
        PipelineBuilder.New().AddSource("FolderInput", new { path = input, recursive = true }).AddOutput("FolderOutput", output).Build();

    private static PipelineRunner CreateRunner(TempDirectory dir) =>
        new(NodeRegistry.CreateDefault(NullLoggerFactory.Instance), NullLogger<PipelineRunner>.Instance, stagingRoot: dir.StagingRoot);

    private static async Task<string> WriteAsync(TempDirectory dir, string folder, params (string Name, string Content)[] files)
    {
        string root = Directory.CreateDirectory(Path.Combine(dir.Path, folder)).FullName;
        foreach ((string name, string content) in files)
        {
            string path = Path.Combine([root, .. name.Split('/')]);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, content);
        }

        return root;
    }

    private static string[] Read(string folder) =>
        [.. Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(f => $"{Path.GetFileName(f)}={File.ReadAllText(f)}")];
}
